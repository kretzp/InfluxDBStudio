using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CymaticLabs.InfluxDB.Data;
using Newtonsoft.Json;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class V3Tests
    {
        internal static InfluxDbConnection Connection(string endpoint)
        {
            var c = new InfluxDbConnection { Id = Guid.NewGuid().ToString("N"), Name = "Core", Endpoint = endpoint,
                Generation = InfluxGeneration.V3, Edition = InfluxEdition.V3Core, AuthMode = ConnectionAuthMode.Token, Database = "database" };
            c.Token = "test-core-token"; return c;
        }
        internal const string Rows = "[{\"time\":\"2026-01-01T00:00:00.123456789\",\"signed\":9223372036854775807,\"unsigned\":18446744073709551615,\"active\":true,\"label\":\"Grüße, \\\"quoted\\\"\\nline\",\"empty\":null},{\"empty\":null,\"label\":\"second\",\"active\":false,\"unsigned\":1,\"signed\":2,\"time\":\"2026-01-01T00:00:01\"}]";
        [Theory]
        [InlineData(QueryLanguage.Sql, "query_sql")]
        [InlineData(QueryLanguage.InfluxQL, "query_influxql")]
        public async Task Native_queries_use_Bearer_post_and_common_lossless_cache(QueryLanguage language, string path)
        {
            using (var server = new FixtureServer(null, bodyOverride: Rows))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port + "/proxy/")))
            using (var result = await session.Queries.ExecuteAsync(new QueryRequest("database", "SELECT * FROM m", language, previewRowLimit: 1)))
            {
                Assert.Equal(2, result.RowCount); Assert.Equal(1, result.PreviewCount); Assert.Single(result.Tables);
                var row = result.Tables[0].ReadRows().First();
                Assert.Equal(long.MaxValue, row[1].Value); Assert.Equal(ulong.MaxValue, row[2].Value); Assert.Equal(true, row[3].Value); Assert.Null(row[5].Value);
                Assert.Equal("2026-01-01T00:00:00.123456789", row[0].Format());
                Assert.Contains("POST /proxy/api/v3/" + path, server.Request()); Assert.Contains("Authorization: Bearer test-core-token", server.Request());
                Assert.DoesNotContain("test-core-token", server.Request().Split('\n')[0]); Assert.DoesNotContain("org", server.Request());
                using (var writer = new StringWriter()) { QueryExporter.WriteJsonBundle(writer, result); Assert.Contains("18446744073709551615", writer.ToString()); }
                Assert.False(session is IV1Administration); Assert.False(session.Capabilities.Supports(InfluxCapability.ManageDatabases));
                await Assert.ThrowsAsync<CapabilityNotSupportedException>(() => session.Queries.ExecuteAsync(new QueryRequest("database", "q", QueryLanguage.Flux)));
                Assert.Single(server.Requests);
            }
        }
        [Theory]
        [InlineData(401)] [InlineData(403)] [InlineData(404)]
        public async Task Discovery_failure_preserves_profile_and_manual_database_bypasses_listing(int status)
        {
            using (var server = new FixtureServer(null, status: status))
            {
                var c = Connection("http://127.0.0.1:" + server.Port); c.Database = null;
                using (var session = InfluxDbClientFactory.CreateSession(c))
                {
                    var error = await Assert.ThrowsAsync<InfluxApiException>(() => session.Catalog.ListResourcesAsync());
                    Assert.Equal(status, (int)error.StatusCode); Assert.Equal(InfluxEdition.V3Core, session.Profile.Edition);
                    Assert.Single(server.Requests); Assert.Contains("GET /api/v3/configure/database", server.Request());
                }
                c.Database = "manual";
                using (var session = InfluxDbClientFactory.CreateSession(c)) Assert.Equal("manual", (await session.Catalog.ListResourcesAsync()).Single().Name);
                Assert.Single(server.Requests);
            }
        }
        [Theory]
        [InlineData("{}")]
        [InlineData("[{\"a\":1,\"a\":2}]")]
        [InlineData("[1]")]
        [InlineData("[{\"a\":1}")]
        [InlineData("[] {}")]
        public async Task Invalid_Core_results_fail_and_delete_owned_cache(string body)
        {
            var root = Path.Combine(Path.GetTempPath(), "studio-core-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                using (var reader = new JsonTextReader(new StringReader(body)) { DateParseHandling = DateParseHandling.None })
                {
                    var request = new QueryRequest("db", "q", QueryLanguage.Sql) { CacheRootDirectory = root };
                    await Assert.ThrowsAnyAsync<Exception>(() => V3JsonReader.ReadAsync(reader, request, CancellationToken.None));
                    Assert.Empty(Directory.GetFileSystemEntries(root));
                }
            }
            finally { Directory.Delete(root); }
        }
        [Fact]
        public async Task Empty_Core_array_is_empty_and_response_limits_are_enforced()
        {
            using (var server = new FixtureServer(null, bodyOverride: "[]"))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port)))
            using (var result = await session.Queries.ExecuteAsync(new QueryRequest("db", "q", QueryLanguage.Sql))) Assert.Equal(0, result.RowCount);
            using (var server = new FixtureServer(null, bodyOverride: Rows))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port)))
                await Assert.ThrowsAsync<InvalidDataException>(() => session.Queries.ExecuteAsync(new QueryRequest("db", "q", QueryLanguage.Sql, maxCacheBytes: 10)));
        }
        [Fact]
        public async Task Sparse_Core_rows_keep_late_columns_and_pad_preview_and_full_export_with_nulls()
        {
            using (var server = new FixtureServer(null, bodyOverride: "[{},{\"a\":1},{\"b\":2}]"))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port)))
            using (var result = await session.Queries.ExecuteAsync(new QueryRequest("db", "q", QueryLanguage.Sql)))
            {
                var table = result.Tables.Single(); var rows = table.ReadRows().ToArray();
                Assert.Equal(new[] { "a", "b" }, table.Columns.Select(c => c.Name)); Assert.Equal(3, result.RowCount);
                Assert.All(rows[0], v => Assert.Null(v.Value)); Assert.Null(rows[1][1].Value); Assert.Null(rows[2][0].Value);
                Assert.All(table.PreviewRows, r => Assert.Equal(2, r.Count));
                using (var writer = new StringWriter()) { QueryExporter.WriteJsonRows(writer, table, table.ReadRows()); Assert.Contains("\"b\": null", writer.ToString()); }
            }
        }
        [Fact]
        public async Task Late_Core_columns_cannot_expand_preview_beyond_the_cell_budget()
        {
            var late = new Newtonsoft.Json.Linq.JObject();
            for (int i = 0; i < 500; i++) late["column" + i] = i;
            string body = "[" + string.Concat(Enumerable.Repeat("{},", 1000)) + late.ToString(Formatting.None) + "]";
            using (var reader = new JsonTextReader(new StringReader(body)))
            using (var result = await V3JsonReader.ReadAsync(reader, new QueryRequest("db", "q", QueryLanguage.Sql), CancellationToken.None))
            {
                Assert.Equal(1001, result.RowCount); Assert.Equal(200, result.PreviewCount);
                Assert.All(result.Tables.Single().PreviewRows, row => Assert.Equal(500, row.Count));
                Assert.Equal(499L, result.Tables.Single().ReadRows().Last()[499].Value);
            }
        }
        [Fact]
        public async Task Core_cancellation_and_timeout_interrupt_response_stream()
        {
            using (var server = new FixtureServer(null, bodyOverride: Rows, bodyDelay: 5000))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port)))
            using (var cancel = new CancellationTokenSource(150))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.Queries.ExecuteAsync(new QueryRequest("db", "q", QueryLanguage.Sql), cancel.Token));
            using (var server = new FixtureServer(null, bodyOverride: Rows, bodyDelay: 5000))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port)))
                await Assert.ThrowsAsync<TimeoutException>(() => session.Queries.ExecuteAsync(new QueryRequest("db", "q", QueryLanguage.Sql, timeout: TimeSpan.FromMilliseconds(150))));
        }
        [Fact]
        public void Core_editor_uses_SQL_without_Flux_or_v1_admin_and_disconnects_cleanly()
        {
            ExportTests.OnStaAsync(async () =>
            {
                using (var server = new FixtureServer(null, bodyOverride: Rows))
                using (var form = new AppForm(false))
                {
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var tree = (System.Windows.Forms.TreeView)typeof(AppForm).GetField("connectionsTreeView", flags).GetValue(form); tree.Nodes.Clear();
                    await (Task)typeof(AppForm).GetMethod("RenderConnection", flags).Invoke(form, new object[] { Connection("http://127.0.0.1:" + server.Port) });
                    var root = tree.Nodes[0]; var db = root.Nodes[0]; tree.SelectedNode = db;
                    typeof(AppForm).GetMethod("NewQuery", flags).Invoke(form, new object[] { db });
                    var tabs = (System.Windows.Forms.TabControl)typeof(AppForm).GetField("tabControl", flags).GetValue(form);
                    var query = (Controls.QueryControl)tabs.SelectedTab.Controls[0];
                    Assert.Equal(QueryLanguage.Sql, query.SelectedLanguage); Assert.Contains("INTERVAL '5 minutes'", query.EditorText);
                    Assert.Throws<CapabilityNotSupportedException>(() => query.SelectedLanguage = QueryLanguage.Flux);
                    await query.ExecuteRequestAsync(); Assert.Equal(2, query.LastResult.RowCount);
                    var cache = query.LastResult.CacheDirectory;
                    typeof(AppForm).GetMethod("Disconnect", flags).Invoke(form, new object[] { root });
                    Assert.Empty(AppForm.ActiveSessions); Assert.True(query.IsDisposed); Assert.False(Directory.Exists(cache));
                }
            });
        }
        [Fact]
        public void Core_validation_needs_no_organization_and_never_echoes_a_bad_token()
        {
            var c = Connection("http://127.0.0.1:1");
            using (var session = InfluxDbClientFactory.CreateSession(c)) Assert.Equal(InfluxEdition.V3Core, session.Profile.Edition);
            c.Token = "secret-value\r\nheader: x";
            Assert.DoesNotContain("secret-value", Assert.Throws<ArgumentException>(() => InfluxDbClientFactory.CreateSession(c)).ToString());
            Assert.Equal("\"a\"\"b\"", V3CoreSession.SqlIdentifier("a\"b"));
            Assert.Contains("table_name = 'a''b'", V3CoreSession.SchemaQuery("a'b", SchemaKind.FieldKeys));
        }
    }
}
