using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CymaticLabs.InfluxDB.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class V1FixtureTests
    {
        [Fact]
        public async Task Query_preserves_groups_columns_nulls_and_values()
        {
            using (var server = new FixtureServer("query.json"))
            {
                var results = (await server.Client().QueryAsync("studio_fixture", "SELECT * FROM temperature GROUP BY room")).ToList();
                Assert.Equal(2, results.Count);
                Assert.Equal("temperature", results[0].Name);
                Assert.Equal("Küche", results[0].Tags["room"]);
                Assert.Equal(new[] { "time", "value", "active", "note" }, results[0].Columns);
                Assert.Equal(21.5, Convert.ToDouble(results[0].Values[0][1]));
                Assert.Equal(true, results[0].Values[0][2]);
                Assert.Null(results[0].Values[0][3]);
                Assert.Equal("office", results[1].Tags["room"]);
                Assert.Equal(1, results[0].GetColumnIndex("value"));
                Assert.Equal(-1, results[0].GetColumnIndex("missing"));
                var request = Uri.UnescapeDataString(server.Request().Replace("+", " "));
                Assert.Contains("studio_fixture", request);
                Assert.Contains("SELECT * FROM temperature GROUP BY room", request);
                // The transport removes the legacy library's URL credentials and uses Basic auth.
                Assert.Contains(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("fixture-user:fixture-password")), server.Request());
                Assert.DoesNotContain("fixture-password", server.Request().Split('\n')[0]);
            }
        }

        [Fact]
        public async Task Empty_query_returns_no_series()
        {
            using (var server = new FixtureServer("empty.json"))
                Assert.Empty(await server.Client().QueryAsync("studio_fixture", "SELECT * FROM absent"));
        }

        [Fact]
        public async Task Characterize_legacy_empty_database_list_parser_failure()
        {
            // Existing upstream limitation. Do not silently bless it as a valid empty list.
            using (var server = new FixtureServer("empty-databases.json"))
                await Assert.ThrowsAsync<ArgumentNullException>(() => server.Client().GetDatabaseNamesAsync());
        }

        [Fact]
        public async Task Metadata_uses_existing_database_and_measurement_adapter()
        {
            using (var server = new FixtureServer("databases.json"))
            {
                Assert.Equal(new[] { "studio_fixture", "other" }, await server.Client().GetDatabaseNamesAsync());
                Assert.Contains("SHOW DATABASES", Uri.UnescapeDataString(server.Request().Replace("+", " ")));
            }
            using (var server = new FixtureServer("measurements.json"))
                Assert.Equal(new[] { "temperature" }, await server.Client().GetMeasurementNamesAsync("studio_fixture"));
        }

        [Fact]
        public async Task Ping_reads_version_header()
        {
            using (var server = new FixtureServer(null, 204))
            {
                var ping = await server.Client().PingAsync();
                Assert.True(ping.Success);
                Assert.Equal("1.8.10", ping.Version);
                Assert.Contains("/ping", server.Request());
            }
        }

        [Fact]
        public async Task Running_query_mapping_and_kill_command_preserve_query_id()
        {
            using (var server = new FixtureServer("running-queries.json"))
            {
                var running = Assert.Single(await server.Client().GetRunningQueriesAsync());
                Assert.Equal(42, running.PID);
                Assert.Equal("studio_fixture", running.Database);
                Assert.Equal("1s", running.Duration);
                Assert.Equal("SELECT * FROM temperature", running.Query);
            }
            using (var server = new FixtureServer("success.json"))
            {
                Assert.True((await server.Client().KillQueryAsync(42)).Success);
                Assert.Contains("KILL QUERY 42", Uri.UnescapeDataString(server.Request().Replace("+", " ")));
            }
        }

        [Theory]
        [InlineData("error.json", 401)]
        [InlineData("error.json", 403)]
        [InlineData("error.json", 500)]
        [InlineData("query-error.json", 200)]
        public async Task Http_and_query_errors_are_not_successful_empty_results(string fixture, int status)
        {
            using (var server = new FixtureServer(fixture, status))
                await Assert.ThrowsAnyAsync<Exception>(() => server.Client().QueryAsync("studio_fixture", "INVALID"));
        }

        [Fact]
        public async Task Invalid_query_arguments_fail_before_network_access()
        {
            using (var server = new FixtureServer("empty.json"))
            {
                await Assert.ThrowsAsync<ArgumentNullException>(() => server.Client().QueryAsync(null, "SELECT * FROM temperature"));
                await Assert.ThrowsAsync<ArgumentNullException>(() => server.Client().QueryAsync("studio_fixture", " "));
                Assert.Empty(server.Requests);
            }
        }

        [Fact]
        public void Legacy_connections_round_trip_without_touching_user_settings()
        {
            var json = JObject.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(typeof(FixtureServer).Assembly.Location), "Fixtures", "legacy-settings.json")));
            // Explicit legacy importer reads old plaintext once; ordinary JSON serialization never emits it.
            var connection = SettingsRepository.Parse(json.ToString(), true).Connections[0];
            Assert.Equal("old-id", connection.Id);
            Assert.Equal("Küche", connection.Name);
            Assert.Equal("studio_fixture", connection.Database);
            Assert.Equal("http://localhost:8086", connection.HttpConnectionString);
            var exported = JObject.Parse(JsonConvert.SerializeObject(connection));
            Assert.Null(exported["HttpConnectionString"]);
            Assert.Equal("fixture-only", connection.Password);
            Assert.Null(exported["Password"]);
            var imported = exported.ToObject<InfluxDbConnection>();
            Assert.Equal(connection.Id, imported.Id);
            Assert.True(imported.NeedsSecret);
            Assert.Null(imported.Password);
            Assert.Throws<JsonReaderException>(() => JsonConvert.DeserializeObject<InfluxDbConnection>("{broken"));
        }

        [Fact]
        public void Legacy_minimal_connection_keeps_optional_fields_empty()
        {
            var connection = JsonConvert.DeserializeObject<InfluxDbConnection>("{\"Id\":\"minimal\",\"Host\":\"localhost\",\"Port\":8086}");
            Assert.Null(connection.Database);
            Assert.Null(connection.Username);
            Assert.Null(connection.Password);
            Assert.Equal("minimal", connection.Id);
        }
    }
}
