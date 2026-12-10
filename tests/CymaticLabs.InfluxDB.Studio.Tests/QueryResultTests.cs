using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;
using CymaticLabs.InfluxDB.Studio.Controls;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class QueryResultTests
    {
        private static string Fixture(string name) { return File.ReadAllText(Path.Combine(Path.GetDirectoryName(typeof(FixtureServer).Assembly.Location), "Fixtures", name)); }
        private static async Task<QueryResult> Read(string json, QueryRequest request = null, CancellationToken token = default(CancellationToken))
        {
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, SupportMultipleContent = true })
                return await V1QueryReader.ReadAsync(reader, request ?? new QueryRequest("test", "SELECT * FROM m"), token);
        }

        [Fact]
        public async Task Raw_response_and_cache_preserve_nanoseconds_unsigned_signed_bool_null_and_unicode()
        {
            using (var result = await Read(Fixture("query-precision.json")))
            {
                var table = Assert.Single(result.Tables); Assert.Equal(7, table.StatementId);
                Assert.Equal("Küche", table.Tags["room"]);
                var row = Assert.Single(table.ReadRows());
                Assert.Equal(QueryValueKind.Timestamp, row[0].Kind);
                Assert.Equal("2020-01-01T00:00:00.123456789Z", row[0].Format());
                Assert.Equal(long.MaxValue, row[1].Value); Assert.Equal(ulong.MaxValue, row[2].Value);
                Assert.True((bool)row[3].Value); Assert.Equal(QueryValueKind.Null, row[4].Kind);
                Assert.Equal("Küche, \"warm\"\nsecond line", row[5].Value);
                using (var writer = new StringWriter())
                {
                    QueryExporter.WriteJsonBundle(writer, result);
                    var text = writer.ToString();
                    Assert.Contains("2020-01-01T00:00:00.123456789Z", text);
                    Assert.Contains("18446744073709551615", text); Assert.Contains("9223372036854775807", text);
                    Assert.True((bool)JObject.Parse(text)["complete"]);
                }
            }
        }

        [Fact]
        public async Task Chunked_groups_merge_without_mixing_statements_or_schemas_and_preview_is_global()
        {
            using (var result = await Read(Fixture("query-chunks.json"), new QueryRequest("test", "query", previewRowLimit: 1)))
            {
                Assert.Equal(3, result.BatchCount); Assert.Equal(3, result.Tables.Count);
                Assert.Equal(4, result.RowCount); Assert.Equal(1, result.PreviewCount); Assert.True(result.PreviewTruncated);
                Assert.True(result.IsComplete);
                var a = result.Tables.Single(table => table.Tags.ContainsKey("room") && table.Tags["room"] == "a");
                Assert.Equal(2, a.RowCount); Assert.Equal(2, a.ReadRows().Count());
                Assert.Equal("2020-01-01T00:00:00.000000002Z", a.ReadRows().Last()[0].Format());
                Assert.Single(result.Tables.Single(table => table.StatementId == 1).Columns);
                using (var writer = new StringWriter())
                {
                    QueryExporter.WriteJsonBundle(writer, result);
                    Assert.Equal(4, (long)JObject.Parse(writer.ToString())["rowCount"]);
                }
            }
        }

        [Fact]
        public async Task Cache_export_is_complete_even_when_preview_is_empty()
        {
            using (var result = await Read(Fixture("query.json"), new QueryRequest("test", "query", previewRowLimit: 0)))
            {
                Assert.Equal(0, result.PreviewCount); Assert.Equal(3, result.RowCount);
                using (var writer = new StringWriter())
                {
                    QueryExporter.WriteJsonRows(writer, result.Tables[0], result.Tables[0].ReadRows());
                    Assert.Equal(2, JArray.Parse(writer.ToString()).Count);
                }
            }
        }

        [Fact]
        public async Task Csv_quotes_headers_strings_newlines_and_tags_and_uses_invariant_numbers()
        {
            var old = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                using (var result = await Read(Fixture("query-precision.json")))
                using (var writer = new StringWriter())
                {
                    await QueryExporter.WriteCsvAsync(writer, result.Tables[0], result.Tables[0].ReadRows(), true);
                    var csv = writer.ToString();
                    Assert.Contains("tag:room\r\n", csv);
                    Assert.Contains("\"Küche, \"\"warm\"\"\nsecond line\"", csv);
                    Assert.Contains(",1.5,Küche\r\n", csv);
                    Assert.Contains(".123456789Z", csv);
                }
            }
            finally { CultureInfo.CurrentCulture = old; }
        }

        [Fact]
        public void Typed_decimal_and_small_unsigned_values_survive_cache_and_export()
        {
            var precise = 0.1234567890123456789012345678m;
            var series = new InfluxDbSeries("typed", new[] { "decimal", "unsigned", "large" }, new Dictionary<string, string>(),
                new List<IList<object>> { new object[] { precise, 12UL, BigInteger.Parse("184467440737095516160") } });
            using (var result = QueryResult.FromLegacy(series))
            {
                var row = result.Tables[0].ReadRows().Single();
                Assert.Equal(precise, row[0].Value); Assert.Equal(12UL, row[1].Value);
                Assert.Equal(QueryValueKind.UInt64, row[1].Kind);
                using (var writer = new StringWriter())
                {
                    QueryExporter.WriteJsonRows(writer, result.Tables[0], result.Tables[0].ReadRows());
                    Assert.Contains("0.1234567890123456789012345678", writer.ToString());
                    Assert.Contains("184467440737095516160", writer.ToString());
                }
            }
        }

        [Fact]
        public void Duplicate_column_names_do_not_overwrite_values_in_json()
        {
            var series = new InfluxDbSeries("duplicates", new[] { "x", "x", "x [2]" }, new Dictionary<string, string>(),
                new List<IList<object>> { new object[] { 1L, 2L, 3L } });
            using (var result = QueryResult.FromLegacy(series))
            using (var writer = new StringWriter())
            {
                QueryExporter.WriteJsonRows(writer, result.Tables[0], result.Tables[0].ReadRows());
                var row = (JObject)JArray.Parse(writer.ToString())[0];
                Assert.Equal(3, row.Properties().Count());
                Assert.Equal(new long[] { 1, 2, 3 }, row.Properties().Select(property => (long)property.Value));
            }
        }

        [Fact]
        public async Task Server_partial_is_not_reported_as_a_complete_result()
        {
            var json = "{\"results\":[{\"series\":[{\"name\":\"m\",\"columns\":[\"v\"],\"values\":[[1]],\"partial\":true}]}]}";
            using (var result = await Read(json))
            {
                Assert.False(result.IsComplete); Assert.True(result.ServerPartial);
                using (var writer = new StringWriter())
                { QueryExporter.WriteJsonBundle(writer, result); Assert.False((bool)JObject.Parse(writer.ToString())["complete"]); }
            }
        }

        [Theory]
        [InlineData("{\"results\":[{\"series\":[{\"columns\":[\"v\"],\"values\":[[1,2]]}]}]}")]
        [InlineData("{\"results\":[{\"series\":[{\"columns\":[\"v\"],\"values\":[[1]]}],\"error\":\"late failure\"}]}")]
        [InlineData("{\"results\":[{\"series\":[{\"columns\":[\"v\"],\"values\":[[1]]}]")]
        public async Task Invalid_late_error_and_truncated_responses_release_their_cache(string json)
        {
            using (var directory = new OwnedDirectory())
            {
                var request = new QueryRequest("test", "query") { CacheRootDirectory = directory.Path };
                await Assert.ThrowsAnyAsync<Exception>(() => Read(json, request));
                Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
            }
        }

        [Fact]
        public async Task Cache_and_table_limits_fail_explicitly_instead_of_silently_truncating()
        {
            using (var directory = new OwnedDirectory())
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => Read(Fixture("query.json"), new QueryRequest("test", "q", maxCacheBytes: 1) { CacheRootDirectory = directory.Path }));
                Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
                await Assert.ThrowsAsync<InvalidDataException>(() => Read(Fixture("query.json"), new QueryRequest("test", "q", maxTables: 1) { CacheRootDirectory = directory.Path }));
                Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
            }
        }

        [Fact]
        public async Task Atomic_export_keeps_existing_destination_on_cancel_or_failure()
        {
            using (var directory = new OwnedDirectory())
            {
                var destination = System.IO.Path.Combine(directory.Path, "result.json"); File.WriteAllText(destination, "original");
                using (var cancellation = new CancellationTokenSource())
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => QueryExporter.WriteFileAsync(destination, async (writer, token) =>
                    { await writer.WriteAsync("partial"); cancellation.Cancel(); }, cancellation.Token));
                    Assert.Equal("original", File.ReadAllText(destination));
                }
                await Assert.ThrowsAsync<IOException>(() => QueryExporter.WriteFileAsync(destination, (writer, token) => { throw new IOException("Simulated output error."); }));
                Assert.Equal("original", File.ReadAllText(destination)); Assert.Single(Directory.GetFiles(directory.Path));
                await QueryExporter.WriteFileAsync(destination, (writer, token) => writer.WriteAsync("complete"));
                Assert.Equal("complete", File.ReadAllText(destination)); Assert.Single(Directory.GetFiles(directory.Path));
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Cancellation_and_timeout_abort_the_actual_http_operation_and_clean_cache(bool timeout)
        {
            using (var directory = new OwnedDirectory())
            using (var server = new FixtureServer("query.json", bodyDelay: 2000))
            using (var session = (V1Session)server.Client())
            using (var cancellation = new CancellationTokenSource())
            {
                var request = new QueryRequest("test", "SELECT * FROM m", timeout: timeout ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(10)) { CacheRootDirectory = directory.Path };
                if (!timeout) cancellation.CancelAfter(100);
                if (timeout) await Assert.ThrowsAsync<TimeoutException>(() => session.ExecuteAsync(request, cancellation.Token));
                else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.ExecuteAsync(request, cancellation.Token));
                Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
            }
        }

        [Fact]
        public async Task Unsupported_language_and_pre_cancellation_do_not_send_requests()
        {
            using (var server = new FixtureServer("query.json"))
            using (var session = (V1Session)server.Client())
            using (var canceled = new CancellationTokenSource())
            {
                await Assert.ThrowsAsync<CapabilityNotSupportedException>(() => session.ExecuteAsync(new QueryRequest("test", "query", QueryLanguage.Sql)));
                canceled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.ExecuteAsync(new QueryRequest("test", "query"), canceled.Token));
                Assert.Empty(server.Requests);
            }
        }

        [Fact]
        public async Task Result_view_marks_preview_and_exports_cached_rows_without_more_http_requests()
        {
            using (var server = new FixtureServer("query.json"))
            using (var session = (V1Session)server.Client())
            using (var result = await session.ExecuteAsync(new QueryRequest("test", "SELECT 'group by' FROM m", previewRowLimit: 1)))
            {
                ExportTests.OnSta(() =>
                {
                    using (var view = new QueryResultsControl())
                    {
                        view.UpdateResults(result.Tables[0]); Assert.Contains("truncated", view.PreviewText);
                        Assert.Equal(2, JArray.Parse(view.CreateJsonExport()).Count);
                        var list = (ListView)typeof(QueryResultsControl).GetField("listView", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(view);
                        Assert.True(list.VirtualMode); Assert.Equal(1, list.VirtualListSize);
                    }
                    using (var editor = new QueryControl())
                    {
                        editor.EditorText = "not an aggregate; 'group by'";
                        editor.RenderResult(result); Assert.Contains("2 tables", editor.ResultsText);
                    }
                });
                Assert.Single(server.Requests);
            }
        }

        [Fact]
        public void Timestamp_display_honors_date_time_preferences_without_losing_fraction()
        {
            QueryTimestamp timestamp;
            Assert.True(QueryTimestamp.TryParse("2020-12-31T23:59:59.123456789Z", out timestamp));
            var display = timestamp.FormatDisplay("d/MM/yyyy", "hh:mm:ss tt");
            Assert.Contains("31/12/2020", display); Assert.Contains("11:59:59.123456789 PM", display); Assert.EndsWith(" UTC", display);
        }

        internal sealed class OwnedDirectory : IDisposable
        {
            public string Path { get; private set; }
            private readonly string root = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath());
            public OwnedDirectory() { Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, "influx-query-test-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(Path); }
            public void Dispose()
            {
                if (!Path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !System.IO.Path.GetFileName(Path).StartsWith("influx-query-test-", StringComparison.Ordinal))
                    throw new InvalidOperationException("Unsafe test cleanup path.");
                if (Directory.Exists(Path)) Directory.Delete(Path, true);
            }
        }
    }
}
