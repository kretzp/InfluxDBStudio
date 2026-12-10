using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    internal static class V1QueryReader
    {
        internal static async Task<QueryResult> ExecuteAsync(HttpClient http, Uri endpoint, QueryRequest request, CancellationToken cancellation, string retentionPolicy = null, string organizationQuery = null)
        {
            if (string.IsNullOrWhiteSpace(request.Resource)) throw new ArgumentException("Select a database.");
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var message = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "query" + (organizationQuery == null ? "" : "?" + organizationQuery))))
            {
                timeout.CancelAfter(request.Timeout);
                var token = timeout.Token;
                message.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    { "db", request.Resource }, { "q", request.Text }, { "chunked", "true" }, { "chunk_size", "1000" }, { "rp", retentionPolicy ?? "" }
                });
                try
                {
                    using (var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                    using (token.Register(() => response.Dispose()))
                    {
                        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Query request failed (HTTP " + (int)response.StatusCode + ").");
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var limited = new LimitedReadStream(stream, request.MaxCacheBytes))
                        using (var text = new StreamReader(limited))
                        using (var json = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double,
                            SupportMultipleContent = true, MaxDepth = 64 })
                            return await ReadAsync(json, request, token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (token.IsCancellationRequested && (ex is OperationCanceledException || ex is IOException || ex is ObjectDisposedException || ex is HttpRequestException))
                {
                    cancellation.ThrowIfCancellationRequested();
                    throw new TimeoutException("The query timed out. No partial result was accepted.");
                }
            }
        }

        internal static async Task<QueryResult> ReadAsync(JsonTextReader json, QueryRequest request, CancellationToken token)
        {
            var result = new QueryResult(request);
            try
            {
                bool sawRoot = false;
                while (await json.ReadAsync(token).ConfigureAwait(false))
                {
                    if (json.TokenType != JsonToken.StartObject) throw new InvalidDataException("Invalid query response.");
                    sawRoot = true; bool sawResults = false;
                    result.BatchCount++;
                    while (await Next(json, token).ConfigureAwait(false) && json.TokenType != JsonToken.EndObject)
                    {
                        var property = Property(json);
                        await Next(json, token).ConfigureAwait(false);
                        if (property == "error") throw new InvalidDataException("The server reported a query error. No partial result was accepted.");
                        if (property == "results")
                        {
                            sawResults = true;
                            if (json.TokenType != JsonToken.StartArray) throw new InvalidDataException("Invalid query results.");
                            int index = 0;
                            while (await Next(json, token).ConfigureAwait(false) && json.TokenType != JsonToken.EndArray)
                                await ReadStatement(json, result, index++, token).ConfigureAwait(false);
                        }
                        else await json.SkipAsync(token).ConfigureAwait(false);
                    }
                    if (!sawResults) throw new InvalidDataException("Missing query results.");
                }
                if (!sawRoot) throw new InvalidDataException("Empty query response.");
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        private static async Task ReadStatement(JsonTextReader json, QueryResult result, int fallbackId, CancellationToken token)
        {
            if (json.TokenType != JsonToken.StartObject) throw new InvalidDataException("Invalid query statement.");
            int id = fallbackId;
            var chunks = new List<QueryTable>();
            while (await Next(json, token).ConfigureAwait(false) && json.TokenType != JsonToken.EndObject)
            {
                var property = Property(json); await Next(json, token).ConfigureAwait(false);
                if (property == "error") throw new InvalidDataException("The server reported a query error. No partial result was accepted.");
                if (property == "statement_id") id = Convert.ToInt32(json.Value, System.Globalization.CultureInfo.InvariantCulture);
                else if (property == "series")
                {
                    if (json.TokenType == JsonToken.Null) continue;
                    if (json.TokenType != JsonToken.StartArray) throw new InvalidDataException("Invalid series response.");
                    while (await Next(json, token).ConfigureAwait(false) && json.TokenType != JsonToken.EndArray)
                    {
                        if (chunks.Count >= result.MaxTables) throw new InvalidDataException("Too many result tables. Refine the query.");
                        chunks.Add(await ReadSeries(json, result, token).ConfigureAwait(false));
                    }
                }
                else await json.SkipAsync(token).ConfigureAwait(false);
            }
            // statement_id is valid even when it follows series in the JSON object.
            foreach (var chunk in chunks) { chunk.StatementId = id; result.CommitTable(chunk); }
        }
        private static async Task<QueryTable> ReadSeries(JsonTextReader json, QueryResult result, CancellationToken token)
        {
            if (json.TokenType != JsonToken.StartObject) throw new InvalidDataException("Invalid result table.");
            var table = result.StartTable(); IList<string> columns = null;
            while (await Next(json, token).ConfigureAwait(false) && json.TokenType != JsonToken.EndObject)
            {
                var property = Property(json); await Next(json, token).ConfigureAwait(false);
                switch (property)
                {
                    case "name": table.Name = Convert.ToString(json.Value, System.Globalization.CultureInfo.InvariantCulture); break;
                    case "partial": table.ServerPartial = Convert.ToBoolean(json.Value, System.Globalization.CultureInfo.InvariantCulture); break;
                    case "columns":
                        columns = (await JArray.LoadAsync(json, token).ConfigureAwait(false)).Select(item => (string)item).ToArray(); break;
                    case "tags":
                        if (json.TokenType != JsonToken.Null)
                        {
                            var tags = await JObject.LoadAsync(json, token).ConfigureAwait(false);
                            table.Tags = new ReadOnlyDictionary<string, string>(tags.Properties().ToDictionary(item => item.Name, item => (string)item.Value));
                        }
                        break;
                    case "values":
                        if (json.TokenType == JsonToken.Null) break;
                        if (json.TokenType != JsonToken.StartArray) throw new InvalidDataException("Invalid result rows.");
                        while (await Next(json, token).ConfigureAwait(false) && json.TokenType != JsonToken.EndArray)
                        {
                            var row = await JArray.LoadAsync(json, token).ConfigureAwait(false);
                            await table.AddRowAsync(row.Select(item => QueryValue.From(item)).ToArray(), token).ConfigureAwait(false);
                        }
                        break;
                    default: await json.SkipAsync(token).ConfigureAwait(false); break;
                }
            }
            table.Complete(columns); return table;
        }
        private static string Property(JsonTextReader json)
        {
            if (json.TokenType != JsonToken.PropertyName) throw new InvalidDataException("Invalid query object.");
            return (string)json.Value;
        }
        private static async Task<bool> Next(JsonTextReader json, CancellationToken token)
        {
            if (!await json.ReadAsync(token).ConfigureAwait(false)) throw new InvalidDataException("Incomplete query response.");
            return true;
        }

        internal sealed class LimitedReadStream : Stream
        {
            private readonly Stream inner; private readonly long maximum; private long bytes;
            public LimitedReadStream(Stream inner, long maximum) { this.inner = inner; this.maximum = maximum; }
            private int Count(int count) { bytes += count; if (bytes > maximum) throw new InvalidDataException("Query response limit exceeded. Refine the query."); return count; }
            public override int Read(byte[] buffer, int offset, int count) { return Count(inner.Read(buffer, offset, count)); }
            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) { return Count(await inner.ReadAsync(buffer, offset, count, token).ConfigureAwait(false)); }
            public override bool CanRead { get { return true; } } public override bool CanSeek { get { return false; } } public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } } public override long Position { get { return bytes; } set { throw new NotSupportedException(); } }
            public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); } public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }
}
