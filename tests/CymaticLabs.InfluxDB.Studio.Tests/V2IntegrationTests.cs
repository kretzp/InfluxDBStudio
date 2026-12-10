using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using CymaticLabs.InfluxDB.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Integration")]
    [Trait("Profile", "V2")]
    public sealed partial class V2IntegrationTests : IAsyncLifetime
    {
        private HttpClient admin;
        private string url, org, orgId, bucket, bucketId, readToken;
        private string otherOrgId;
        private string adminToken, orgToken;
        public async Task InitializeAsync()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("INFLUXSTUDIO_TEST_RUN"))) throw new InvalidOperationException("Use the isolated test harness.");
            url = Environment.GetEnvironmentVariable("INFLUXSTUDIO_TEST_V2_URL");
            var uri = new Uri(url); if (uri.Host != "127.0.0.1" || uri.Scheme != "http") throw new InvalidOperationException("Loopback test server required.");
            adminToken = Environment.GetEnvironmentVariable("INFLUXSTUDIO_TEST_V2_TOKEN");
            admin = new HttpClient { BaseAddress = new Uri(url + "/") };
            admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Token", adminToken);
            org = "org-" + Guid.NewGuid().ToString("N"); bucket = "bucket-" + Guid.NewGuid().ToString("N");
            orgId = (string)(await Post("api/v2/orgs", new { name = org }))["id"];
            otherOrgId = (string)(await Post("api/v2/orgs", new { name = org + "-other" }))["id"];
            await Post("api/v2/buckets", new { orgID = otherOrgId, name = "other-bucket", retentionRules = new object[0] });
            bucketId = (string)(await Post("api/v2/buckets", new { orgID = orgId, name = bucket, retentionRules = new object[0] }))["id"];
            await Post("api/v2/buckets", new { orgID = orgId, name = bucket + "-empty", retentionRules = new object[0] });
            readToken = (string)(await Post("api/v2/authorizations", new { orgID = orgId,
                permissions = new[] { new { action = "read", resource = new { type = "buckets", id = bucketId, orgID = orgId } } } }))["token"];
            orgToken = (string)(await Post("api/v2/authorizations", new { orgID = orgId,
                permissions = new[] {
                    new { action = "read", resource = new { type = "buckets", orgID = orgId } },
                    new { action = "read", resource = new { type = "orgs", orgID = orgId } },
                    new { action = "read", resource = new { type = "dbrp", orgID = orgId } } } }))["token"];
            // Write independently of the app, which intentionally exposes no v2 write service.
            long ns = (DateTime.UtcNow.Date.AddHours(1).Ticks - new DateTime(1970, 1, 1).Ticks) * 100 + 123456789;
            using (var response = await admin.PostAsync("api/v2/write?orgID=" + orgId + "&bucket=" + bucketId + "&precision=ns",
                new StringContent("temperature,room=a count=9223372036854775807i,value=42.5 " + ns + "\ntemperature,room=b count=2i,value=43.5 " + (ns + 1))))
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        private async Task<JObject> Post(string path, object payload)
        {
            using (var response = await admin.PostAsync(path, new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json")))
            {
                Assert.True(response.IsSuccessStatusCode, "Test setup API failed: " + path + " (" + (int)response.StatusCode + ")");
                return JObject.Parse(await response.Content.ReadAsStringAsync());
            }
        }
        private IInfluxSession Session(bool readOnly = false, bool manualBucket = true, bool manualDbrp = false, string token = null)
        {
            var c = V2Tests.Connection(url); c.Organization = org; c.OrganizationId = orgId;
            c.Bucket = manualBucket ? bucket : null; c.BucketId = manualBucket ? bucketId : null;
            if (manualDbrp) { c.Database = "studio_database"; c.RetentionPolicy = "studio_rp"; }
            c.Token = token ?? (readOnly ? readToken : orgToken);
            return InfluxDbClientFactory.CreateSession(c);
        }
        private string Flux { get { return "from(bucket: " + V2Session.FluxString(bucket) + ") |> range(start: -2d)"; } }

        [Fact]
        public async Task Read_only_token_browses_schema_executes_Flux_and_exports_all_tables()
        {
            using (var session = Session(readOnly: true))
            {
                Assert.True((await session.PingAsync()).Success);
                Assert.Equal(bucket, (await session.Catalog.ListResourcesAsync()).Single().Name);
                Assert.Contains(await session.Catalog.ListChildrenAsync(new CatalogResource(bucket, CatalogResourceKind.Bucket)), r => r.Name == "temperature");
                foreach (SchemaKind kind in Enum.GetValues(typeof(SchemaKind)))
                using (var schema = await session.Queries.ExecuteAsync(new QueryRequest(bucket, V2Session.SchemaQuery(bucket, "temperature", kind, "room"), QueryLanguage.Flux)))
                    Assert.True(schema.RowCount > 0);
                using (var result = await session.Queries.ExecuteAsync(new QueryRequest(bucket, Flux, QueryLanguage.Flux, previewRowLimit: 1)))
                {
                    Assert.Equal(4, result.RowCount); Assert.True(result.Tables.Count >= 2); Assert.Equal(1, result.PreviewCount);
                    var values = result.Tables.SelectMany(t => t.ReadRows().SelectMany(r => r)).ToArray();
                    Assert.Contains(values, v => v.Kind == QueryValueKind.Int64 && Equals(v.Value, long.MaxValue));
                    Assert.Contains(values, v => v.Kind == QueryValueKind.Timestamp && v.Format().EndsWith(".123456789Z"));
                    using (var writer = new System.IO.StringWriter()) { QueryExporter.WriteJsonBundle(writer, result); Assert.Equal(4, (long)JObject.Parse(writer.ToString())["rowCount"]); }
                }
                using (var empty = await session.Queries.ExecuteAsync(new QueryRequest(bucket, Flux + " |> filter(fn: (r) => false)", QueryLanguage.Flux))) Assert.Equal(0, empty.RowCount);
                await Assert.ThrowsAsync<InfluxApiException>(() => session.Queries.ExecuteAsync(new QueryRequest(bucket, "this is invalid flux !!!", QueryLanguage.Flux)));
                using (var writer = new HttpClient())
                {
                    writer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Token", readToken);
                    using (var response = await writer.PostAsync(url + "/api/v2/write?orgID=" + orgId + "&bucket=" + bucketId, new StringContent("m v=1")))
                        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden);
                }
            }
        }
        [Fact]
        public async Task Discovery_stays_in_selected_organization_and_invalid_token_is_rejected()
        {
            using (var session = Session(manualBucket: false))
            {
                var resources = (await session.Catalog.ListResourcesAsync()).ToArray();
                Assert.Contains(resources, r => r.Name == bucket); Assert.Contains(resources, r => r.Name == bucket + "-empty");
                Assert.DoesNotContain(resources, r => r.Name == "other-bucket");
            }
            using (var invalid = Session(token: "invalid-token"))
            {
                var error = await Assert.ThrowsAsync<InfluxApiException>(() => invalid.Queries.ExecuteAsync(new QueryRequest(bucket, Flux, QueryLanguage.Flux)));
                Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
            }
        }
        [Fact]
        public async Task Dbrp_discovery_manual_fallback_and_missing_mapping_are_distinct()
        {
            // 2.7 also exposes virtual mappings for buckets. A unique visible mapping is usable.
            using (var session = Session())
            using (var result = await session.Queries.ExecuteAsync(new QueryRequest(bucket, "SELECT * FROM temperature"))) Assert.Equal(2, result.RowCount);
            // Explicit mappings are created only by test setup, never by the production adapter.
            await Post("api/v2/dbrps", new { orgID = orgId, bucketID = bucketId, database = "studio_database", retention_policy = "studio_rp", @default = true });
            using (var session = Session(readOnly: true, manualDbrp: true))
            using (var result = await session.Queries.ExecuteAsync(new QueryRequest(bucket, "SELECT * FROM temperature"))) Assert.Equal(2, result.RowCount);
            using (var session = Session(readOnly: true))
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Queries.ExecuteAsync(new QueryRequest(bucket, "SELECT * FROM temperature")));
                // This server exposes bucket mappings to a bucket-read token even without
                // an explicit dbrp grant. Ambiguity must still require manual selection.
                Assert.Contains("Multiple DBRP", error.Message);
                using (var result = await session.Queries.ExecuteAsync(new QueryRequest(bucket, Flux, QueryLanguage.Flux))) Assert.Equal(4, result.RowCount);
            }
            await Post("api/v2/dbrps", new { orgID = orgId, bucketID = bucketId, database = "second_database", retention_policy = "second_rp", @default = true });
            using (var session = Session())
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Queries.ExecuteAsync(new QueryRequest(bucket, "SELECT * FROM temperature")));
                Assert.Contains("Multiple DBRP", error.Message);
            }
            var missing = V2Tests.Connection(url); missing.Organization = org; missing.OrganizationId = orgId;
            missing.Bucket = "missing"; missing.BucketId = Guid.NewGuid().ToString("N").Substring(0, 16); missing.Token = adminToken;
            using (var session = InfluxDbClientFactory.CreateSession(missing))
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Queries.ExecuteAsync(new QueryRequest("missing", "SELECT * FROM temperature")));
                Assert.Contains("No visible DBRP", error.Message);
            }
        }
        [Fact]
        public async Task Read_only_queries_need_no_organization_listing_and_manual_DBRP_needs_no_discovery()
        {
            await Post("api/v2/dbrps", new { orgID = orgId, bucketID = bucketId, database = "studio_database", retention_policy = "studio_rp", @default = true });
            using (var limited = new HttpClient())
            {
                limited.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Token", readToken);
                using (var response = await limited.GetAsync(url + "/api/v2/orgs?org=" + org))
                {
                    // OSS may return a permission-filtered empty list instead of HTTP 403.
                    if (response.IsSuccessStatusCode) Assert.Empty((JArray)JObject.Parse(await response.Content.ReadAsStringAsync())["orgs"]);
                    else Assert.True(response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden);
                }
            }
            var c = V2Tests.Connection(url); c.Organization = org; c.OrganizationId = null; c.Bucket = bucket; c.BucketId = null;
            c.Database = "studio_database"; c.RetentionPolicy = "studio_rp"; c.Token = readToken;
            using (var session = InfluxDbClientFactory.CreateSession(c))
            {
                using (var result = await session.Queries.ExecuteAsync(new QueryRequest(bucket, Flux, QueryLanguage.Flux))) Assert.Equal(4, result.RowCount);
                using (var result = await session.Queries.ExecuteAsync(new QueryRequest(bucket, "SELECT * FROM temperature"))) Assert.Equal(2, result.RowCount);
            }
        }
        public async Task DisposeAsync()
        {
            if (admin == null) return;
            if (orgId != null) using (await admin.DeleteAsync("api/v2/orgs/" + orgId)) { }
            if (otherOrgId != null) using (await admin.DeleteAsync("api/v2/orgs/" + otherOrgId)) { }
            admin.Dispose();
        }
    }
}
