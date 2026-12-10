using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    public sealed partial class V2Session : IBucketAdministration
    {
        private readonly object adminOwner = new object();
        private string adminOrgId;
        private void AdminGuard(InfluxCapability capability)
        { EnsureAlive(); if (!Capabilities.Supports(capability)) throw new CapabilityNotSupportedException(capability); }
        private void Target(NativeResource resource, NativeResourceKind kind, bool write = true)
        {
            if (resource == null || resource.Owner != adminOwner || resource.Kind != kind) throw new ArgumentException("The resource does not belong to this session or has the wrong kind.");
            if (write && resource.IsProtected) throw new InvalidOperationException("System buckets and virtual DBRP mappings cannot be modified.");
        }
        private async Task<string> AdminOrgAsync()
        {
            if (adminOrgId != null) return adminOrgId;
            if (!string.IsNullOrWhiteSpace(Connection.OrganizationId)) return adminOrgId = Connection.OrganizationId;
            var data = await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Get, "api/v2/orgs?org=" + Uri.EscapeDataString(Connection.Organization)).ConfigureAwait(false);
            var matches = ((JArray)data["orgs"]).Where(o => (string)o["name"] == Connection.Organization).ToArray();
            if (matches.Length != 1) throw new InvalidOperationException("Organization is missing, hidden or ambiguous. Configure its exact ID.");
            return adminOrgId = (string)matches[0]["id"];
        }
        public Task<string> GetOrganizationIdAsync()
        { AdminGuard(InfluxCapability.ManageBuckets); return AdminOrgAsync(); }
        private NativeResource Bucket(JToken value, string org)
        {
            var data = value as JObject;
            if (data == null || (string)data["orgID"] != org || string.IsNullOrEmpty((string)data["id"]) || string.IsNullOrEmpty((string)data["name"]))
                throw new InvalidOperationException("Bucket identity does not match the selected organization.");
            return new NativeResource(adminOwner, NativeResourceKind.Bucket, data);
        }
        private NativeResource Mapping(JToken value, string org)
        {
            var data = (JObject)value.DeepClone();
            if ((string)data["orgID"] != org || string.IsNullOrEmpty((string)data["id"]) || string.IsNullOrEmpty((string)data["bucketID"]))
                throw new InvalidOperationException("DBRP identity does not match the selected organization.");
            data["name"] = data["database"]; return new NativeResource(adminOwner, NativeResourceKind.Dbrp, data);
        }
        public async Task<IReadOnlyList<NativeResource>> ReadBucketsAsync()
        {
            AdminGuard(InfluxCapability.ManageBuckets); var org = await AdminOrgAsync().ConfigureAwait(false);
            var result = new List<NativeResource>();
            for (int offset = 0; ; offset += 100)
            {
                var data = await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Get, "api/v2/buckets?orgID=" + Uri.EscapeDataString(org) + "&limit=100&offset=" + offset).ConfigureAwait(false);
                var rows = (JArray)data["buckets"]; result.AddRange(rows.Select(r => Bucket(r, org)));
                if (result.Count > 10000) throw new InvalidOperationException("Bucket listing limit exceeded.");
                if (rows.Count < 100) return result.AsReadOnly();
            }
        }
        private async Task CheckBucketAsync(NativeResource target)
        {
            Target(target, NativeResourceKind.Bucket, false);
            var current = Bucket(await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Get, "api/v2/buckets/" + Uri.EscapeDataString(target.Id)).ConfigureAwait(false), await AdminOrgAsync().ConfigureAwait(false));
            if (current.Identity != target.Identity || !JToken.DeepEquals(current.Data["retentionRules"], target.Data["retentionRules"]))
                throw new InvalidOperationException("Bucket changed since selection. Refresh and review it again.");
        }
        private static object Rules(long seconds)
        {
            if (seconds < 0 || seconds > 31557600000L) throw new ArgumentOutOfRangeException("seconds", "Retention must be nonnegative seconds; 0 means infinite in OSS 2.x.");
            return seconds == 0 ? new object[0] : new object[] { new { type = "expire", everySeconds = seconds } };
        }
        public async Task<NativeResource> CreateBucketAsync(string name, long retentionSeconds)
        {
            AdminGuard(InfluxCapability.ManageBuckets); NativeAdminRequest.Name(name); var rules = Rules(retentionSeconds);
            var org = await AdminOrgAsync().ConfigureAwait(false);
            return Bucket(await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Post, "api/v2/buckets", new { name, orgID = org, retentionRules = rules }).ConfigureAwait(false), org);
        }
        public async Task<NativeResource> UpdateBucketAsync(NativeResource bucket, string name, long retentionSeconds)
        {
            AdminGuard(InfluxCapability.ManageBuckets); Target(bucket, NativeResourceKind.Bucket); NativeAdminRequest.Name(name); var rules = Rules(retentionSeconds);
            if (retentionSeconds > 0)
            {
                var existing = ((JArray)bucket.Data["retentionRules"]).OfType<JObject>().SingleOrDefault(r => (string)r["type"] == "expire");
                if (existing != null)
                {
                    var changed = (JObject)existing.DeepClone(); changed["everySeconds"] = retentionSeconds;
                    rules = new JArray(changed); // Preserve explicitly configured shard-group duration.
                }
            }
            await CheckBucketAsync(bucket).ConfigureAwait(false);
            return Bucket(await NativeAdminRequest.SendAsync(http, endpoint, new HttpMethod("PATCH"), "api/v2/buckets/" + Uri.EscapeDataString(bucket.Id), new { name, retentionRules = rules }).ConfigureAwait(false), bucket.OrganizationId);
        }
        public async Task DeleteBucketAsync(NativeResource bucket)
        {
            AdminGuard(InfluxCapability.ManageBuckets); Target(bucket, NativeResourceKind.Bucket); await CheckBucketAsync(bucket).ConfigureAwait(false);
            await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Delete, "api/v2/buckets/" + Uri.EscapeDataString(bucket.Id)).ConfigureAwait(false);
        }
        public async Task<IReadOnlyList<NativeResource>> ReadDbrpAsync(NativeResource bucket)
        {
            AdminGuard(InfluxCapability.ReadDbrp); Target(bucket, NativeResourceKind.Bucket, false);
            var org = await AdminOrgAsync().ConfigureAwait(false);
            var data = await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Get, "api/v2/dbrps?orgID=" + Uri.EscapeDataString(org) + "&bucketID=" + Uri.EscapeDataString(bucket.Id)).ConfigureAwait(false);
            return ((JArray)data["content"]).Select(row => Mapping(row, org)).Where(row => row.BucketId == bucket.Id).ToArray();
        }
        public async Task<NativeResource> CreateDbrpAsync(NativeResource bucket, string database, string policy, bool isDefault)
        {
            AdminGuard(InfluxCapability.ManageDbrp); Target(bucket, NativeResourceKind.Bucket); NativeAdminRequest.Name(database); NativeAdminRequest.Name(policy);
            await CheckBucketAsync(bucket).ConfigureAwait(false);
            var data = await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Post, "api/v2/dbrps", new { orgID = bucket.OrganizationId, bucketID = bucket.Id, database, retention_policy = policy, @default = isDefault }).ConfigureAwait(false);
            return Mapping(data["content"] ?? data, bucket.OrganizationId);
        }
        private async Task CheckMappingAsync(NativeResource mapping)
        {
            Target(mapping, NativeResourceKind.Dbrp);
            var data = await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Get, "api/v2/dbrps/" + Uri.EscapeDataString(mapping.Id) + "?orgID=" + Uri.EscapeDataString(mapping.OrganizationId)).ConfigureAwait(false);
            var current = Mapping(data["content"] ?? data, await AdminOrgAsync().ConfigureAwait(false));
            if (current.Identity != mapping.Identity) throw new InvalidOperationException("DBRP mapping changed since selection. Refresh and review it again.");
        }
        public async Task<NativeResource> UpdateDbrpAsync(NativeResource mapping, string policy, bool isDefault)
        {
            AdminGuard(InfluxCapability.ManageDbrp); Target(mapping, NativeResourceKind.Dbrp); NativeAdminRequest.Name(policy); await CheckMappingAsync(mapping).ConfigureAwait(false);
            var data = await NativeAdminRequest.SendAsync(http, endpoint, new HttpMethod("PATCH"), "api/v2/dbrps/" + Uri.EscapeDataString(mapping.Id) + "?orgID=" + Uri.EscapeDataString(mapping.OrganizationId), new { retention_policy = policy, @default = isDefault }).ConfigureAwait(false);
            return Mapping(data["content"] ?? data, mapping.OrganizationId);
        }
        public async Task DeleteDbrpAsync(NativeResource mapping)
        {
            AdminGuard(InfluxCapability.ManageDbrp); await CheckMappingAsync(mapping).ConfigureAwait(false);
            await NativeAdminRequest.SendAsync(http, endpoint, HttpMethod.Delete, "api/v2/dbrps/" + Uri.EscapeDataString(mapping.Id) + "?orgID=" + Uri.EscapeDataString(mapping.OrganizationId)).ConfigureAwait(false);
        }
    }
}
