using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using CymaticLabs.InfluxDB.Data;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class SessionTests
    {
        internal static V1Session Restricted(FixtureServer server, params InfluxCapability[] capabilities)
        {
            var connection = new InfluxDbConnection("restricted", "Restricted", "127.0.0.1", server.Port, "", "", false);
            var tls = new ConnectionTlsPolicy();
            return new V1Session(new InfluxDataNetClient(connection, tls), tls, new ServerCapabilities(capabilities));
        }

        [Fact]
        public async Task Shared_query_and_catalog_services_use_the_v1_adapter()
        {
            using (var server = new FixtureServer("databases.json"))
            using (var session = (V1Session)server.Client())
            {
                Assert.Equal(InfluxGeneration.V1, session.Profile.Generation);
                Assert.Equal(InfluxEdition.LegacyV1, session.Profile.Edition);
                Assert.Same(session, ((IV1Administration)session).LegacyClient);
                var resources = (await session.Catalog.ListResourcesAsync()).ToArray();
                Assert.Equal("studio_fixture", resources[0].Name);
                Assert.Equal(CatalogResourceKind.Database, resources[0].Kind);
            }
            using (var server = new FixtureServer("measurements.json"))
            using (var session = (V1Session)server.Client())
                Assert.Equal("temperature", (await session.Catalog.ListChildrenAsync(new CatalogResource("studio_fixture", CatalogResourceKind.Database))).Single().Name);
            using (var server = new FixtureServer("query.json"))
            using (var session = (V1Session)server.Client())
                Assert.Equal(2, (await session.Queries.QueryAsync("studio_fixture", "SELECT * FROM temperature GROUP BY room")).Count());
        }

        [Fact]
        public async Task Ping_records_reported_version_without_changing_capabilities()
        {
            using (var server = new FixtureServer(null, 204))
            using (var session = (V1Session)server.Client())
            {
                var capabilities = session.Capabilities;
                await session.PingAsync();
                Assert.Equal("1.8.10", session.Profile.Version);
                Assert.Same(capabilities, session.Capabilities);
            }
        }

        [Fact]
        public async Task Every_legacy_command_is_guarded_before_any_network_request()
        {
            using (var server = new FixtureServer("success.json"))
            using (var session = Restricted(server))
            {
                // Cover every overload, including commands added to the legacy base in the future.
                var methods = typeof(InfluxDbClient).GetMethods().Where(method => method.IsAbstract).ToArray();
                Assert.NotEmpty(methods);
                foreach (var method in methods)
                {
                    var arguments = method.GetParameters().Select(parameter => parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null).ToArray();
                    Exception error;
                    try
                    {
                        var task = (Task)method.Invoke(session, arguments);
                        error = await Record.ExceptionAsync(() => task);
                    }
                    catch (TargetInvocationException ex) { error = ex.InnerException; }
                    Assert.IsType<CapabilityNotSupportedException>(error);
                }
                Assert.Empty(server.Requests);
            }
        }

        [Fact]
        public async Task Restricted_profile_allows_queries_but_blocks_admin_and_catalog()
        {
            using (var server = new FixtureServer("query.json"))
            using (var session = Restricted(server, InfluxCapability.QueryInfluxQL))
            {
                Assert.Equal(2, (await session.Queries.QueryAsync("studio_fixture", "SELECT * FROM temperature GROUP BY room")).Count());
                await Assert.ThrowsAsync<CapabilityNotSupportedException>(() => session.CreateDatabaseAsync("forbidden"));
                await Assert.ThrowsAsync<CapabilityNotSupportedException>(() => session.Catalog.ListResourcesAsync());
                Assert.Single(server.Requests);
            }
        }

        [Fact]
        public async Task Creating_administrators_also_requires_privilege_management()
        {
            using (var server = new FixtureServer("success.json"))
            using (var session = Restricted(server, InfluxCapability.ManageUsers))
            {
                await Assert.ThrowsAsync<CapabilityNotSupportedException>(() => session.CreateUserAsync("admin", "fixture-only", true));
                Assert.Empty(server.Requests);
                Assert.True((await session.CreateUserAsync("reader", "fixture-only", false)).Success);
                Assert.Single(server.Requests);
            }
        }

        [Fact]
        public async Task Missing_legacy_credentials_are_normalized_to_anonymous_access()
        {
            using (var server = new FixtureServer("empty.json"))
            using (var session = (V1Session)server.Client(null, null))
                Assert.Empty(await session.Queries.QueryAsync("studio_fixture", "SELECT * FROM absent"));
        }

        [Theory]
        [InlineData(401)]
        [InlineData(403)]
        public async Task Authorization_errors_do_not_remove_server_capabilities(int status)
        {
            using (var server = new FixtureServer("error.json", status))
            using (var session = Restricted(server, InfluxCapability.QueryInfluxQL))
            {
                var error = await Record.ExceptionAsync(() => session.Queries.QueryAsync("studio_fixture", "SELECT * FROM temperature"));
                Assert.NotNull(error);
                Assert.IsNotType<CapabilityNotSupportedException>(error);
                Assert.True(session.Capabilities.Supports(InfluxCapability.QueryInfluxQL));
                Assert.Single(server.Requests);
            }
        }

        [Fact]
        public void Unknown_profiles_and_capabilities_never_fall_back_to_v1()
        {
            var connection = new InfluxDbConnection("unknown", "Unknown", "127.0.0.1", 1, "", "", false);
            Assert.Throws<NotSupportedException>(() => InfluxDbClientFactory.CreateSession(connection, ServerProfile.Unknown));
            Assert.Throws<ArgumentException>(() => InfluxDbClientFactory.CreateSession(connection, new ServerProfile(InfluxGeneration.V2, InfluxEdition.OssV2)));
            Assert.Throws<ArgumentException>(() => InfluxDbClientFactory.CreateSession(connection, new ServerProfile(InfluxGeneration.V3, InfluxEdition.V3Core)));
            Assert.False(ServerCapabilities.V1.Supports(InfluxCapability.Unknown));
            Assert.False(ServerCapabilities.None.Supports((InfluxCapability)int.MaxValue));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServerCapabilities((InfluxCapability)int.MaxValue));
        }

        [Fact]
        public async Task Disposed_sessions_block_further_requests()
        {
            using (var server = new FixtureServer("success.json"))
            {
                var session = (V1Session)server.Client();
                session.Dispose();
                session.Dispose();
                await Assert.ThrowsAsync<ObjectDisposedException>(() => session.GetDatabaseNamesAsync());
                Assert.Empty(server.Requests);
            }
        }
    }
}
