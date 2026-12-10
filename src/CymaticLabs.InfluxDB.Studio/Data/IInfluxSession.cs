using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CymaticLabs.InfluxDB.Data
{
    public interface IInfluxSession : IDisposable
    {
        InfluxDbConnection Connection { get; }
        ServerProfile Profile { get; }
        ServerCapabilities Capabilities { get; }
        IQueryService Queries { get; }
        ICatalogService Catalog { get; }
        Task<InfluxDbPingResponse> PingAsync();
    }

    public interface IQueryService
    {
        IReadOnlyCollection<QueryLanguage> SupportedLanguages { get; }
        Task<QueryResult> ExecuteAsync(QueryRequest request, System.Threading.CancellationToken cancellation = default(System.Threading.CancellationToken));
    }

    public enum CatalogResourceKind { Database, Bucket, Measurement, Table }

    public sealed class CatalogResource
    {
        public string Name { get; private set; }
        public CatalogResourceKind Kind { get; private set; }
        public CatalogResource(string name, CatalogResourceKind kind)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentNullException("name");
            Name = name;
            Kind = kind;
        }
    }

    public interface ICatalogService
    {
        Task<IEnumerable<CatalogResource>> ListResourcesAsync();
        Task<IEnumerable<CatalogResource>> ListChildrenAsync(CatalogResource resource);
    }

    // Optional legacy administration service. Future adapters need not implement it.
    public interface IV1Administration
    {
        InfluxDbClient LegacyClient { get; }
    }
}
