using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CymaticLabs.InfluxDB.Data;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Integration")]
    [Trait("Profile", "V1")]
    public sealed class V1IntegrationTests
    {
        private static InfluxDbClient Client(bool authenticated, string username = null, string password = null)
        {
            // Only tools/test.ps1 supplies these ephemeral, loopback-only test instances.
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("INFLUXSTUDIO_TEST_RUN")))
                throw new InvalidOperationException("Run tools/test.ps1 -Suite Integration -Profile V1; no production server is accepted.");
            string value = Environment.GetEnvironmentVariable(authenticated ? "INFLUXSTUDIO_TEST_AUTH_URL" : "INFLUXSTUDIO_TEST_OPEN_URL");
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Host != "127.0.0.1" || uri.Scheme != "http")
                throw new InvalidOperationException("The integration harness must supply a loopback test URL.");
            if (authenticated && username == null)
            {
                username = Environment.GetEnvironmentVariable("INFLUXSTUDIO_TEST_ADMIN");
                password = Environment.GetEnvironmentVariable("INFLUXSTUDIO_TEST_PASSWORD");
            }
            // The existing connection dialog represents absent credentials as empty strings.
            username = username ?? "";
            password = password ?? "";
            return InfluxDbClientFactory.Create(new InfluxDbConnection("integration", "Integration", uri.Host, (ushort)uri.Port, username, password, false));
        }

        private static string Unique(string suffix)
        {
            return "studio_test_" + Guid.NewGuid().ToString("N") + "_" + suffix;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Database_schema_query_cq_backfill_and_cleanup(bool authenticated)
        {
            var client = Client(authenticated);
            var database = Unique("db");
            var other = Unique("other");
            try
            {
                var ping = await client.PingAsync();
                Assert.True(ping.Success);
                Assert.Equal("1.8.10", ping.Version);
                Assert.True((await client.CreateDatabaseAsync(database)).Success);
                Assert.True((await client.CreateDatabaseAsync(other)).Success);
                Assert.Contains(database, await client.GetDatabaseNamesAsync());
                Assert.True((await client.CreateRetentionPolicyAsync(database, "short", "1d", 1)).Success);
                Assert.Contains(await client.GetRetentionPoliciesAsync(database), rp => rp.Name == "short");
                Assert.True((await client.AlterRetentionPolicyAsync(database, "short", "2d", 1)).Success);

                var from = DateTime.UtcNow.AddMinutes(-10);
                // Seed through the server's HTTP write endpoint; this is a query/admin regression suite.
                await WritePoints(client, database, from);
                Assert.Contains("temperature", await client.GetMeasurementNamesAsync(database));
                Assert.Contains("room", await client.GetTagKeysAsync(database, "temperature"));
                Assert.Contains(await client.GetTagValuesAsync(database, "temperature", "room"), tag => tag.Name == "room" && tag.Value == "kitchen");
                Assert.Contains(await client.GetFieldKeysAsync(database, "temperature"), field => field.Name == "value" && field.Type == "float");
                Assert.NotEmpty(await client.GetSeriesNamesAsync(database, "temperature"));
                var data = (await client.QueryAsync(database, "SELECT * FROM temperature")).ToList();
                Assert.Equal(3, data.Sum(s => s.Values.Count));
                Assert.Empty(await client.QueryAsync(database, "SELECT * FROM absent"));
                var grouped = (await client.QueryAsync(database, "SELECT mean(value) FROM temperature GROUP BY room")).ToList();
                Assert.Equal(2, grouped.Count);
                Assert.Contains(grouped, s => s.Tags["room"] == "kitchen");
                Assert.Equal(21.0, Convert.ToDouble(grouped.Single(s => s.Tags["room"] == "kitchen").Values[0][1]));
                await Assert.ThrowsAnyAsync<Exception>(() => client.QueryAsync(database, "INVALID QUERY"));

                Assert.True((await client.CreateContinuousQueryAsync(new InfluxDbCqParams
                {
                    Database = database, Name = "test_cq", Source = "temperature", Destination = "downsampled",
                    Interval = "1m", SubQueries = new[] { "mean(value) AS value" }, FillType = InfluxDbFillTypes.None
                })).Success);
                Assert.Contains(await client.GetContinousQueriesAsync(database), cq => cq.Name == "test_cq");
                Assert.True((await client.BackfillAsync(database, new InfluxDbBackfillParams
                {
                    Source = "temperature", Destination = "backfilled", Interval = "1m",
                    SubQueries = new[] { "mean(value) AS value" }, FromTime = from.AddMinutes(-1),
                    ToTime = from.AddMinutes(2), FillType = InfluxDbFillTypes.None
                })).Success);
                Assert.NotEmpty(await client.QueryAsync(database, "SELECT * FROM backfilled"));
                Assert.True((await client.DropContinuousQueryAsync(database, "test_cq")).Success);
                Assert.DoesNotContain(await client.GetContinousQueriesAsync(database), cq => cq.Name == "test_cq");

                Assert.NotNull(await client.GetDiagnosticsAsync());
                Assert.NotNull(await client.GetStatsAsync());
                // SHOW QUERIES includes itself and verifies column mapping against a real server.
                Assert.NotEmpty(await client.GetRunningQueriesAsync());
                // Nonexistent PID exercises the supported KILL QUERY endpoint safely.
                var kill = await client.KillQueryAsync(int.MaxValue);
                Assert.Contains("error", kill.Body); // This API returns the server error body instead of throwing.
                Assert.True((await client.DropSeriesAsync(database, "temperature")).Success);
                Assert.Empty(await client.QueryAsync(database, "SELECT * FROM temperature"));
                Assert.True((await client.DropMeasurementAsync(database, "backfilled")).Success);
                Assert.DoesNotContain("backfilled", await client.GetMeasurementNamesAsync(database));
                Assert.True((await client.DropRetentionPolicyAsync(database, "short")).Success);
                Assert.True((await client.DropDatabaseAsync(database)).Success);
                // Keep 'other' until after this check: the legacy library cannot parse
                // SHOW DATABASES when the server has no databases at all.
                Assert.DoesNotContain(database, await client.GetDatabaseNamesAsync());
            }
            finally
            {
                // Only GUID-named databases created by this test are ever deleted.
                await client.DropDatabaseAsync(database);
                await client.DropDatabaseAsync(other);
            }
        }

        private static async Task WritePoints(InfluxDbClient client, string database, DateTime from)
        {
            // Seed with the v1 HTTP write API via the real server, then query through the application.
            using (var http = new System.Net.Http.HttpClient())
            {
                http.Timeout = TimeSpan.FromSeconds(15);
                var c = client.Connection;
                if (!string.IsNullOrEmpty(c.Username))
                    http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
                        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(c.Username + ":" + c.Password)));
                long seconds = (long)(from - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                var lines = "temperature,room=kitchen value=20.0,active=true " + seconds + "\n" +
                    "temperature,room=kitchen value=22.0,active=false " + (seconds + 1) + "\n" +
                    "temperature,room=office value=18.0,active=true " + seconds;
                var response = await http.PostAsync(c.HttpConnectionString + "/write?db=" + database + "&precision=s", new System.Net.Http.StringContent(lines));
                Assert.Equal(System.Net.HttpStatusCode.NoContent, response.StatusCode);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Neutral_query_pipeline_merges_real_chunks_and_exports_beyond_preview(bool authenticated)
        {
            var client = Client(authenticated);
            var database = Unique("stream");
            try
            {
                await client.CreateDatabaseAsync(database);
                var now = DateTime.UtcNow.AddMinutes(-20);
                var second = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, DateTimeKind.Utc);
                long ns = (second.Ticks - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks) * 100 + 123456789;
                var payload = new System.Text.StringBuilder();
                for (int i = 0; i < 2505; i++)
                    payload.Append("many,room=").Append(i % 2 == 0 ? "a" : "b")
                        .Append(" value=42.5,count=9223372036854775807i,active=true ")
                        .Append(ns + i).Append('\n');
                using (var http = new System.Net.Http.HttpClient())
                {
                    var c = client.Connection;
                    if (authenticated) http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
                        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(c.Username + ":" + c.Password)));
                    using (var response = await http.PostAsync(c.HttpConnectionString + "/write?db=" + database + "&precision=ns", new System.Net.Http.StringContent(payload.ToString())))
                        Assert.Equal(System.Net.HttpStatusCode.NoContent, response.StatusCode);
                }
                var session = (IInfluxSession)client;
                using (var result = await session.Queries.ExecuteAsync(new QueryRequest(database, "SELECT * FROM many GROUP BY room", previewRowLimit: 2)))
                {
                    Assert.True(result.BatchCount > 1, "The server must return actual chunked query batches.");
                    Assert.Equal(2, result.Tables.Count); Assert.Equal(2505, result.RowCount);
                    Assert.Equal(2, result.PreviewCount); Assert.True(result.PreviewTruncated); Assert.True(result.IsComplete);
                    var table = result.Tables.Single(t => t.Tags["room"] == "a");
                    var first = table.ReadRows().First();
                    int count = table.Columns.Select((column, index) => new { column.Name, Index = index }).Single(column => column.Name == "count").Index;
                    Assert.Equal(long.MaxValue, first[count].Value);
                    Assert.Equal(second.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + ".123456789Z", first[0].Format());
                    using (var writer = new System.IO.StringWriter())
                    {
                        QueryExporter.WriteJsonBundle(writer, result);
                        var bundle = Newtonsoft.Json.Linq.JObject.Parse(writer.ToString());
                        Assert.Equal(2505, (long)bundle["rowCount"]);
                        Assert.Equal(2505, bundle["tables"].Sum(t => ((Newtonsoft.Json.Linq.JArray)t["rows"]).Count));
                    }
                }
            }
            finally
            {
                await client.DropDatabaseAsync(database);
                ((IInfluxSession)client).Dispose();
            }
        }

        [Fact]
        public async Task Admin_and_restricted_user_privileges_are_enforced()
        {
            var admin = Client(true);
            var database = Unique("permissions");
            var username = Unique("reader");
            string password = Guid.NewGuid().ToString("N");
            try
            {
                await admin.CreateDatabaseAsync(database);
                await WritePoints(admin, database, DateTime.UtcNow.AddMinutes(-1));
                Assert.True((await admin.CreateUserAsync(username, password, false)).Success);
                Assert.Contains(await admin.GetUsersAsync(), user => user.Name == username);
                Assert.True((await admin.GrantPrivilegeAsync(username, InfluxDbPrivileges.Read, database)).Success);
                Assert.Contains(await admin.GetPrivilegesAsync(username), grant => grant.Database == database && grant.Privilege == InfluxDbPrivileges.Read);
                var reader = Client(true, username, password);
                Assert.NotEmpty(await reader.QueryAsync(database, "SELECT * FROM temperature"));
                await Assert.ThrowsAnyAsync<Exception>(() => reader.CreateDatabaseAsync(Unique("forbidden")));
                await Assert.ThrowsAnyAsync<Exception>(() => reader.DropMeasurementAsync(database, "temperature"));
                await Assert.ThrowsAnyAsync<Exception>(() => Client(true, username, "wrong").QueryAsync(database, "SELECT * FROM temperature"));
                Assert.True((await admin.RevokePrivilegeAsync(username, InfluxDbPrivileges.Read, database)).Success);
                await Assert.ThrowsAnyAsync<Exception>(() => reader.QueryAsync(database, "SELECT * FROM temperature"));
                Assert.True((await admin.GrantAdministratorAsync(username)).Success);
                Assert.Contains(await admin.GetUsersAsync(), user => user.Name == username && user.IsAdmin);
                Assert.True((await admin.RevokeAdministratorAsync(username)).Success);
                Assert.True((await admin.GrantPrivilegeAsync(username, InfluxDbPrivileges.Read, database)).Success);
                Assert.NotEmpty(await reader.QueryAsync(database, "SELECT * FROM temperature"));
                var newPassword = Guid.NewGuid().ToString("N");
                Assert.True((await admin.SetPasswordAsync(username, newPassword)).Success);
                await Assert.ThrowsAnyAsync<Exception>(() => reader.QueryAsync(database, "SELECT * FROM temperature"));
                Assert.NotEmpty(await Client(true, username, newPassword).QueryAsync(database, "SELECT * FROM temperature"));
            }
            finally
            {
                await admin.DropUserAsync(username);
                await admin.DropDatabaseAsync(database);
            }
            Assert.DoesNotContain(await admin.GetUsersAsync(), user => user.Name == username);
        }
    }
}
