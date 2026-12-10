using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    public sealed partial class V3CoreSession : IInfluxSession, IQueryService, ICatalogService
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
        internal V3CoreSession(InfluxDbConnection connection)
        {
            Connection = connection.Copy(); endpoint = Connection.EndpointUri();
            if (Connection.AuthMode != ConnectionAuthMode.Token || string.IsNullOrEmpty(Connection.Token))
                throw new ArgumentException("InfluxDB 3 Core requires an API token.");
            if (Connection.Token.Length > 16384 || Connection.Token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
                throw new ArgumentException("The API token contains invalid characters or exceeds the supported length.");
            http = ConnectionTransport.Create(new ConnectionTlsPolicy(), endpoint);
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Connection.Token);
            http.Timeout = Timeout.InfiniteTimeSpan;
            Profile = new ServerProfile(InfluxGeneration.V3, InfluxEdition.V3Core);
            Capabilities = new ServerCapabilities(InfluxCapability.Ping, InfluxCapability.ListDatabases,
                InfluxCapability.ListMeasurements, InfluxCapability.ReadSchema, InfluxCapability.QuerySql, InfluxCapability.QueryInfluxQL,
                InfluxCapability.ManageCoreDatabases, InfluxCapability.ManageCoreTables, InfluxCapability.AddCoreColumns, InfluxCapability.ChangeCoreRetention);
            SupportedLanguages = Array.AsReadOnly(new[] { QueryLanguage.Sql, QueryLanguage.InfluxQL });
        }
        private void EnsureAlive() { if (disposed) throw new ObjectDisposedException("V3CoreSession"); }
        public async Task<InfluxDbPingResponse> PingAsync()
        {
            EnsureAlive(); var watch = Stopwatch.StartNew();
            // Health alone does not establish credential or database access.
            if (!string.IsNullOrWhiteSpace(Connection.Database))
            {
                using (var probe = await ExecuteAsync(new QueryRequest(Connection.Database, "SELECT 1 AS ok", QueryLanguage.Sql)).ConfigureAwait(false)) { }
            }
            else await ListResourcesAsync().ConfigureAwait(false);
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            using (var response = await http.GetAsync(new Uri(endpoint, "health"), HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
            {
                Check(response, "Core health");
                IEnumerable<string> values;
                var version = response.Headers.TryGetValues("X-Influxdb-Version", out values) ? values.FirstOrDefault() : "unknown";
                if (string.IsNullOrWhiteSpace(version)) version = "unknown";
                Profile = new ServerProfile(InfluxGeneration.V3, InfluxEdition.V3Core, version);
                return new InfluxDbPingResponse(true, watch.Elapsed, version);
            }
        }
        public async Task<QueryResult> ExecuteAsync(QueryRequest request, CancellationToken cancellation = default(CancellationToken))
        {
            EnsureAlive(); if (request == null) throw new ArgumentNullException("request");
            cancellation.ThrowIfCancellationRequested();
            if (!SupportedLanguages.Contains(request.Language)) throw new CapabilityNotSupportedException(QueryRequest.Capability(request.Language));
            string database = request.Resource ?? Connection.Database;
            if (string.IsNullOrWhiteSpace(database)) throw new ArgumentException("Select or enter a Core database.");
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var message = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint,
                request.Language == QueryLanguage.Sql ? "api/v3/query_sql" : "api/v3/query_influxql")))
            {
                timeout.CancelAfter(request.Timeout);
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                message.Content = new StringContent(JsonConvert.SerializeObject(new { db = database, q = request.Text, format = "json" }), Encoding.UTF8, "application/json");
                try
                {
                    using (var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                    using (timeout.Token.Register(() => response.Dispose()))
                    {
                        Check(response, "Core query (check database, SQL/InfluxQL syntax and Core query limits)");
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var limited = new V1QueryReader.LimitedReadStream(stream, request.MaxCacheBytes))
                        using (var reader = new StreamReader(limited, new UTF8Encoding(false, true)))
                        using (var json = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double, MaxDepth = 64 })
                            return await V3JsonReader.ReadAsync(json, request, timeout.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (timeout.IsCancellationRequested && (ex is OperationCanceledException || ex is IOException || ex is ObjectDisposedException || ex is HttpRequestException))
                {
                    cancellation.ThrowIfCancellationRequested();
                    throw new TimeoutException("The Core query timed out. No partial result was accepted.");
                }
            }
        }
        private static void Check(HttpResponseMessage response, string operation)
        { if (!response.IsSuccessStatusCode) throw new InfluxApiException(response.StatusCode, operation); }

        public async Task<IEnumerable<CatalogResource>> ListResourcesAsync()
        {
            EnsureAlive();
            if (!string.IsNullOrWhiteSpace(Connection.Database)) return new[] { new CatalogResource(Connection.Database, CatalogResourceKind.Database) };
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            using (var response = await http.GetAsync(new Uri(endpoint, "api/v3/configure/database?format=json&show_deleted=false"), HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
            using (timeout.Token.Register(() => response.Dispose()))
            {
                Check(response, "Core database discovery (enter a database manually if listing is not permitted)");
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var limited = new V1QueryReader.LimitedReadStream(stream, 8 * 1024 * 1024))
                using (var reader = new StreamReader(limited))
                using (var json = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 })
                {
                    var data = await JToken.LoadAsync(json, timeout.Token).ConfigureAwait(false);
                    // The pinned server's exact response is covered by integration tests.
                    var rows = data as JArray;
                    if (rows == null) throw new InvalidDataException("Invalid Core database discovery response.");
                    return rows.Select(row => new CatalogResource((string)row["iox::database"], CatalogResourceKind.Database)).ToArray();
                }
            }
        }
        public async Task<IEnumerable<CatalogResource>> ListChildrenAsync(CatalogResource resource)
        {
            if (resource == null) throw new ArgumentNullException("resource");
            using (var result = await ExecuteAsync(new QueryRequest(resource.Name,
                "SELECT table_name FROM information_schema.tables WHERE table_schema = 'iox' ORDER BY table_name", QueryLanguage.Sql)).ConfigureAwait(false))
                return result.Tables.SelectMany(t => t.ReadRows().Select(r => r[t.Columns.Select(c => c.Name).ToList().IndexOf("table_name")].Format()))
                    .Distinct().Select(name => new CatalogResource(name, CatalogResourceKind.Table)).ToArray();
        }
        public static string SqlIdentifier(string name)
        { if (name == null) throw new ArgumentNullException("name"); return "\"" + name.Replace("\"", "\"\"") + "\""; }
        public static string SchemaQuery(string table, SchemaKind kind)
        {
            switch (kind)
            {
                case SchemaKind.TagKeys: return "SHOW TAG KEYS FROM " + InfluxIdentifier(table);
                case SchemaKind.TagValues: return "SHOW TAG VALUES FROM " + InfluxIdentifier(table) + " WITH KEY = \"tag_key\"";
                case SchemaKind.FieldKeys: return "SELECT column_name, data_type, is_nullable FROM information_schema.columns WHERE table_schema = 'iox' AND table_name = '"
                    + table.Replace("'", "''") + "' ORDER BY ordinal_position";
                default: throw new ArgumentOutOfRangeException("kind");
            }
        }
        private static string InfluxIdentifier(string name)
        { return "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }
        public void Dispose() { if (disposed) return; disposed = true; http.Dispose(); }
    }
}
