using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using CymaticLabs.InfluxDB.Data;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class V2Tests
    {
        internal static InfluxDbConnection Connection(string endpoint)
        {
            var c = new InfluxDbConnection { Id = Guid.NewGuid().ToString("N"), Name = "V2", Endpoint = endpoint,
                Generation = InfluxGeneration.V2, Edition = InfluxEdition.OssV2, AuthMode = ConnectionAuthMode.Token,
                Organization = "organization", OrganizationId = "org-id", Bucket = "bucket", BucketId = "bucket-id" };
            c.Token = "test-token"; return c;
        }
        internal const string Csv = "#datatype,string,long,dateTime:RFC3339,unsignedLong,long,boolean,string\n"
            + "#group,false,false,false,false,false,false,true\n#default,result,,,,,,\n"
            + ",result,table,_time,unsigned,signed,active,room\n"
            + ",,0,2026-01-01T00:00:00.123456789Z,18446744073709551615,9223372036854775807,true,\"ä,\\\"\"\nroom\"\n";

        [Fact]
        public async Task Flux_types_defaults_multiline_groups_and_schema_changes_survive_export()
        {
            string csv = Csv + "\n#datatype,string,long,string\n#group,false,false,false\n#default,second,,\n,result,table,_value\n,,0,hello\n";
            using (var result = await FluxCsvReader.ReadAsync(new StringReader(csv), new QueryRequest("bucket", "q", QueryLanguage.Flux, previewRowLimit: 1), CancellationToken.None))
            {
                Assert.Equal(2, result.Tables.Count); Assert.Equal(2, result.RowCount); Assert.Equal(1, result.PreviewCount);
                var row = result.Tables[0].ReadRows().Single();
                Assert.Equal("2026-01-01T00:00:00.123456789Z", row[2].Format());
                Assert.Equal(ulong.MaxValue, row[3].Value); Assert.Equal(long.MaxValue, row[4].Value); Assert.Equal(true, row[5].Value);
                Assert.Contains("room", result.Tables[0].Tags.Keys);
                using (var writer = new StringWriter()) { QueryExporter.WriteJsonBundle(writer, result); Assert.Contains("18446744073709551615", writer.ToString()); }
            }
        }
        [Theory]
        [InlineData("#datatype,string,long\n,error,reference\n,bad,1\n")]
        [InlineData("#datatype,string,long\n#group,false,false\n#default,,,\n,result,table\n,,0\n")]
        [InlineData("\"unterminated")]
        public async Task Malformed_or_error_streams_are_rejected(string csv)
        { await Assert.ThrowsAsync<InvalidDataException>(() => FluxCsvReader.ReadAsync(new StringReader(csv), new QueryRequest("bucket", "q", QueryLanguage.Flux), CancellationToken.None)); }

        [Fact]
        public async Task Flux_http_uses_token_and_org_without_org_or_bucket_discovery()
        {
            using (var server = new FixtureServer(null, bodyOverride: Csv))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port + "/proxy/")))
            {
                using (var result = await session.Queries.ExecuteAsync(new QueryRequest("bucket", "q", QueryLanguage.Flux))) Assert.Equal(1, result.RowCount);
                Assert.Equal("bucket", (await session.Catalog.ListResourcesAsync()).Single().Name);
                Assert.Single(server.Requests); Assert.Contains("POST /proxy/api/v2/query?orgID=org-id", server.Request());
                Assert.Contains("Authorization: Token test-token", server.Request()); Assert.DoesNotContain("test-token", server.Request().Split('\n')[0]);
                Assert.False(session is IV1Administration); Assert.False(session.Capabilities.Supports(InfluxCapability.ManageDatabases));
                await Assert.ThrowsAsync<CapabilityNotSupportedException>(() => session.Queries.ExecuteAsync(new QueryRequest("bucket", "q", QueryLanguage.Sql)));
                Assert.Single(server.Requests);
            }
        }
        [Theory]
        [InlineData(401)] [InlineData(403)]
        public async Task List_denial_differs_from_missing_DBRP_and_does_not_disable_Flux(int status)
        {
            using (var server = new FixtureServer(null, status: status))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port)))
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Queries.ExecuteAsync(new QueryRequest("bucket", "SELECT * FROM m")));
                Assert.Contains("not permitted", error.Message); Assert.IsType<InfluxApiException>(error.InnerException);
                Assert.True(session.Capabilities.Supports(InfluxCapability.QueryFlux));
                var auth = await Assert.ThrowsAsync<InfluxApiException>(() => session.Queries.ExecuteAsync(new QueryRequest("bucket", "q", QueryLanguage.Flux)));
                Assert.Equal((HttpStatusCode)status, auth.StatusCode);
            }
        }
        [Theory]
        [InlineData("{\"content\":[]}", "No visible DBRP")]
        [InlineData("{\"content\":[{\"bucketID\":\"bucket-id\"},{\"bucketID\":\"bucket-id\"}]}", "Multiple DBRP")]
        public async Task Dbrp_missing_and_ambiguity_are_explicit(string body, string expected)
        {
            using (var server = new FixtureServer(null, bodyOverride: body))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port)))
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Queries.ExecuteAsync(new QueryRequest("bucket", "SELECT * FROM m")));
                Assert.Contains(expected, error.Message); Assert.Single(server.Requests); Assert.Contains("GET /api/v2/dbrps", server.Request());
            }
        }
        [Fact]
        public async Task Manual_DBRP_validates_read_query_and_never_lists_resources()
        {
            using (var server = new FixtureServer(null, bodyOverride: "{\"results\":[{\"statement_id\":0}]}"))
            {
                var connection = Connection("http://127.0.0.1:" + server.Port); connection.Database = "database"; connection.RetentionPolicy = "rp";
                using (var session = InfluxDbClientFactory.CreateSession(connection))
                using (var result = await session.Queries.ExecuteAsync(new QueryRequest("bucket", "SELECT * FROM m")))
                {
                    Assert.Equal(2, server.Requests.Count); Assert.All(server.Requests, r => Assert.StartsWith("POST /query", r));
                    Assert.Contains("rp=rp", server.Request()); Assert.Contains("SHOW+MEASUREMENTS+LIMIT+1", server.Request());
                }
            }
        }
        [Fact]
        public async Task Manual_DBRP_cannot_be_applied_to_another_bucket()
        {
            using (var server = new FixtureServer(null))
            {
                var c = Connection("http://127.0.0.1:" + server.Port); c.Database = "db"; c.RetentionPolicy = "rp";
                using (var session = InfluxDbClientFactory.CreateSession(c))
                    await Assert.ThrowsAsync<InvalidOperationException>(() => session.Queries.ExecuteAsync(new QueryRequest("another-bucket", "SELECT * FROM m")));
                Assert.Empty(server.Requests);
            }
        }
        [Fact]
        public async Task Flux_cancel_and_timeout_interrupt_actual_response_body()
        {
            using (var server = new FixtureServer(null, bodyOverride: Csv, bodyDelay: 5000))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port)))
            using (var cancel = new CancellationTokenSource(150))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.Queries.ExecuteAsync(new QueryRequest("bucket", "q", QueryLanguage.Flux), cancel.Token));
            using (var server = new FixtureServer(null, bodyOverride: Csv, bodyDelay: 5000))
            using (var session = InfluxDbClientFactory.CreateSession(Connection("http://127.0.0.1:" + server.Port)))
                await Assert.ThrowsAsync<TimeoutException>(() => session.Queries.ExecuteAsync(new QueryRequest("bucket", "q", QueryLanguage.Flux, timeout: TimeSpan.FromMilliseconds(150))));
        }
        [Fact]
        public void Flux_schema_literals_escape_interpolation_and_identifiers()
        {
            Assert.Contains("\\${", V2Session.FluxString("${secret}"));
            Assert.Contains("measurementFieldKeys", V2Session.SchemaQuery("bucket", "a\"b", SchemaKind.FieldKeys));
            Assert.Contains("start: -30d", V2Session.SchemaQuery("bucket", "a", SchemaKind.TagValues, "room"));
        }
        [Fact]
        public void Malformed_token_is_rejected_without_echoing_its_value()
        {
            var c = Connection("http://127.0.0.1:1"); c.Token = "private-secret\r\nInjected: value";
            var error = Assert.Throws<ArgumentException>(() => InfluxDbClientFactory.CreateSession(c));
            Assert.DoesNotContain("private-secret", error.ToString());
        }
        [Fact]
        public async Task Empty_Flux_table_keeps_declared_schema_and_default_group_metadata()
        {
            var csv = "#datatype,string,long,unsignedLong,string\n#group,false,false,false,true\n#default,result,,,west\n,result,table,_value,room\n";
            using (var result = await FluxCsvReader.ReadAsync(new StringReader(csv), new QueryRequest("bucket", "q", QueryLanguage.Flux), CancellationToken.None))
            {
                Assert.Single(result.Tables); Assert.Equal(0, result.RowCount);
                Assert.Equal(QueryValueKind.UInt64, result.Tables[0].Columns[2].Kind);
                Assert.Equal("unsignedLong", result.Tables[0].Columns[2].SourceType);
                Assert.Equal("west", result.Tables[0].Tags["room"]);
            }
        }
        [Fact]
        public async Task Late_Flux_error_rejects_all_preceding_data_and_cleans_cache()
        {
            var root = Path.Combine(Path.GetTempPath(), "studio-v2-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                var request = new QueryRequest("bucket", "q", QueryLanguage.Flux) { CacheRootDirectory = root };
                await Assert.ThrowsAsync<InvalidDataException>(() => FluxCsvReader.ReadAsync(new StringReader(Csv + "\n#datatype,string,long\n,error,reference\n,bad,1\n"), request, CancellationToken.None));
                Assert.Empty(Directory.GetFileSystemEntries(root));
            }
            finally { Directory.Delete(root); }
        }
        [Fact]
        public void V2_connection_tree_editor_capabilities_and_disconnect_use_common_session()
        {
            ExportTests.OnStaAsync(async () =>
            {
                using (var server = new FixtureServer(null, bodyOverride: Csv))
                using (var form = new AppForm(false))
                {
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var connection = Connection("http://127.0.0.1:" + server.Port);
                    var tree = (System.Windows.Forms.TreeView)typeof(AppForm).GetField("connectionsTreeView", flags).GetValue(form);
                    tree.Nodes.Clear(); // Remove designer sample nodes, as normal startup does.
                    await (Task)typeof(AppForm).GetMethod("RenderConnection", flags).Invoke(form, new object[] { connection });
                    var root = tree.Nodes[0]; var bucket = root.Nodes[0];
                    Assert.Equal("bucket", bucket.Text); Assert.Single(AppForm.ActiveSessions); Assert.Empty(AppForm.ActiveClients);
                    tree.SelectedNode = bucket; form.UpdateUIState();
                    Assert.True(((System.Windows.Forms.ToolStripButton)typeof(AppForm).GetField("newQueryButton", flags).GetValue(form)).Enabled);
                    Assert.False(((System.Windows.Forms.ToolStripButton)typeof(AppForm).GetField("dropDatabaseButton", flags).GetValue(form)).Enabled);
                    typeof(AppForm).GetMethod("NewQuery", flags).Invoke(form, new object[] { bucket });
                    var tabs = (System.Windows.Forms.TabControl)typeof(AppForm).GetField("tabControl", flags).GetValue(form);
                    var query = (Controls.QueryControl)tabs.SelectedTab.Controls[0];
                    Assert.Equal(QueryLanguage.Flux, query.SelectedLanguage); Assert.Contains("from(bucket:", query.EditorText);
                    await query.ExecuteRequestAsync(); Assert.Equal(1, query.LastResult.RowCount);
                    var cache = query.LastResult.CacheDirectory;
                    typeof(AppForm).GetMethod("Disconnect", flags).Invoke(form, new object[] { root });
                    Assert.Empty(AppForm.ActiveSessions); Assert.Empty(tree.Nodes.Cast<System.Windows.Forms.TreeNode>());
                    Assert.True(query.IsDisposed); Assert.False(Directory.Exists(cache));
                }
            });
        }
    }
}
