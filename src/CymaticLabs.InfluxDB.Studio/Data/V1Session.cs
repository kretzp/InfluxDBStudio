using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace CymaticLabs.InfluxDB.Data
{
    // Transitional v1 bridge: every legacy command passes through a capability gate.
    public sealed class V1Session : InfluxDbClient, IInfluxSession, IQueryService, ICatalogService, IV1Administration
    {
        private readonly InfluxDbClient inner;
        private readonly ServerCapabilities capabilities;
        private bool disposed;
        private ServerProfile profile = ServerProfile.V1;
        public ConnectionTlsPolicy TlsPolicy { get; private set; }
        public override ServerProfile Profile { get { return profile; } }
        public override ServerCapabilities Capabilities { get { return capabilities; } }
        public IQueryService Queries { get { return this; } }
        public ICatalogService Catalog { get { return this; } }
        public InfluxDbClient LegacyClient { get { return this; } }
        public IReadOnlyCollection<QueryLanguage> SupportedLanguages { get { return Array.AsReadOnly(new[] { QueryLanguage.InfluxQL }); } }

        public Task<QueryResult> ExecuteAsync(QueryRequest request, System.Threading.CancellationToken cancellation = default(System.Threading.CancellationToken))
        {
            EnsureActive();
            if (request == null) throw new ArgumentNullException("request");
            RequireCapability(QueryRequest.Capability(request.Language));
            if (request.Language != QueryLanguage.InfluxQL) throw new CapabilityNotSupportedException(QueryRequest.Capability(request.Language));
            cancellation.ThrowIfCancellationRequested();
            var adapter = inner as InfluxDataNetClient;
            if (adapter == null) throw new NotSupportedException("This legacy client does not provide streaming query results.");
            return adapter.ExecuteQueryAsync(request, cancellation);
        }

        internal V1Session(InfluxDbClient inner, ConnectionTlsPolicy tls, ServerCapabilities capabilities = null)
            : base(inner == null ? null : inner.Connection)
        {
            this.inner = inner;
            TlsPolicy = tls ?? throw new ArgumentNullException("tls");
            this.capabilities = capabilities ?? ServerCapabilities.V1;
        }

        private void EnsureActive()
        {
            if (disposed) throw new ObjectDisposedException("V1Session");
        }

        public async Task<IEnumerable<CatalogResource>> ListResourcesAsync()
        {
            return (await GetDatabaseNamesAsync()).Select(name => new CatalogResource(name, CatalogResourceKind.Database)).ToArray();
        }

        public async Task<IEnumerable<CatalogResource>> ListChildrenAsync(CatalogResource resource)
        {
            if (resource == null) throw new ArgumentNullException("resource");
            if (resource.Kind != CatalogResourceKind.Database) throw new ArgumentException("The v1 catalog requires a database resource.", "resource");
            return (await GetMeasurementNamesAsync(resource.Name)).Select(name => new CatalogResource(name, CatalogResourceKind.Measurement)).ToArray();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            var owned = inner as IDisposable;
            if (owned != null) owned.Dispose();
        }
        public override Task<IEnumerable<string>> GetDatabaseNamesAsync()
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ListDatabases);
            return inner.GetDatabaseNamesAsync();
        }

        public override Task<InfluxDbApiResponse> CreateDatabaseAsync(string database)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageDatabases);
            return inner.CreateDatabaseAsync(database);
        }

        public override Task<InfluxDbApiResponse> DropDatabaseAsync(string database)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageDatabases);
            return inner.DropDatabaseAsync(database);
        }

        public override Task<IEnumerable<InfluxDbRetentionPolicy>> GetRetentionPoliciesAsync(string database)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ReadRetentionPolicies);
            return inner.GetRetentionPoliciesAsync(database);
        }

        public override Task<InfluxDbApiResponse> CreateRetentionPolicyAsync(string database, string policyName, string duration, int replication, bool isDefault = false)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageRetentionPolicies);
            return inner.CreateRetentionPolicyAsync(database, policyName, duration, replication, isDefault);
        }

        public override Task<InfluxDbApiResponse> AlterRetentionPolicyAsync(string database, string policyName, string duration, int replication, bool isDefault = false)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageRetentionPolicies);
            return inner.AlterRetentionPolicyAsync(database, policyName, duration, replication, isDefault);
        }

        public override Task<InfluxDbApiResponse> DropRetentionPolicyAsync(string database, string policyName)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageRetentionPolicies);
            return inner.DropRetentionPolicyAsync(database, policyName);
        }

        public override Task<IEnumerable<string>> GetMeasurementNamesAsync(string database)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ListMeasurements);
            return inner.GetMeasurementNamesAsync(database);
        }

        public override Task<InfluxDbApiResponse> DropMeasurementAsync(string database, string measurement)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageMeasurements);
            return inner.DropMeasurementAsync(database, measurement);
        }

        public override Task<IEnumerable<string>> GetTagKeysAsync(string database, string measurement)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ReadSchema);
            return inner.GetTagKeysAsync(database, measurement);
        }

        public override Task<IEnumerable<InfluxDbTagValue>> GetTagValuesAsync(string database, string measurement, string tag)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ReadSchema);
            return inner.GetTagValuesAsync(database, measurement, tag);
        }

        public override Task<IEnumerable<InfluxDbFieldKey>> GetFieldKeysAsync(string database, string measurement)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ReadSchema);
            return inner.GetFieldKeysAsync(database, measurement);
        }

        public override Task<IEnumerable<string>> GetSeriesNamesAsync(string database, string measurement = null)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ReadSeries);
            return inner.GetSeriesNamesAsync(database, measurement);
        }

        public override Task<InfluxDbApiResponse> DropSeriesAsync(string database, string measurement = null)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageSeries);
            return inner.DropSeriesAsync(database, measurement);
        }

        public override Task<IEnumerable<InfluxDbRunningQuery>> GetRunningQueriesAsync()
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ReadRunningQueries);
            return inner.GetRunningQueriesAsync();
        }

        public override Task<InfluxDbApiResponse> KillQueryAsync(int pid)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.KillQueries);
            return inner.KillQueryAsync(pid);
        }

        public override Task<IEnumerable<InfluxDbSeries>> QueryAsync(string database, string query)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.QueryInfluxQL);
            return inner.QueryAsync(database, query);
        }

        public override Task<IEnumerable<InfluxDbContinuousQuery>> GetContinousQueriesAsync(string database)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ReadContinuousQueries);
            return inner.GetContinousQueriesAsync(database);
        }

        public override Task<InfluxDbApiResponse> CreateContinuousQueryAsync(InfluxDbCqParams cqParams)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageContinuousQueries);
            return inner.CreateContinuousQueryAsync(cqParams);
        }

        public override Task<InfluxDbApiResponse> DropContinuousQueryAsync(string database, string cqName)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageContinuousQueries);
            return inner.DropContinuousQueryAsync(database, cqName);
        }

        public override Task<InfluxDbApiResponse> BackfillAsync(string database, InfluxDbBackfillParams backfillParams)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.Backfill);
            return inner.BackfillAsync(database, backfillParams);
        }

        public override Task<InfluxDbApiResponse> WriteAsync(string database, string measurement,
            IDictionary<string, object> tags, IDictionary<string, object> fields, DateTime timeStamp, string retentionPolicy = null)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.WritePoints);
            return inner.WriteAsync(database, measurement, tags, fields, timeStamp, retentionPolicy);
        }

        public override Task<InfluxDbApiResponse> WriteAsync(string database, InfluxDbPoint point, string retentionPolicy = null)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.WritePoints);
            return inner.WriteAsync(database, point, retentionPolicy);
        }

        public override Task<InfluxDbApiResponse> WriteAsync(string database, IEnumerable<InfluxDbPoint> points, string retentionPolicy = null)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.WritePoints);
            return inner.WriteAsync(database, points, retentionPolicy);
        }

        public override async Task<InfluxDbPingResponse> PingAsync()
        {
            EnsureActive();
            RequireCapability(InfluxCapability.Ping);
            var response = await inner.PingAsync().ConfigureAwait(false);
            profile = new ServerProfile(InfluxGeneration.V1, InfluxEdition.LegacyV1, response.Version);
            return response;
        }

        public override Task<InfluxDbDiagnostics> GetDiagnosticsAsync()
        {
            EnsureActive();
            RequireCapability(InfluxCapability.Diagnostics);
            return inner.GetDiagnosticsAsync();
        }

        public override Task<InfluxDbStats> GetStatsAsync()
        {
            EnsureActive();
            RequireCapability(InfluxCapability.Statistics);
            return inner.GetStatsAsync();
        }

        public override Task<IEnumerable<InfluxDbUser>> GetUsersAsync()
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ReadUsers);
            return inner.GetUsersAsync();
        }

        public override Task<InfluxDbApiResponse> CreateUserAsync(string username, string password, bool isAdmin)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageUsers);
            if (isAdmin) RequireCapability(InfluxCapability.ManagePrivileges);
            return inner.CreateUserAsync(username, password, isAdmin);
        }

        public override Task<InfluxDbApiResponse> DropUserAsync(string username)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageUsers);
            return inner.DropUserAsync(username);
        }

        public override Task<InfluxDbApiResponse> SetPasswordAsync(string username, string password)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManageUsers);
            return inner.SetPasswordAsync(username, password);
        }

        public override Task<IEnumerable<InfluxDbGrant>> GetPrivilegesAsync(string username)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ReadPrivileges);
            return inner.GetPrivilegesAsync(username);
        }

        public override Task<InfluxDbApiResponse> GrantAdministratorAsync(string username)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManagePrivileges);
            return inner.GrantAdministratorAsync(username);
        }

        public override Task<InfluxDbApiResponse> RevokeAdministratorAsync(string username)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManagePrivileges);
            return inner.RevokeAdministratorAsync(username);
        }

        public override Task<InfluxDbApiResponse> GrantPrivilegeAsync(string username, InfluxDbPrivileges privilege, string database)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManagePrivileges);
            return inner.GrantPrivilegeAsync(username, privilege, database);
        }

        public override Task<InfluxDbApiResponse> RevokePrivilegeAsync(string username, InfluxDbPrivileges privilege, string database)
        {
            EnsureActive();
            RequireCapability(InfluxCapability.ManagePrivileges);
            return inner.RevokePrivilegeAsync(username, privilege, database);
        }

    }
}
