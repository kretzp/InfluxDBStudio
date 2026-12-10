using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    // Native v3 JSON is an array of flat row objects, not a v1 series envelope.
    internal static class V3JsonReader
    {
        internal static async Task<QueryResult> ReadAsync(JsonTextReader json, QueryRequest request, CancellationToken token)
        {
            var result = new QueryResult(request);
            try
            {
                if (!await json.ReadAsync(token).ConfigureAwait(false) || json.TokenType != JsonToken.StartArray)
                    throw new InvalidDataException("Invalid Core query response; expected a JSON row array.");
                QueryTable table = null; var names = new List<string>(); var known = new HashSet<string>(StringComparer.Ordinal);
                while (await json.ReadAsync(token).ConfigureAwait(false) && json.TokenType != JsonToken.EndArray)
                {
                    if (json.TokenType != JsonToken.StartObject) throw new InvalidDataException("Invalid Core query row.");
                    // Reject duplicate object properties rather than silently overwriting cells.
                    var row = await JObject.LoadAsync(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }, token).ConfigureAwait(false);
                    if (table == null)
                    {
                        table = result.StartTable(); table.Name = "Results"; table.SparseRows = true;
                    }
                    foreach (var property in row.Properties()) if (known.Add(property.Name)) names.Add(property.Name);
                    if (names.Count > 4096) throw new InvalidDataException("Too many Core result columns.");
                    await table.AddRowAsync(names.Select(name => QueryValue.From(row[name])).ToArray(), token).ConfigureAwait(false);
                }
                if (json.TokenType != JsonToken.EndArray) throw new InvalidDataException("Incomplete Core query response.");
                if (await json.ReadAsync(token).ConfigureAwait(false)) throw new InvalidDataException("Unexpected data after Core results.");
                if (table != null) { table.Complete(names); result.CommitTable(table); }
                return result;
            }
            catch { result.Dispose(); throw; }
        }
    }
}
