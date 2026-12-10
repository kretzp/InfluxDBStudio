using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    public sealed class QueryTable
    {
        private readonly QueryResult owner;
        internal readonly string CachePath;
        internal readonly List<IReadOnlyList<QueryValue>> preview = new List<IReadOnlyList<QueryValue>>();
        internal readonly List<QueryValueKind> observed = new List<QueryValueKind>();
        internal readonly List<bool> timestampStrings = new List<bool>();
        private StreamWriter cacheWriter;
        internal int minWidth = int.MaxValue, maxWidth;
        internal bool SparseRows { get; set; }
        public string Name { get; internal set; }
        public int StatementId { get; internal set; }
        public bool ServerPartial { get; internal set; }
        public long RowCount { get; internal set; }
        public IReadOnlyList<QueryColumn> Columns { get; internal set; }
        public IReadOnlyDictionary<string, string> Tags { get; internal set; }
        public IReadOnlyList<IReadOnlyList<QueryValue>> PreviewRows { get { return preview.AsReadOnly(); } }
        public bool PreviewTruncated { get { return preview.Count < RowCount; } }
        internal QueryTable(QueryResult owner, string path)
        {
            this.owner = owner; CachePath = path;
            Columns = new List<QueryColumn>().AsReadOnly();
            Tags = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());
            cacheWriter = new StreamWriter(path, false, new UTF8Encoding(false));
        }
        internal async System.Threading.Tasks.Task AddRowAsync(IReadOnlyList<QueryValue> row, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (row.Count > 4096) throw new InvalidDataException("The result has too many columns.");
            minWidth = Math.Min(minWidth, row.Count); maxWidth = Math.Max(maxWidth, row.Count);
            for (int i = 0; i < row.Count; i++)
            {
                if (observed.Count <= i) { observed.Add(QueryValueKind.Null); timestampStrings.Add(true); }
                observed[i] = MergeKind(observed[i], row[i].Kind);
                if (row[i].Kind != QueryValueKind.Null && row[i].AsTimestamp().Kind != QueryValueKind.Timestamp) timestampStrings[i] = false;
            }
            var line = new JArray(row.Select(value => value.CacheCell())).ToString(Formatting.None);
            owner.ReserveBytes(Encoding.UTF8.GetByteCount(line) + 2);
            await cacheWriter.WriteLineAsync(line).ConfigureAwait(false);
            RowCount++;
            if (owner.ReservePreview(row.Count)) preview.Add(row.ToArray());
        }
        internal void Complete(IList<string> names)
        {
            cacheWriter.Dispose(); cacheWriter = null;
            if (names == null || names.Count > 4096 || !SparseRows && RowCount > 0 && (minWidth != names.Count || maxWidth != names.Count))
                throw new InvalidDataException("Result columns do not match the row schema.");
            var used = new HashSet<string>(); var reserved = new HashSet<string>(names);
            var columns = new List<QueryColumn>();
            for (int i = 0; i < names.Count; i++)
            {
                var name = names[i] ?? ""; var export = name; int suffix = 2;
                while (used.Contains(export)) { export = name + " [" + suffix++ + "]"; if (reserved.Contains(export)) continue; }
                // Avoid taking a later original column name for a duplicate.
                if (export != name) while (reserved.Contains(export) || used.Contains(export)) export = name + " [" + suffix++ + "]";
                used.Add(export);
                var kind = i < observed.Count ? observed[i] : QueryValueKind.Null;
                if (name.Equals("time", StringComparison.OrdinalIgnoreCase) && i < timestampStrings.Count && timestampStrings[i] && kind == QueryValueKind.String) kind = QueryValueKind.Timestamp;
                columns.Add(new QueryColumn { Name = name, ExportName = export, Kind = kind });
            }
            Columns = columns.AsReadOnly();
            // Sparse native JSON may reveal more columns after the preview is full.
            // Bound the final padded preview as well as the originally received cells.
            if (SparseRows && names.Count > 0 && preview.Count > 100000 / names.Count)
                preview.RemoveRange(100000 / names.Count, preview.Count - 100000 / names.Count);
            for (int i = 0; i < preview.Count; i++) preview[i] = Coerce(preview[i]);
        }
        private IReadOnlyList<QueryValue> Coerce(IReadOnlyList<QueryValue> row)
        {
            if (SparseRows)
                return Enumerable.Range(0, Columns.Count).Select(i => i >= row.Count ? QueryValue.From(null)
                    : Columns[i].Kind == QueryValueKind.Timestamp ? row[i].AsTimestamp() : row[i]).ToArray();
            return row.Select((value, i) => Columns[i].Kind == QueryValueKind.Timestamp ? value.AsTimestamp() : value).ToArray();
        }
        internal static QueryValueKind MergeKind(QueryValueKind a, QueryValueKind b)
        { return a == QueryValueKind.Null ? b : b == QueryValueKind.Null || a == b ? a : QueryValueKind.Mixed; }
        internal void Abort() { if (cacheWriter != null) { cacheWriter.Dispose(); cacheWriter = null; } }
        internal void Merge(QueryTable chunk)
        {
            using (var input = File.OpenRead(chunk.CachePath))
            using (var output = new FileStream(CachePath, FileMode.Append, FileAccess.Write, FileShare.Read)) input.CopyTo(output);
            RowCount += chunk.RowCount; preview.AddRange(chunk.preview); ServerPartial = chunk.ServerPartial;
            for (int i = 0; i < Columns.Count; i++) Columns[i].Kind = MergeKind(Columns[i].Kind, chunk.Columns[i].Kind);
            File.Delete(chunk.CachePath);
        }
        public IEnumerable<IReadOnlyList<QueryValue>> ReadRows(CancellationToken token = default(CancellationToken))
        {
            owner.EnsureAlive();
            using (var stream = new FileStream(CachePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    token.ThrowIfCancellationRequested();
                    JArray cells;
                    using (var json = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None }) cells = JArray.Load(json);
                    yield return Coerce(cells.Select(cell => QueryValue.FromCache((JArray)cell)).ToArray());
                }
            }
        }
    }

    public sealed class QueryResult : IDisposable
    {
        private readonly List<QueryTable> tables = new List<QueryTable>();
        private readonly List<QueryTable> created = new List<QueryTable>();
        private readonly QueryRequest request;
        private long bytes;
        private int previewCount;
        private int previewCells;
        private bool disposed;
        private int nextTableId;
        internal int MaxTables { get { return request.MaxTables; } }
        internal string CacheDirectory { get; private set; }
        public IReadOnlyList<QueryTable> Tables { get { return tables.AsReadOnly(); } }
        public long RowCount { get { return tables.Sum(table => table.RowCount); } }
        public int PreviewCount { get { return tables.Sum(table => table.PreviewRows.Count); } }
        public bool PreviewTruncated { get { return PreviewCount < RowCount; } }
        public bool ServerPartial { get { return tables.Any(table => table.ServerPartial); } }
        public bool IsComplete { get { return !ServerPartial; } }
        internal int BatchCount { get; set; }
        internal QueryResult(QueryRequest request)
        {
            this.request = request;
            CacheDirectory = Path.Combine(request.CacheRootDirectory ?? Path.GetTempPath(), "InfluxDBStudio.Query." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(CacheDirectory);
        }
        internal void EnsureAlive() { if (disposed) throw new ObjectDisposedException("QueryResult"); }
        internal bool ReservePreview(int cells)
        {
            if (previewCount >= request.PreviewRowLimit || cells > 100000 - previewCells) return false;
            previewCount++; previewCells += cells; return true;
        }
        internal void ReserveBytes(long count)
        {
            bytes += count;
            if (bytes > request.MaxCacheBytes) throw new InvalidDataException("Result cache limit exceeded. Refine the query or increase the cache limit.");
        }
        internal QueryTable StartTable()
        {
            var table = new QueryTable(this, Path.Combine(CacheDirectory, nextTableId++ + ".rows"));
            created.Add(table); return table;
        }
        internal void CommitTable(QueryTable table)
        {
            var existing = tables.FirstOrDefault(candidate => candidate.StatementId == table.StatementId && candidate.Name == table.Name
                && candidate.Columns.Select(column => column.Name).SequenceEqual(table.Columns.Select(column => column.Name))
                && candidate.Tags.Count == table.Tags.Count && candidate.Tags.All(pair => table.Tags.ContainsKey(pair.Key) && table.Tags[pair.Key] == pair.Value));
            if (existing != null) { existing.Merge(table); created.Remove(table); }
            else
            {
                if (tables.Count >= request.MaxTables) throw new InvalidDataException("Too many result tables. Refine the query.");
                tables.Add(table);
            }
        }
        public static QueryResult FromLegacy(InfluxDbSeries series, int previewLimit = 1000)
        {
            if (series == null) throw new ArgumentNullException("series");
            var result = new QueryResult(new QueryRequest("legacy", "legacy result", previewRowLimit: previewLimit));
            try
            {
                var table = result.StartTable(); table.Name = series.Name;
                table.Tags = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(series.Tags));
                foreach (var row in series.Values) table.AddRowAsync(row.Select(QueryValue.From).ToArray(), CancellationToken.None).GetAwaiter().GetResult();
                table.Complete(series.Columns); result.CommitTable(table); return result;
            }
            catch { result.Dispose(); throw; }
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            foreach (var table in created)
            {
                table.Abort();
                try { File.Delete(table.CachePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            try { Directory.Delete(CacheDirectory); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
