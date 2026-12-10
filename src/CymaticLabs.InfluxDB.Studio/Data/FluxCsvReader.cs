using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CymaticLabs.InfluxDB.Data
{
    // Streaming annotated CSV. All table identities include the result name and CSV table ID.
    internal static class FluxCsvReader
    {
        internal static async Task<QueryResult> ReadAsync(TextReader reader, QueryRequest request, CancellationToken token)
        {
            var result = new QueryResult(request);
            string[] types = null, groups = null, defaults = null, header = null;
            QueryTable table = null; string identity = null; int tableNumber = 0;
            var records = new Records(reader);
            try
            {
                string[] row;
                while ((row = await records.NextAsync(token).ConfigureAwait(false)) != null)
                {
                    if (row.Length == 1 && row[0] == "")
                    {
                        Finish(result, table, header, types, groups, defaults, ref tableNumber); table = null;
                        header = types = groups = defaults = null; identity = null; continue;
                    }
                    if (row[0].StartsWith("#", StringComparison.Ordinal))
                    {
                        if (header != null) { Finish(result, table, header, types, groups, defaults, ref tableNumber); table = null; header = null; identity = null; types = groups = defaults = null; }
                        switch (row[0]) { case "#datatype": types = row; break; case "#group": groups = row; break; case "#default": defaults = row; break; }
                        continue;
                    }
                    if (header == null)
                    {
                        header = row;
                        if (header.Skip(1).SequenceEqual(new[] { "error", "reference" })) throw new InvalidDataException("The server reported a Flux query error. No partial result was accepted.");
                        if (types == null || groups == null || defaults == null || types.Length != row.Length || groups.Length != row.Length || defaults.Length != row.Length
                            || row.Length > 4097 || Array.IndexOf(header, "table") < 1 || Array.IndexOf(header, "result") < 1)
                            throw new InvalidDataException("Invalid annotated CSV schema.");
                        for (int i = 1; i < header.Length; i++)
                        {
                            DeclaredKind(types[i]);
                            if (groups[i] != "true" && groups[i] != "false") throw new InvalidDataException("Invalid CSV group annotation.");
                        }
                        continue;
                    }
                    if (row.Length != header.Length || row[0] != "") throw new InvalidDataException("CSV row does not match the schema.");
                    for (int i = 1; i < row.Length; i++) if (row[i] == "") row[i] = defaults[i];
                    string key = row[Array.IndexOf(header, "result")] + "\0" + row[Array.IndexOf(header, "table")];
                    if (key != identity)
                    {
                        if (table != null) Finish(result, table, header, types, groups, defaults, ref tableNumber);
                        if (tableNumber >= request.MaxTables) throw new InvalidDataException("Too many Flux result tables. Refine the query.");
                        table = result.StartTable(); table.StatementId = tableNumber++; identity = key;
                        table.Name = row[Array.IndexOf(header, "result")];
                        var tags = new Dictionary<string, string>();
                        for (int i = 1; i < row.Length; i++)
                        {
                            if (groups[i] != "true" && groups[i] != "false") throw new InvalidDataException("Invalid CSV group annotation.");
                            if (groups[i] == "true") tags.Add(header[i], row[i]);
                        }
                        table.Tags = new ReadOnlyDictionary<string, string>(tags);
                    }
                    var values = new QueryValue[row.Length - 1];
                    for (int i = 1; i < row.Length; i++) values[i - 1] = Parse(types[i], row[i]);
                    await table.AddRowAsync(values, token).ConfigureAwait(false);
                }
                if (header == null && (types != null || groups != null || defaults != null)) throw new InvalidDataException("Incomplete annotated CSV schema.");
                Finish(result, table, header, types, groups, defaults, ref tableNumber);
                // Empty HTTP bodies are the documented representation of an empty Flux stream.
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        private static void Finish(QueryResult result, QueryTable table, string[] header, string[] types, string[] groups, string[] defaults, ref int number)
        {
            if (header == null) return;
            if (table == null)
            {
                if (number >= result.MaxTables) throw new InvalidDataException("Too many Flux result tables.");
                table = result.StartTable(); table.StatementId = number++;
                table.Name = defaults[Array.IndexOf(header, "result")];
                var tags = new Dictionary<string, string>();
                for (int i = 1; i < header.Length; i++) if (groups[i] == "true") tags.Add(header[i], defaults[i]);
                table.Tags = new ReadOnlyDictionary<string, string>(tags);
            }
            table.Complete(header.Skip(1).ToArray());
            for (int i = 1; i < header.Length; i++)
            {
                table.Columns[i - 1].SourceType = types[i];
                if (table.Columns[i - 1].Kind == QueryValueKind.Null) table.Columns[i - 1].Kind = DeclaredKind(types[i]);
            }
            result.CommitTable(table);
        }
        private static QueryValueKind DeclaredKind(string type)
        {
            switch (type)
            {
                case "string": case "base64Binary": return QueryValueKind.String;
                case "long": return QueryValueKind.Int64;
                case "unsignedLong": case "duration": return QueryValueKind.UInt64;
                case "double": return QueryValueKind.Float64;
                case "boolean": return QueryValueKind.Boolean;
                case "dateTime": case "dateTime:RFC3339": case "dateTime:RFC3339Nano": return QueryValueKind.Timestamp;
                default: throw new InvalidDataException("Unsupported Flux datatype: " + type);
            }
        }

        private static QueryValue Parse(string type, string text)
        {
            if (text == "" && type != "string") return QueryValue.From(null);
            switch (type)
            {
                case "string": return QueryValue.From(text);
                case "long": return QueryValue.From(long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
                case "unsignedLong": case "duration": return QueryValue.From(ulong.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
                case "boolean":
                    if (text != "true" && text != "false") throw new InvalidDataException("Invalid Flux boolean.");
                    return QueryValue.From(text == "true");
                case "double":
                    return QueryValue.From(text == "+Inf" ? double.PositiveInfinity : text == "-Inf" ? double.NegativeInfinity : double.Parse(text, CultureInfo.InvariantCulture));
                case "base64Binary": Convert.FromBase64String(text); return QueryValue.From(text);
                case "dateTime:RFC3339": case "dateTime:RFC3339Nano": case "dateTime":
                    QueryTimestamp timestamp;
                    if (!QueryTimestamp.TryParse(text, out timestamp)) throw new InvalidDataException("Invalid Flux timestamp.");
                    return QueryValue.From(timestamp);
                default: throw new InvalidDataException("Unsupported Flux datatype: " + type);
            }
        }

        // RFC4180 record scanner with multiline quoted fields and bounded records.
        private sealed class Records
        {
            private readonly TextReader reader;
            public Records(TextReader reader) { this.reader = reader; }
            public async Task<string[]> NextAsync(CancellationToken token)
            {
                var cells = new List<string>(); var cell = new StringBuilder();
                bool quoted = false, closed = false, started = false; int size = 0;
                string line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    token.ThrowIfCancellationRequested();
                    size += line.Length; if (size > 4 * 1024 * 1024) throw new InvalidDataException("CSV record exceeds 4 MiB.");
                    for (int i = 0; i < line.Length; i++)
                    {
                        char c = line[i];
                        if (quoted)
                        {
                            if (c == '"')
                            {
                                if (i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; }
                                else { quoted = false; closed = true; }
                            }
                            else cell.Append(c);
                        }
                        else if (c == ',') { cells.Add(cell.ToString()); cell.Clear(); closed = started = false; }
                        else if (c == '"' && !started) { quoted = true; started = true; }
                        else
                        {
                            if (closed || c == '"') throw new InvalidDataException("Invalid CSV quoting.");
                            cell.Append(c); started = true;
                        }
                        if (cells.Count > 4096) throw new InvalidDataException("Too many CSV columns.");
                    }
                    if (quoted) { cell.Append('\n'); continue; }
                    cells.Add(cell.ToString()); return cells.ToArray();
                }
                if (quoted) throw new InvalidDataException("Incomplete quoted CSV record.");
                return null;
            }
        }
    }
}
