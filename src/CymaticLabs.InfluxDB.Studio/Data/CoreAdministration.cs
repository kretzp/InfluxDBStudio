using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    public sealed partial class V3CoreSession : ICoreAdministration
    {
        private readonly object adminOwner = new object();
        private void AdminGuard(InfluxCapability capability)
        { EnsureAlive(); if (!Capabilities.Supports(capability)) throw new CapabilityNotSupportedException(capability); }
        private void Target(NativeResource resource, NativeResourceKind kind, bool write = true)
        {
            if (resource == null || resource.Owner != adminOwner || resource.Kind != kind) throw new ArgumentException("The resource does not belong to this session or has the wrong kind.");
            if (write && resource.IsProtected) throw new InvalidOperationException("Core system resources cannot be modified.");
        }
        private NativeResource CoreResource(NativeResourceKind kind, string name, string parent = null, string retention = null)
        { return new NativeResource(adminOwner, kind, new JObject { ["name"] = name, ["parent"] = parent, ["retention_period"] = retention }); }
        public async Task<IReadOnlyList<NativeResource>> ReadDatabasesAsync()
        {
            AdminGuard(InfluxCapability.ManageCoreDatabases);
            var data = await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Get, "api/v3/configure/database?format=json&show_deleted=false").ConfigureAwait(false);
            return ((JArray)data).Select(row => CoreResource(NativeResourceKind.Database, (string)row["iox::database"], retention: (string)row["retention_period"])).ToArray();
        }
        public async Task<NativeResource> CreateDatabaseAsync(string name, string retention)
        {
            AdminGuard(InfluxCapability.ManageCoreDatabases); NativeAdminRequest.Name(name);
            if (retention == null) retention = "none";
            ValidateRetention(retention);
            await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Post, "api/v3/configure/database", new { db = name, retention_period = retention }).ConfigureAwait(false);
            return CoreResource(NativeResourceKind.Database, name, retention: retention);
        }
        public async Task<NativeResource> UpdateRetentionAsync(NativeResource database, string retention)
        {
            AdminGuard(InfluxCapability.ChangeCoreRetention); Target(database, NativeResourceKind.Database); ValidateRetention(retention);
            if (retention == "none")
                await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Delete, "api/v3/configure/database/retention_period?db=" + Uri.EscapeDataString(database.Name)).ConfigureAwait(false);
            else
                await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Put, "api/v3/configure/database", new { db = database.Name, retention_period = retention }).ConfigureAwait(false);
            return CoreResource(NativeResourceKind.Database, database.Name, retention: retention);
        }
        internal static void ValidateRetention(string retention)
        {
            // Deliberately exclude zero: Core uses zero for immediate expiration, not infinite.
            if (retention != "none" && !Regex.IsMatch(retention, "^[1-9][0-9]*(m|h|d|w|mo|y)$"))
                throw new ArgumentException("Core retention is 'none' or a positive duration such as 30d; zero does not mean infinite.");
        }
        public async Task DeleteDatabaseAsync(NativeResource database)
        {
            AdminGuard(InfluxCapability.ManageCoreDatabases); Target(database, NativeResourceKind.Database);
            await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Delete, "api/v3/configure/database?db=" + Uri.EscapeDataString(database.Name)).ConfigureAwait(false);
        }
        public async Task<IReadOnlyList<NativeResource>> ReadTablesAsync(NativeResource database)
        {
            AdminGuard(InfluxCapability.ManageCoreTables); Target(database, NativeResourceKind.Database, false);
            return (await ListChildrenAsync(new CatalogResource(database.Name, CatalogResourceKind.Database)).ConfigureAwait(false))
                .Select(table => CoreResource(NativeResourceKind.Table, table.Name, database.Name)).ToArray();
        }
        private static JObject Columns(IEnumerable<string> tags, IDictionary<string, string> fields)
        {
            if (tags == null || fields == null) throw new ArgumentNullException("columns");
            var tagNames = tags.ToArray(); var fieldPairs = fields.ToArray();
            var used = new HashSet<string>(StringComparer.Ordinal) { "time" };
            foreach (var name in tagNames.Concat(fieldPairs.Select(f => f.Key)))
            { NativeAdminRequest.Name(name); if (!used.Add(name)) throw new ArgumentException("Duplicate/reserved column name."); }
            if (used.Count == 1 || used.Count > 4096) throw new ArgumentException("Specify at least one tag or field (maximum 4095).");
            var types = new[] { "utf8", "int64", "uint64", "float64", "bool" };
            if (fieldPairs.Any(f => !types.Contains(f.Value))) throw new ArgumentException("Field type must be utf8, int64, uint64, float64 or bool.");
            return new JObject { ["tags"] = new JArray(tagNames), ["fields"] = new JArray(fieldPairs.Select(f => new JObject { ["name"] = f.Key, ["type"] = f.Value })) };
        }
        internal static void ValidateColumns(IEnumerable<string> tags, IDictionary<string, string> fields) { Columns(tags, fields); }
        public async Task<NativeResource> CreateTableAsync(NativeResource database, string name, IEnumerable<string> tags, IDictionary<string, string> fields)
        {
            AdminGuard(InfluxCapability.ManageCoreTables); Target(database, NativeResourceKind.Database); NativeAdminRequest.Name(name);
            var body = Columns(tags, fields); body["db"] = database.Name; body["table"] = name;
            await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Post, "api/v3/configure/table", body).ConfigureAwait(false);
            return CoreResource(NativeResourceKind.Table, name, database.Name);
        }
        public async Task AddColumnsAsync(NativeResource table, IEnumerable<string> tags, IDictionary<string, string> fields)
        {
            AdminGuard(InfluxCapability.AddCoreColumns); Target(table, NativeResourceKind.Table);
            var body = Columns(tags, fields); body["db"] = table.Parent; body["table"] = table.Name;
            await NativeAdminRequest.SendAsync(http, endpoint, new HttpMethod("PATCH"), "api/v3/configure/table", body).ConfigureAwait(false);
        }
        public async Task DeleteTableAsync(NativeResource table)
        {
            AdminGuard(InfluxCapability.ManageCoreTables); Target(table, NativeResourceKind.Table);
            await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Delete, "api/v3/configure/table?db=" + Uri.EscapeDataString(table.Parent) + "&table=" + Uri.EscapeDataString(table.Name)).ConfigureAwait(false);
        }
    }
}
