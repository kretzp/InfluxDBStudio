using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using CymaticLabs.InfluxDB.Data;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    public sealed partial class V2IntegrationTests
    {
        [Fact]
        public async Task Native_bucket_retention_and_DBRP_lifecycle_preserves_other_resources_and_denies_read_only_writes()
        {
            using (var session = Session(token: adminToken))
            {
                var service = (IBucketAdministration)session;
                var created = await service.CreateBucketAsync("managed-" + Guid.NewGuid().ToString("N"), 86400);
                try
                {
                    Assert.Equal(orgId, created.OrganizationId); Assert.Equal(86400, created.RetentionSeconds);
                    Assert.Contains(await service.ReadBucketsAsync(), r => r.Id == created.Id);
                    var changed = await service.UpdateBucketAsync(created, created.Name + "-renamed", 172800);
                    Assert.Equal(created.Id, changed.Id); Assert.Equal(172800, changed.RetentionSeconds);
                    await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteBucketAsync(created)); // stale name/retention
                    var mapping = await service.CreateDbrpAsync(changed, "managed-db", "original-rp", false);
                    Assert.Equal(changed.Id, mapping.BucketId);
                    mapping = await service.UpdateDbrpAsync(mapping, "changed-rp", true);
                    Assert.Equal("changed-rp", mapping.RetentionPolicy); Assert.True(mapping.IsDefault);
                    Assert.Contains(await service.ReadDbrpAsync(changed), r => r.Id == mapping.Id && r.RetentionPolicy == "changed-rp");
                    await service.DeleteDbrpAsync(mapping);
                    Assert.DoesNotContain(await service.ReadDbrpAsync(changed), r => r.Id == mapping.Id);
                    using (var limited = Session(readOnly: true))
                    {
                        var readonlyService = (IBucketAdministration)limited;
                        var denied = await Assert.ThrowsAsync<InfluxApiException>(() => readonlyService.CreateBucketAsync("forbidden-" + Guid.NewGuid().ToString("N"), 0));
                        Assert.True(denied.StatusCode == HttpStatusCode.Unauthorized || denied.StatusCode == HttpStatusCode.Forbidden);
                        var ownBucket = (await readonlyService.ReadBucketsAsync()).Single(r => r.Id == bucketId);
                        var editDenied = await Assert.ThrowsAsync<InfluxApiException>(() => readonlyService.UpdateBucketAsync(ownBucket, ownBucket.Name, 86400));
                        Assert.True(editDenied.StatusCode == HttpStatusCode.Unauthorized || editDenied.StatusCode == HttpStatusCode.Forbidden);
                        var deleteDenied = await Assert.ThrowsAsync<InfluxApiException>(() => readonlyService.DeleteBucketAsync(ownBucket));
                        Assert.True(deleteDenied.StatusCode == HttpStatusCode.Unauthorized || deleteDenied.StatusCode == HttpStatusCode.Forbidden);
                        var mappingDenied = await Assert.ThrowsAsync<InfluxApiException>(() => readonlyService.CreateDbrpAsync(ownBucket, "forbidden-db", "rp", false));
                        Assert.True(mappingDenied.StatusCode == HttpStatusCode.Unauthorized || mappingDenied.StatusCode == HttpStatusCode.Forbidden);
                    }
                    Assert.Contains(await service.ReadBucketsAsync(), r => r.Id == bucketId && r.Name == bucket);
                    created = changed;
                }
                finally
                {
                    var current = (await service.ReadBucketsAsync()).SingleOrDefault(r => r.Id == created.Id);
                    if (current != null) await service.DeleteBucketAsync(current);
                }
                Assert.DoesNotContain(await service.ReadBucketsAsync(), r => r.Id == created.Id);
            }
        }
    }
    public sealed partial class V3IntegrationTests
    {
        [Fact]
        public async Task Native_Core_database_table_lifecycle_and_additive_columns_use_scoped_resources()
        {
            using (var session = Session())
            {
                var service = (ICoreAdministration)session;
                var db = await service.CreateDatabaseAsync("managed-" + Guid.NewGuid().ToString("N"), "7d");
                try
                {
                    Assert.Contains(await service.ReadDatabasesAsync(), r => r.Name == db.Name);
                    long oldPoint = (DateTime.UtcNow.AddHours(-2).Ticks - new DateTime(1970, 1, 1).Ticks) * 100;
                    using (var response = await admin.PostAsync("api/v3/write_lp?db=" + db.Name + "&precision=nanosecond", new System.Net.Http.StringContent("retention_check value=1 " + oldPoint)))
                        Assert.True(response.IsSuccessStatusCode);
                    using (var before = await session.Queries.ExecuteAsync(new QueryRequest(db.Name, "SELECT * FROM retention_check", QueryLanguage.Sql))) Assert.Equal(1, before.RowCount);
                    db = await service.UpdateRetentionAsync(db, "1h");
                    using (var after = await session.Queries.ExecuteAsync(new QueryRequest(db.Name, "SELECT * FROM retention_check", QueryLanguage.Sql))) Assert.Equal(0, after.RowCount);
                    db = await service.UpdateRetentionAsync(db, "none");
                    var table = await service.CreateTableAsync(db, "managed_table", new[] { "room" }, new Dictionary<string, string> { { "value", "float64" } });
                    Assert.Equal(db.Name, table.Parent);
                    Assert.Contains(await service.ReadTablesAsync(db), r => r.Name == table.Name && r.Parent == db.Name);
                    await service.AddColumnsAsync(table, new string[0], new Dictionary<string, string> { { "count", "int64" } });
                    using (var schema = await session.Queries.ExecuteAsync(new QueryRequest(db.Name, V3CoreSession.SchemaQuery(table.Name, SchemaKind.FieldKeys), QueryLanguage.Sql)))
                        Assert.Contains(schema.Tables.SelectMany(t => t.ReadRows()).SelectMany(r => r), cell => cell.Format() == "count");
                    await service.DeleteTableAsync(table);
                    Assert.DoesNotContain(await service.ReadTablesAsync(db), r => r.Name == table.Name);
                    // The unrelated seeded database/table must remain intact.
                    using (var original = await session.Queries.ExecuteAsync(new QueryRequest(database, "SELECT * FROM temperature", QueryLanguage.Sql))) Assert.Equal(2, original.RowCount);
                }
                finally { await service.DeleteDatabaseAsync(db); }
                Assert.DoesNotContain(await service.ReadDatabasesAsync(), r => r.Name == db.Name);
            }
            using (var invalid = Session(secret: "invalid-core-token"))
            {
                var error = await Assert.ThrowsAsync<InfluxApiException>(() => ((ICoreAdministration)invalid).CreateDatabaseAsync("forbidden-" + Guid.NewGuid().ToString("N"), "none"));
                Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
            }
        }
    }
}
