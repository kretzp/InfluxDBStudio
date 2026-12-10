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
    [Trait("Profile", "V3")]
    public sealed partial class V3IntegrationTests : IAsyncLifetime
    {
        private HttpClient admin;
        private string url, token, database;
        public async Task InitializeAsync()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("INFLUXSTUDIO_TEST_RUN"))) throw new InvalidOperationException("Use the isolated test harness.");
            url = Environment.GetEnvironmentVariable("INFLUXSTUDIO_TEST_V3_URL");
            var uri = new Uri(url); if (uri.Host != "127.0.0.1" || uri.Scheme != "http") throw new InvalidOperationException("Loopback test server required.");
            token = Environment.GetEnvironmentVariable("INFLUXSTUDIO_TEST_V3_TOKEN");
            admin = new HttpClient { BaseAddress = new Uri(url + "/") }; admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            database = "studio-" + Guid.NewGuid().ToString("N");
            using (var response = await Post("api/v3/configure/database", new { db = database })) Assert.True(response.IsSuccessStatusCode, "Core test database creation failed.");
            long ns = (DateTime.UtcNow.AddMinutes(-1).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond - new DateTime(1970, 1, 1).Ticks) * 100 + 123456789;
            string points = "temperature,room=a signed=9223372036854775807i,unsigned=18446744073709551615u,value=42.5,active=true,label=\"Grüße, \\\"quoted\\\"\" " + ns
                + "\ntemperature,room=b signed=2i,unsigned=1u,value=43.5,active=false " + (ns + 1);
            using (var response = await admin.PostAsync("api/v3/write_lp?db=" + database + "&precision=nanosecond", new StringContent(points)))
                Assert.True(response.IsSuccessStatusCode, "Core test seeding failed (HTTP " + (int)response.StatusCode + ").");
        }
        private Task<HttpResponseMessage> Post(string path, object payload)
        { return admin.PostAsync(path, new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json")); }
        private IInfluxSession Session(bool manual = true, string secret = null)
        {
            var c = V3Tests.Connection(url); c.Database = manual ? database : null; c.Token = secret ?? token;
            return InfluxDbClientFactory.CreateSession(c);
        }
        [Theory]
        [InlineData(QueryLanguage.Sql)] [InlineData(QueryLanguage.InfluxQL)]
        public async Task Native_query_types_nanoseconds_nulls_empty_errors_and_export(QueryLanguage language)
        {
            using (var session = Session())
            {
                Assert.True((await session.PingAsync()).Success);
                using (var result = await session.Queries.ExecuteAsync(new QueryRequest(database, "SELECT * FROM temperature ORDER BY time", language, previewRowLimit: 1)))
                {
                    Assert.Equal(2, result.RowCount); Assert.Equal(1, result.PreviewCount);
                    var table = result.Tables.Single(); var rows = table.ReadRows().ToArray();
                    int signed = table.Columns.Select(c => c.Name).ToList().IndexOf("signed");
                    int unsigned = table.Columns.Select(c => c.Name).ToList().IndexOf("unsigned");
                    Assert.Equal(long.MaxValue, rows[0][signed].Value); Assert.Equal(ulong.MaxValue, rows[0][unsigned].Value);
                    Assert.Contains(rows[0], v => v.Format().Contains(".123456789")); Assert.Contains(rows[1], v => v.Value == null);
                    using (var writer = new System.IO.StringWriter())
                    {
                        QueryExporter.WriteJsonBundle(writer, result); var bundle = JObject.Parse(writer.ToString());
                        Assert.Equal(2, (long)bundle["rowCount"]); Assert.Contains("18446744073709551615", writer.ToString());
                    }
                    using (var writer = new System.IO.StringWriter()) { await QueryExporter.WriteCsvAsync(writer, table, table.ReadRows()); Assert.Contains("Grüße", writer.ToString()); }
                }
                using (var empty = await session.Queries.ExecuteAsync(new QueryRequest(database, "SELECT * FROM temperature WHERE time > now()", language))) Assert.Equal(0, empty.RowCount);
                await Assert.ThrowsAsync<InfluxApiException>(() => session.Queries.ExecuteAsync(new QueryRequest(database, "THIS IS INVALID !!!", language)));
            }
        }
        [Fact]
        public async Task Discovery_schema_and_token_failures_use_only_Core_endpoints()
        {
            using (var session = Session(manual: false)) Assert.Contains(await session.Catalog.ListResourcesAsync(), r => r.Name == database);
            using (var session = Session())
            {
                Assert.Contains(await session.Catalog.ListChildrenAsync(new CatalogResource(database, CatalogResourceKind.Database)), r => r.Name == "temperature" && r.Kind == CatalogResourceKind.Table);
                foreach (SchemaKind kind in Enum.GetValues(typeof(SchemaKind)))
                {
                    string q = V3CoreSession.SchemaQuery("temperature", kind).Replace("\"tag_key\"", "\"room\"");
                    using (var result = await session.Queries.ExecuteAsync(new QueryRequest(database, q, kind == SchemaKind.FieldKeys ? QueryLanguage.Sql : QueryLanguage.InfluxQL)))
                        Assert.True(result.RowCount > 0);
                }
            }
            using (var session = Session(secret: "invalid-core-token"))
            {
                var error = await Assert.ThrowsAsync<InfluxApiException>(() => session.Queries.ExecuteAsync(new QueryRequest(database, "SELECT 1", QueryLanguage.Sql)));
                Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
            }
        }
        public async Task DisposeAsync()
        {
            if (admin == null) return;
            if (database != null) using (await admin.DeleteAsync("api/v3/configure/database?db=" + database + "&hard_delete_at=now")) { }
            admin.Dispose();
        }
    }
}
