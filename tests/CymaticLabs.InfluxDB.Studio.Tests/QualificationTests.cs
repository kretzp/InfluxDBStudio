using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;
using CymaticLabs.InfluxDB.Studio.Controls;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    internal static class QualificationEnvironment
    {
        internal static T Field<T>(object instance, string name) { return (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(instance); }
        internal static object Call(object instance, string name, params object[] args) { return instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(instance, args); }
        internal static string Env(string name)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(value)) throw new InvalidOperationException("Use tools/test.ps1 with -Profile All.");
            return value;
        }
        internal static string Url(string name)
        {
            string value = Env(name); var uri = new Uri(value);
            if (uri.Host != "127.0.0.1" || uri.Scheme != "http") throw new InvalidOperationException("Isolated loopback servers required.");
            return value;
        }
        internal static async Task<InfluxDbConnection[]> PrepareAsync()
        {
            Env("INFLUXSTUDIO_TEST_RUN");
            var suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            var v1 = new InfluxDbConnection("qa-v1", "QA 1.x", "127.0.0.1", (ushort)new Uri(Url("INFLUXSTUDIO_TEST_AUTH_URL")).Port,
                Env("INFLUXSTUDIO_TEST_ADMIN"), Env("INFLUXSTUDIO_TEST_PASSWORD"), false, "qa-v1-" + suffix);
            var v2 = V2Tests.Connection(Url("INFLUXSTUDIO_TEST_V2_URL")); v2.Id = "qa-v2"; v2.Name = "QA OSS 2.x";
            v2.Organization = Env("INFLUXSTUDIO_TEST_V2_ORG"); v2.OrganizationId = Env("INFLUXSTUDIO_TEST_V2_ORGID"); v2.Bucket = Env("INFLUXSTUDIO_TEST_V2_BUCKET"); v2.BucketId = null;
            v2.Token = Env("INFLUXSTUDIO_TEST_V2_TOKEN");
            var core = V3Tests.Connection(Url("INFLUXSTUDIO_TEST_V3_URL")); core.Id = "qa-core"; core.Name = "QA Core 3"; core.Database = "qa-core-" + suffix; core.Token = Env("INFLUXSTUDIO_TEST_V3_TOKEN");
            using (var client = InfluxDbClientFactory.Create(v1) as IDisposable)
                await ((InfluxDbClient)client).CreateDatabaseAsync(v1.Database);
            long ns = (DateTime.UtcNow.AddSeconds(-5).Ticks - new DateTime(1970, 1, 1).Ticks) * 100 + 123;
            string point = "temperature,room=qa value=42.5,count=7i " + ns;
            using (var http = new HttpClient())
            {
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(v1.Username + ":" + v1.Password)));
                using (var response = await http.PostAsync(v1.HttpConnectionString + "/write?db=" + v1.Database + "&precision=ns", new StringContent(point))) Assert.True(response.IsSuccessStatusCode);
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Token", v2.Token);
                using (var response = await http.PostAsync(v2.HttpConnectionString + "/api/v2/write?orgID=" + v2.OrganizationId + "&bucket=" + Uri.EscapeDataString(v2.Bucket) + "&precision=ns", new StringContent(point))) Assert.True(response.IsSuccessStatusCode);
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", core.Token);
                using (var response = await http.PostAsync(core.HttpConnectionString + "/api/v3/configure/database", new StringContent(JsonConvert.SerializeObject(new { db = core.Database }), Encoding.UTF8, "application/json"))) Assert.True(response.IsSuccessStatusCode);
                using (var response = await http.PostAsync(core.HttpConnectionString + "/api/v3/write_lp?db=" + core.Database + "&precision=nanosecond", new StringContent(point))) Assert.True(response.IsSuccessStatusCode);
            }
            return new[] { v1, v2, core };
        }
        internal static QueryRequest Query(InfluxDbConnection c)
        {
            return c.Generation == InfluxGeneration.V2 ? new QueryRequest(c.Bucket, "from(bucket: " + V2Session.FluxString(c.Bucket) + ") |> range(start: -1h)", QueryLanguage.Flux)
                : new QueryRequest(c.Database, "SELECT * FROM temperature", c.Generation == InfluxGeneration.V3 ? QueryLanguage.Sql : QueryLanguage.InfluxQL);
        }
        internal sealed class IsolatedLegacy : ILegacySettings
        {
            private readonly InfluxDbConnection connection;
            internal bool Retired;
            internal IsolatedLegacy(InfluxDbConnection connection) { this.connection = connection; }
            public string Read() { return new JObject { ["Connections"] = new JArray(new JObject { ["Id"] = connection.Id, ["Name"] = connection.Name, ["Host"] = connection.Host, ["Port"] = connection.Port, ["Username"] = connection.Username, ["Password"] = connection.Password, ["UseSsl"] = false, ["Database"] = connection.Database }), ["TimeFormat"] = AppSettings.TimeFormat24Hour }.ToString(); }
            public void Retire() { Retired = true; }
        }
    }
    [Trait("Suite", "Mixed")]
    public sealed class QualificationTests
    {
        [Fact]
        public async Task Simultaneous_real_sessions_keep_queries_exports_and_invalid_secrets_isolated()
        {
            var profiles = await QualificationEnvironment.PrepareAsync();
            var sessions = profiles.Select(InfluxDbClientFactory.CreateSession).ToArray();
            try
            {
                var results = await Task.WhenAll(sessions.Select(s => s.Queries.ExecuteAsync(QualificationEnvironment.Query(s.Connection))));
                try
                {
                    Assert.All(results, r => Assert.True(r.RowCount > 0));
                    foreach (var result in results) using (var writer = new StringWriter())
                    {
                        QueryExporter.WriteJsonBundle(writer, result);
                        foreach (var p in profiles) { if (p.Token != null) Assert.DoesNotContain(p.Token, writer.ToString()); if (p.Password != null) Assert.DoesNotContain(p.Password, writer.ToString()); }
                    }
                }
                finally { foreach (var result in results) result.Dispose(); }
                var invalid = profiles[2].Copy(); invalid.Token = "invalid-mixed-token";
                using (var bad = InfluxDbClientFactory.CreateSession(invalid)) await Assert.ThrowsAsync<InfluxApiException>(() => bad.Queries.ExecuteAsync(QualificationEnvironment.Query(invalid)));
                using (var stillGood = await sessions[1].Queries.ExecuteAsync(QualificationEnvironment.Query(profiles[1]))) Assert.True(stillGood.RowCount > 0);
            }
            finally { foreach (var session in sessions) session.Dispose(); }
        }
        [Fact]
        public async Task Three_live_UI_connections_route_by_tab_and_disconnect_only_the_selected_session()
        {
            var profiles = await QualificationEnvironment.PrepareAsync();
            ExportTests.OnStaAsync(async () =>
            {
                using (var form = new AppForm(false))
                {
                    var tree = QualificationEnvironment.Field<TreeView>(form, "connectionsTreeView"); tree.Nodes.Clear();
                    foreach (var profile in profiles) await (Task)QualificationEnvironment.Call(form, "RenderConnection", profile);
                    Assert.Equal(3, AppForm.ActiveSessions.Count());
                    var tabs = QualificationEnvironment.Field<TabControl>(form, "tabControl");
                    foreach (TreeNode root in tree.Nodes)
                    {
                        QualificationEnvironment.Call(form, "NewQuery", root.Nodes[0]);
                        var query = (QueryControl)tabs.SelectedTab.Controls[0]; query.EditorText = QualificationEnvironment.Query(query.Session.Connection).Text;
                        await query.ExecuteRequestAsync(); Assert.True(query.LastResult.RowCount > 0);
                    }
                    tree.SelectedNode = tree.Nodes[0];
                    var coreTab = tabs.SelectedTab; var activeCore = (QueryControl)coreTab.Controls[0];
                    Assert.Equal(InfluxGeneration.V3, activeCore.Session.Profile.Generation);
                    await (Task)QualificationEnvironment.Call(form, "ExecuteCurrentRequest"); Assert.True(activeCore.LastResult.RowCount > 0);
                    QualificationEnvironment.Call(form, "Disconnect", tree.Nodes[1]);
                    Assert.Equal(2, AppForm.ActiveSessions.Count()); Assert.False(activeCore.IsDisposed);
                    await activeCore.ExecuteRequestAsync();
                    foreach (TreeNode root in tree.Nodes.Cast<TreeNode>().ToArray()) QualificationEnvironment.Call(form, "Disconnect", root);
                    Assert.Empty(AppForm.ActiveSessions);
                }
            });
        }
    }
    [Trait("Suite", "Acceptance")]
    public sealed class AcceptanceTests
    {
        [Fact]
        public async Task Open_isolated_desktop_for_manual_qualification()
        {
            var profiles = await QualificationEnvironment.PrepareAsync();
            var root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "TestResults", "acceptance-" + Guid.NewGuid().ToString("N"));
            root = Path.GetFullPath(root); Directory.CreateDirectory(root);
            var legacy = new QualificationEnvironment.IsolatedLegacy(profiles[0]);
            var settings = new AppSettings(new SettingsRepository(new SettingsFiles(Path.Combine(root, "profiles")), legacy));
            settings.LoadAll(); Assert.True(legacy.Retired);
            settings.ReplaceConnections(settings.Connections.Concat(profiles.Skip(1)));
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using (var form = new AppForm(settings))
                    using (var deadline = new System.Windows.Forms.Timer { Interval = 600000 })
                    {
                        form.Text = "InfluxDB Studio — ISOLATED ACCEPTANCE";
                        deadline.Tick += (sender, args) => { failure = new TimeoutException("Manual acceptance deadline exceeded."); form.Close(); };
                        deadline.Start(); Application.Run(form);
                    }
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
            if (!thread.Join(TimeSpan.FromMinutes(11))) throw new TimeoutException("Acceptance desktop did not close.");
            if (failure != null) throw failure;
            Assert.Empty(AppForm.ActiveSessions);
            string metadata = File.ReadAllText(Path.Combine(root, "profiles", SettingsRepository.SettingsName));
            foreach (var profile in profiles) { if (profile.Password != null) Assert.DoesNotContain(profile.Password, metadata); if (profile.Token != null) Assert.DoesNotContain(profile.Token, metadata); }
            File.WriteAllText(Path.Combine(root, "host-result.json"), JsonConvert.SerializeObject(new { legacyMigrated = legacy.Retired, closedCleanly = true, manualReview = "Record observed cases separately; a closed window alone is not release acceptance." }, Formatting.Indented));
        }
    }
}
