using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    public enum NativeResourceKind { Bucket, Dbrp, Database, Table }

    // A snapshot belongs to exactly one live session. Callers cannot manufacture a deletion target.
    public sealed class NativeResource
    {
        internal object Owner { get; private set; }
        internal JObject Data { get; private set; }
        public NativeResourceKind Kind { get; private set; }
        public string Id { get; private set; }
        public string Name { get; private set; }
        public string OrganizationId { get; private set; }
        public string Parent { get; private set; }
        public string BucketId { get; private set; }
        public string RetentionPolicy { get; private set; }
        public long RetentionSeconds { get; private set; }
        public string Retention { get; private set; }
        public bool IsDefault { get; private set; }
        public bool IsProtected { get; private set; }
        internal NativeResource(object owner, NativeResourceKind kind, JObject data)
        {
            Owner = owner; Kind = kind; Data = (JObject)data.DeepClone();
            Id = (string)data["id"]; Name = (string)data["name"]; OrganizationId = (string)data["orgID"];
            Parent = (string)data["parent"]; BucketId = (string)data["bucketID"];
            RetentionPolicy = (string)data["retention_policy"]; IsDefault = (bool?)data["default"] ?? false;
            Retention = (string)data["retention_period"];
            IsProtected = kind == NativeResourceKind.Dbrp ? ((bool?)data["virtual"] ?? false)
                : kind == NativeResourceKind.Bucket ? (string)data["type"] != "user"
                : (kind == NativeResourceKind.Database ? Name : Parent ?? "").StartsWith("_", StringComparison.Ordinal);
            RetentionSeconds = data["retentionRules"] is JArray ? ((JArray)data["retentionRules"]).Sum(r => (long?)r["everySeconds"] ?? 0) : 0;
        }
        public string Identity
        {
            get
            {
                return Kind + " " + JsonConvert.SerializeObject(Name) + (Id == null ? "" : " [ID=" + Id + "]")
                    + (OrganizationId == null ? "" : "; OrgID=" + OrganizationId)
                    + (Parent == null ? "" : "; Database=" + JsonConvert.SerializeObject(Parent))
                    + (BucketId == null ? "" : "; BucketID=" + BucketId)
                    + (RetentionPolicy == null ? "" : "; RP=" + JsonConvert.SerializeObject(RetentionPolicy) + "; default=" + IsDefault)
                    + (Kind == NativeResourceKind.Bucket ? "; retention seconds=" + RetentionSeconds : "")
                    + (Kind == NativeResourceKind.Database ? "; retention=" + (Retention ?? "not reported") : "")
                    + (IsProtected ? "; protected/virtual" : "");
            }
        }
        public override string ToString() { return Identity; }
    }
    public interface IBucketAdministration
    {
        Task<string> GetOrganizationIdAsync();
        Task<IReadOnlyList<NativeResource>> ReadBucketsAsync();
        Task<NativeResource> CreateBucketAsync(string name, long retentionSeconds);
        Task<NativeResource> UpdateBucketAsync(NativeResource bucket, string name, long retentionSeconds);
        Task DeleteBucketAsync(NativeResource bucket);
        Task<IReadOnlyList<NativeResource>> ReadDbrpAsync(NativeResource bucket);
        Task<NativeResource> CreateDbrpAsync(NativeResource bucket, string database, string policy, bool isDefault);
        Task<NativeResource> UpdateDbrpAsync(NativeResource mapping, string policy, bool isDefault);
        Task DeleteDbrpAsync(NativeResource mapping);
    }
    public interface ICoreAdministration
    {
        Task<IReadOnlyList<NativeResource>> ReadDatabasesAsync();
        Task<NativeResource> CreateDatabaseAsync(string name, string retention);
        Task<NativeResource> UpdateRetentionAsync(NativeResource database, string retention);
        Task DeleteDatabaseAsync(NativeResource database);
        Task<IReadOnlyList<NativeResource>> ReadTablesAsync(NativeResource database);
        Task<NativeResource> CreateTableAsync(NativeResource database, string name, IEnumerable<string> tags, IDictionary<string, string> fields);
        Task AddColumnsAsync(NativeResource table, IEnumerable<string> tags, IDictionary<string, string> fields);
        Task DeleteTableAsync(NativeResource table);
    }
    internal static class NativeAdminRequest
    {
        internal static void Name(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 1024 || value.Any(char.IsControl)) throw new ArgumentException("Enter a nonempty resource name without control characters (maximum 1024 characters).");
        }
        internal static async Task<JToken> SendAsync(HttpClient http, Uri endpoint, HttpMethod method, string path, object payload = null)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            using (var message = new HttpRequestMessage(method, new Uri(endpoint, path)))
            {
                if (payload != null) message.Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");
                try
                {
                    using (var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                    using (timeout.Token.Register(() => response.Dispose()))
                    {
                        if (!response.IsSuccessStatusCode) throw new InfluxApiException(response.StatusCode, "Native resource action (refresh state before retrying)");
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var limited = new V1QueryReader.LimitedReadStream(stream, 8 * 1024 * 1024))
                        using (var reader = new StreamReader(limited))
                        using (var json = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 })
                        {
                            if (!await json.ReadAsync(timeout.Token).ConfigureAwait(false)) return JValue.CreateNull();
                            var result = await JToken.LoadAsync(json, timeout.Token).ConfigureAwait(false);
                            if (await json.ReadAsync(timeout.Token).ConfigureAwait(false)) throw new InvalidDataException("Unexpected resource response. Refresh state before retrying.");
                            return result;
                        }
                    }
                }
                catch (Exception ex) when (timeout.IsCancellationRequested && !(ex is InfluxApiException))
                { throw new TimeoutException("Resource action timed out; its outcome may be unknown. Refresh state before retrying. No automatic retry was made.", ex); }
            }
        }
    }
}
