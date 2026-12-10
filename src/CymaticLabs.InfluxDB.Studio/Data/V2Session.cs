using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    public sealed class InfluxApiException : HttpRequestException
    {
        public HttpStatusCode StatusCode { get; private set; }
        public InfluxApiException(HttpStatusCode status, string operation)
            : base(operation + " failed (HTTP " + (int)status + "). Check the token and its permissions.") { StatusCode = status; }
    }

    public enum SchemaKind { TagKeys, TagValues, FieldKeys }

    public sealed partial class V2Session : IInfluxSession, IQueryService, ICatalogService
    {
        private readonly HttpClient http;
        private readonly Uri endpoint;
        private bool disposed;
        public InfluxDbConnection Connection { get; private set; }
        public ServerProfile Profile { get; private set; }
        public ServerCapabilities Capabilities { get; private set; }
        public IQueryService Queries { get { return this; } }
        public ICatalogService Catalog { get { return this; } }
        public IReadOnlyCollection<QueryLanguage> SupportedLanguages { get; private set; }
        internal V2Session(InfluxDbConnection connection)
        {
            Connection = connection.Copy(); endpoint = Connection.EndpointUri();
            Profile = new ServerProfile(InfluxGeneration.V2, InfluxEdition.OssV2);
            if (Connection.AuthMode != ConnectionAuthMode.Token || string.IsNullOrEmpty(Connection.Token))
                throw new ArgumentException("OSS 2.x requires an API token.");
            // Header parser exceptions can echo an invalid value. Reject it without exposing the secret.
            if (Connection.Token.Length > 16384 || Connection.Token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
                throw new ArgumentException("The API token contains invalid characters or exceeds the supported length.");
            if (string.IsNullOrWhiteSpace(Connection.Organization) && string.IsNullOrWhiteSpace(Connection.OrganizationId))
                throw new ArgumentException("Enter the organization name or ID; organization discovery is not required.");
            http = ConnectionTransport.Create(new ConnectionTlsPolicy(), endpoint);
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Token", Connection.Token);
            http.Timeout = Timeout.InfiniteTimeSpan;
            Capabilities = new ServerCapabilities(InfluxCapability.Ping, InfluxCapability.ListDatabases,
                InfluxCapability.ListMeasurements, InfluxCapability.ReadSchema, InfluxCapability.QueryFlux, InfluxCapability.QueryInfluxQL,
                InfluxCapability.ManageBuckets, InfluxCapability.ReadDbrp, InfluxCapability.ManageDbrp);
            SupportedLanguages = Array.AsReadOnly(new[] { QueryLanguage.Flux, QueryLanguage.InfluxQL });
        }
        private void EnsureAlive() { if (disposed) throw new ObjectDisposedException("V2Session"); }
        private string OrgQuery { get { return !string.IsNullOrWhiteSpace(Connection.OrganizationId) ? "orgID=" + Uri.EscapeDataString(Connection.OrganizationId) : "org=" + Uri.EscapeDataString(Connection.Organization); } }
        public async Task<InfluxDbPingResponse> PingAsync()
        {
            EnsureAlive(); var watch = Stopwatch.StartNew();
            // /health is public; prove token access using a bucket-free, read-only Flux query.
            using (var result = await ExecuteAsync(new QueryRequest(null, "import \"array\"\narray.from(rows: [{ok: true}])", QueryLanguage.Flux)).ConfigureAwait(false)) { }
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            using (var response = await http.GetAsync(new Uri(endpoint, "health"), timeout.Token).ConfigureAwait(false))
            {
                Check(response, "Server health");
                var json = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                string version = (string)json["version"] ?? "unknown";
                Profile = new ServerProfile(InfluxGeneration.V2, InfluxEdition.OssV2, version);
                return new InfluxDbPingResponse(true, watch.Elapsed, version);
            }
        }
        public async Task<QueryResult> ExecuteAsync(QueryRequest request, CancellationToken cancellation = default(CancellationToken))
        {
            EnsureAlive(); if (request == null) throw new ArgumentNullException("request");
            cancellation.ThrowIfCancellationRequested();
            if (!SupportedLanguages.Contains(request.Language)) throw new CapabilityNotSupportedException(QueryRequest.Capability(request.Language));
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                timeout.CancelAfter(request.Timeout);
                try
                {
                    if (request.Language == QueryLanguage.InfluxQL)
                    {
                        var mapping = await ResolveDbrpAsync(request.Resource, timeout.Token).ConfigureAwait(false);
                        var query = new QueryRequest(mapping.Item1, request.Text, previewRowLimit: request.PreviewRowLimit,
                            timeout: request.Timeout, maxCacheBytes: request.MaxCacheBytes, maxTables: request.MaxTables) { CacheRootDirectory = request.CacheRootDirectory };
                        return await V1QueryReader.ExecuteAsync(http, endpoint, query, timeout.Token, mapping.Item2, OrgQuery).ConfigureAwait(false);
                    }
                    using (var message = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "api/v2/query?" + OrgQuery)))
                    {
                        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/csv"));
                        message.Content = new StringContent(JsonConvert.SerializeObject(new { query = request.Text, type = "flux",
                            dialect = new { header = true, delimiter = ",", annotations = new[] { "datatype", "group", "default" }, dateTimeFormat = "RFC3339Nano" } }), Encoding.UTF8, "application/json");
                        using (var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                        using (timeout.Token.Register(() => response.Dispose()))
                        {
                            Check(response, "Flux query");
                            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var limited = new V1QueryReader.LimitedReadStream(stream, request.MaxCacheBytes))
                            using (var reader = new StreamReader(limited, new UTF8Encoding(false, true)))
                                return await FluxCsvReader.ReadAsync(reader, request, timeout.Token).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception ex) when (timeout.IsCancellationRequested && (ex is OperationCanceledException || ex is IOException || ex is ObjectDisposedException || ex is HttpRequestException))
                {
                    cancellation.ThrowIfCancellationRequested();
                    throw new TimeoutException("The query timed out. No partial result was accepted.");
                }
            }
        }
        private static void Check(HttpResponseMessage response, string operation)
        { if (!response.IsSuccessStatusCode) throw new InfluxApiException(response.StatusCode, operation); }

        private async Task<JObject> GetJsonAsync(string path, CancellationToken token)
        {
            using (var response = await http.GetAsync(new Uri(endpoint, path), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            using (token.Register(() => response.Dispose()))
            {
                Check(response, "Resource discovery");
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var limited = new V1QueryReader.LimitedReadStream(stream, 8 * 1024 * 1024))
                using (var reader = new StreamReader(limited))
                using (var json = new JsonTextReader(reader) { MaxDepth = 32 })
                    return await JObject.LoadAsync(json, token).ConfigureAwait(false);
            }
        }
        public async Task<IEnumerable<CatalogResource>> ListResourcesAsync()
        {
            EnsureAlive();
            if (!string.IsNullOrWhiteSpace(Connection.Bucket)) return new[] { new CatalogResource(Connection.Bucket, CatalogResourceKind.Bucket) };
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                var resources = new List<CatalogResource>();
                for (int offset = 0; ; offset += 100)
                {
                    var page = await GetJsonAsync("api/v2/buckets?" + OrgQuery + "&limit=100&offset=" + offset, timeout.Token).ConfigureAwait(false);
                    var buckets = (JArray)page["buckets"] ?? throw new InvalidDataException("Invalid bucket list.");
                    resources.AddRange(buckets.Select(b => new CatalogResource((string)b["name"], CatalogResourceKind.Bucket)));
                    if (resources.Count > 10000) throw new InvalidDataException("Bucket discovery limit exceeded; configure a bucket manually.");
                    if (buckets.Count < 100) return resources;
                }
            }
        }
        public async Task<IEnumerable<CatalogResource>> ListChildrenAsync(CatalogResource resource)
        {
            if (resource == null) throw new ArgumentNullException("resource");
            using (var result = await ExecuteAsync(new QueryRequest(resource.Name,
                "import \"influxdata/influxdb/schema\"\nschema.measurements(bucket: " + FluxString(resource.Name) + ", start: -30d)", QueryLanguage.Flux)).ConfigureAwait(false))
                return result.Tables.SelectMany(t => t.ReadRows().Select(r => r[t.Columns.Select(c => c.Name).ToList().IndexOf("_value")].Format()))
                    .Distinct().Select(name => new CatalogResource(name, CatalogResourceKind.Measurement)).ToArray();
        }
        public static string FluxString(string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            // Flux interpolation is active even within a quoted string.
            return JsonConvert.SerializeObject(value).Replace("${", "\\${");
        }
        public static string SchemaQuery(string bucket, string measurement, SchemaKind kind, string tag = "tag_key")
        {
            string function = kind == SchemaKind.TagKeys ? "measurementTagKeys" : kind == SchemaKind.FieldKeys ? "measurementFieldKeys" : "measurementTagValues";
            return "import \"influxdata/influxdb/schema\"\nschema." + function + "(bucket: " + FluxString(bucket)
                + ", measurement: " + FluxString(measurement) + (kind == SchemaKind.TagValues ? ", tag: " + FluxString(tag) : "") + ", start: -30d)";
        }
        // Explicit manual DB/RP bypasses listing, but is validated with a harmless query.
        private async Task<Tuple<string, string>> ResolveDbrpAsync(string bucket, CancellationToken token)
        {
            bucket = bucket ?? Connection.Bucket;
            if (!string.IsNullOrWhiteSpace(Connection.Database) && !string.IsNullOrWhiteSpace(Connection.RetentionPolicy))
            {
                if (string.IsNullOrWhiteSpace(Connection.Bucket) || bucket != Connection.Bucket)
                    throw new InvalidOperationException("Manual database/RP settings require the matching bucket name in this connection profile. They cannot be applied to another bucket.");
                using (var probe = await V1QueryReader.ExecuteAsync(http, endpoint, new QueryRequest(Connection.Database, "SHOW MEASUREMENTS LIMIT 1"), token, Connection.RetentionPolicy, OrgQuery).ConfigureAwait(false)) { }
                return Tuple.Create(Connection.Database, Connection.RetentionPolicy);
            }
            string orgId = Connection.OrganizationId;
            try
            {
                if (string.IsNullOrWhiteSpace(orgId))
                {
                    var orgs = await GetJsonAsync("api/v2/orgs?org=" + Uri.EscapeDataString(Connection.Organization), token).ConfigureAwait(false);
                    var matches = ((JArray)orgs["orgs"]).Where(o => (string)o["name"] == Connection.Organization).ToArray();
                    if (matches.Length != 1) throw new InvalidOperationException("Organization is missing or ambiguous. Configure its ID and a database/RP explicitly.");
                    orgId = (string)matches[0]["id"];
                }
                string bucketId = bucket == Connection.Bucket ? Connection.BucketId : null;
                if (string.IsNullOrWhiteSpace(bucketId))
                {
                    var buckets = await GetJsonAsync("api/v2/buckets?orgID=" + Uri.EscapeDataString(orgId) + "&name=" + Uri.EscapeDataString(bucket ?? Connection.Bucket ?? ""), token).ConfigureAwait(false);
                    var matches = ((JArray)buckets["buckets"]).Where(b => (string)b["name"] == (bucket ?? Connection.Bucket)).ToArray();
                    if (matches.Length != 1) throw new InvalidOperationException("Bucket is missing or ambiguous. Configure bucket ID and database/RP explicitly.");
                    bucketId = (string)matches[0]["id"];
                }
                var json = await GetJsonAsync("api/v2/dbrps?orgID=" + Uri.EscapeDataString(orgId) + "&bucketID=" + Uri.EscapeDataString(bucketId), token).ConfigureAwait(false);
                var mappings = ((JArray)json["content"] ?? new JArray()).Where(m => (string)m["bucketID"] == bucketId).ToArray();
                if (mappings.Length == 0) throw new InvalidOperationException("No visible DBRP mapping was returned for this bucket. The mapping may be missing or hidden by token permissions. Configure database/RP manually or ask an administrator to verify it.");
                if (mappings.Length != 1) throw new InvalidOperationException("Multiple DBRP mappings exist for this bucket. Select database and retention policy explicitly in the connection profile.");
                return Tuple.Create((string)mappings[0]["database"], (string)mappings[0]["retention_policy"]);
            }
            catch (InfluxApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized || ex.StatusCode == HttpStatusCode.Forbidden)
            { throw new InvalidOperationException("DBRP discovery is not permitted. Flux remains available. Enter organization, bucket and database/RP manually to use InfluxQL without discovery.", ex); }
        }
        public void Dispose() { if (disposed) return; disposed = true; http.Dispose(); }
    }
}
