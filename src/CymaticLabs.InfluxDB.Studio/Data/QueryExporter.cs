using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace CymaticLabs.InfluxDB.Data
{
    public static class QueryExporter
    {
        private static string Csv(string text)
        {
            text = text ?? "";
            return text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        public static async Task WriteCsvAsync(TextWriter writer, QueryTable table, IEnumerable<IReadOnlyList<QueryValue>> rows,
            bool includeTags = false, CancellationToken token = default(CancellationToken))
        {
            var headers = table.Columns.Select(column => column.ExportName).ToList();
            var tags = includeTags ? table.Tags.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray() : new KeyValuePair<string, string>[0];
            foreach (var tag in tags)
            {
                var name = "tag:" + tag.Key; var unique = name; int suffix = 2;
                while (headers.Contains(unique)) unique = name + " [" + suffix++ + "]";
                headers.Add(unique);
            }
            token.ThrowIfCancellationRequested();
            await writer.WriteAsync(string.Join(",", headers.Select(Csv)) + "\r\n").ConfigureAwait(false);
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                await writer.WriteAsync(string.Join(",", row.Select(value => Csv(value.Format())).Concat(tags.Select(pair => Csv(pair.Value)))) + "\r\n").ConfigureAwait(false);
            }
        }
        public static void WriteJsonRows(TextWriter writer, QueryTable table, IEnumerable<IReadOnlyList<QueryValue>> rows,
            CancellationToken token = default(CancellationToken))
        {
            using (var json = new JsonTextWriter(writer) { Formatting = Formatting.Indented, CloseOutput = false, Culture = CultureInfo.InvariantCulture })
            {
                json.WriteStartArray();
                foreach (var row in rows)
                {
                    token.ThrowIfCancellationRequested(); json.WriteStartObject();
                    for (int i = 0; i < table.Columns.Count; i++) { json.WritePropertyName(table.Columns[i].ExportName); row[i].WriteJson(json); }
                    json.WriteEndObject();
                }
                json.WriteEndArray(); json.Flush();
            }
        }
        public static void WriteJsonBundle(TextWriter writer, QueryResult result, CancellationToken token = default(CancellationToken))
        {
            using (var json = new JsonTextWriter(writer) { Formatting = Formatting.Indented, CloseOutput = false, Culture = CultureInfo.InvariantCulture })
            {
                json.WriteStartObject(); json.WritePropertyName("schemaVersion"); json.WriteValue(1);
                json.WritePropertyName("complete"); json.WriteValue(result.IsComplete);
                json.WritePropertyName("rowCount"); json.WriteValue(result.RowCount);
                json.WritePropertyName("tables"); json.WriteStartArray();
                foreach (var table in result.Tables)
                {
                    token.ThrowIfCancellationRequested(); json.WriteStartObject();
                    json.WritePropertyName("name"); json.WriteValue(table.Name);
                    json.WritePropertyName("statementId"); json.WriteValue(table.StatementId);
                    json.WritePropertyName("partial"); json.WriteValue(table.ServerPartial);
                    json.WritePropertyName("tags"); json.WriteStartObject();
                    foreach (var tag in table.Tags) { json.WritePropertyName(tag.Key); json.WriteValue(tag.Value); }
                    json.WriteEndObject(); json.WritePropertyName("columns"); json.WriteStartArray();
                    foreach (var column in table.Columns)
                    {
                        json.WriteStartObject(); json.WritePropertyName("name"); json.WriteValue(column.Name);
                        json.WritePropertyName("exportName"); json.WriteValue(column.ExportName);
                        json.WritePropertyName("type"); json.WriteValue(column.Kind.ToString());
                        if (column.SourceType != null) { json.WritePropertyName("sourceType"); json.WriteValue(column.SourceType); }
                        json.WriteEndObject();
                    }
                    json.WriteEndArray(); json.WritePropertyName("rows"); json.WriteStartArray();
                    foreach (var row in table.ReadRows(token))
                    {
                        token.ThrowIfCancellationRequested(); json.WriteStartArray();
                        foreach (var value in row) value.WriteJson(json);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray(); json.WriteEndObject();
                }
                json.WriteEndArray(); json.WriteEndObject(); json.Flush();
            }
        }

        public static async Task WriteFileAsync(string destination, Func<TextWriter, CancellationToken, Task> write, CancellationToken token = default(CancellationToken))
        {
            var full = Path.GetFullPath(destination);
            var temporary = Path.Combine(Path.GetDirectoryName(full), ".InfluxDBStudio.export-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                {
                    using (var writer = new StreamWriter(file, new UTF8Encoding(false), 4096, true))
                    { await write(writer, token).ConfigureAwait(false); await writer.FlushAsync().ConfigureAwait(false); }
                    file.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                if (File.Exists(full)) File.Replace(temporary, full, null); else File.Move(temporary, full);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
