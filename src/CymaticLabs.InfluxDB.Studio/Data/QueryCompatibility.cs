using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace CymaticLabs.InfluxDB.Data
{
    // Opt-in legacy projection; future providers implement only the neutral query contract.
    public static class QueryCompatibility
    {
        public static async Task<IEnumerable<InfluxDbSeries>> QueryAsync(this IQueryService queries, string resource, string query)
        {
            using (var result = await queries.ExecuteAsync(new QueryRequest(resource, query)).ConfigureAwait(false))
                return result.Tables.Select(table => new InfluxDbSeries(table.Name, table.Columns.Select(column => column.Name).ToArray(),
                    table.Tags.ToDictionary(pair => pair.Key, pair => pair.Value), table.ReadRows().Select(row => (IList<object>)row.Select(value =>
                        value.Kind == QueryValueKind.Timestamp ? (object)value.Format() : value.Value).ToArray()).ToArray())).ToArray();
        }
    }
}
