using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;
using CymaticLabs.InfluxDB.Studio.Dialogs;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class SettingsTests
    {
        private static string LegacyJson { get { return File.ReadAllText(Path.Combine(Path.GetDirectoryName(typeof(FixtureServer).Assembly.Location), "Fixtures", "legacy-settings.json")); } }
        private static InfluxDbConnection Basic()
        { return new InfluxDbConnection("test-id", "Küche", "localhost", 8086, "reader", "fixture-only", false, "studio_fixture"); }

        private sealed class MemoryFiles : ISettingsFiles
        {
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
            public Func<string, bool> Fail = name => false;
            public bool Exists(string name) { return Files.ContainsKey(name); }
            public byte[] Read(string name) { return (byte[])Files[name].Clone(); }
            public void WriteAtomic(string name, byte[] bytes)
            {
                if (Fail(name)) throw new IOException("Simulated write failure.");
                Files[name] = (byte[])bytes.Clone();
            }
            public string Metadata { get { return Encoding.UTF8.GetString(Files[SettingsRepository.SettingsName]); } }
        }

        private sealed class FakeLegacy : ILegacySettings
        {
            public bool Retired;
            public bool FailRetire;
            public int Reads;
            public string Read() { Reads++; return LegacyJson; }
            public void Retire() { if (FailRetire) throw new IOException("Simulated retirement failure."); Retired = true; }
        }

        [Fact]
        public void Legacy_migration_keeps_preferences_ids_and_secrets_but_never_writes_plaintext()
        {
            var files = new MemoryFiles(); var legacy = new FakeLegacy();
            var settings = new AppSettings(new SettingsRepository(files, legacy));
            settings.LoadAll();
            var c = Assert.Single(settings.Connections);
            Assert.Equal("old-id", c.Id); Assert.Equal("Küche", c.Name); Assert.Equal("fixture-only", c.Password);
            Assert.Equal(AppSettings.TimeFormat24Hour, settings.TimeFormat);
            Assert.Equal(AppSettings.DateFormatDay, settings.DateFormat);
            Assert.Equal(InfluxGeneration.V1, c.Generation); Assert.Equal(ConnectionAuthMode.Basic, c.AuthMode);
            Assert.True(legacy.Retired);
            Assert.DoesNotContain("fixture-only", files.Metadata);
            Assert.DoesNotContain("\"Password\"", files.Metadata);
            Assert.False(string.IsNullOrEmpty(c.SecretReference));
            foreach (var bytes in files.Files.Values) Assert.DoesNotContain("fixture-only", Encoding.UTF8.GetString(bytes));
            var backup = (string)JObject.Parse(files.Metadata)["MigrationBackup"];
            Assert.Equal(LegacyJson, new ProtectedSettingsStore(files).ReadProtected(backup));
            var reload = new AppSettings(new SettingsRepository(files, legacy)); reload.LoadAll();
            Assert.Equal("fixture-only", Assert.Single(reload.Connections).Password);
            Assert.Equal(1, legacy.Reads);
        }

        [Theory]
        [InlineData(".backup")]
        [InlineData(".secret")]
        [InlineData("settings.json")]
        public void Migration_failure_never_retires_legacy_or_commits_partial_profiles(string failingSuffix)
        {
            var files = new MemoryFiles { Fail = name => name.EndsWith(failingSuffix, StringComparison.Ordinal) };
            var legacy = new FakeLegacy(); var settings = new AppSettings(new SettingsRepository(files, legacy));
            Assert.Throws<IOException>(() => settings.LoadAll());
            Assert.False(legacy.Retired); Assert.Empty(settings.Connections);
            Assert.False(files.Exists(SettingsRepository.SettingsName));
            files.Fail = name => false;
            settings.LoadAll();
            Assert.Equal("fixture-only", Assert.Single(settings.Connections).Password);
        }

        [Fact]
        public void Legacy_retirement_failure_is_retried_from_committed_encrypted_profiles()
        {
            var files = new MemoryFiles(); var legacy = new FakeLegacy { FailRetire = true };
            var settings = new AppSettings(new SettingsRepository(files, legacy));
            Assert.Throws<IOException>(() => settings.LoadAll());
            Assert.True(files.Exists(SettingsRepository.SettingsName)); Assert.False(legacy.Retired);
            Assert.True((bool)JObject.Parse(files.Metadata)["LegacyMigrationPending"]);
            Assert.Throws<IOException>(() => settings.ReplaceConnections(new[] { Basic() }));
            legacy.FailRetire = false;
            settings.LoadAll();
            Assert.True(legacy.Retired); Assert.False((bool)JObject.Parse(files.Metadata)["LegacyMigrationPending"]);
            Assert.Equal("fixture-only", Assert.Single(settings.Connections).Password);
        }

        [Fact]
        public void Failure_after_legacy_cleanup_can_recover_from_the_pending_commit()
        {
            int writes = 0;
            var files = new MemoryFiles { Fail = name => name == SettingsRepository.SettingsName && ++writes == 2 };
            var legacy = new FakeLegacy();
            var settings = new AppSettings(new SettingsRepository(files, legacy));
            Assert.Throws<IOException>(() => settings.LoadAll());
            Assert.True(legacy.Retired);
            Assert.True((bool)JObject.Parse(files.Metadata)["LegacyMigrationPending"]);
            files.Fail = name => false;
            settings.LoadAll();
            Assert.Equal("fixture-only", Assert.Single(settings.Connections).Password);
        }

        [Fact]
        public void Failed_edit_preserves_committed_metadata_runtime_profile_and_original_secret()
        {
            var files = new MemoryFiles(); var settings = new AppSettings(new SettingsRepository(files));
            settings.ReplaceConnections(new[] { Basic() });
            var before = files.Metadata; var c = settings.Connections[0]; var originalSecret = files.Read(c.SecretReference + ".secret");
            var edited = c.Copy(); edited.Name = "changed"; edited.Password = "new-fixture-secret";
            files.Fail = name => name == SettingsRepository.SettingsName;
            Assert.Throws<IOException>(() => settings.ReplaceConnections(new[] { edited }));
            Assert.Equal(before, files.Metadata); Assert.Equal("Küche", settings.Connections[0].Name);
            Assert.Equal("fixture-only", settings.Connections[0].Password);
            Assert.Equal(originalSecret, files.Read(c.SecretReference + ".secret"));
        }

        [Fact]
        public void Export_omits_password_token_and_local_reference_and_import_cannot_retrieve_local_secrets()
        {
            var files = new MemoryFiles(); var settings = new AppSettings(new SettingsRepository(files));
            var token = new InfluxDbConnection { Id = "token", Name = "2.x", Generation = InfluxGeneration.V2,
                Edition = InfluxEdition.OssV2, AuthMode = ConnectionAuthMode.Token, Endpoint = "https://example.test/proxy", Organization = "org", Bucket = "bucket" };
            token.Token = "test-token-sensitive";
            settings.ReplaceConnections(new[] { Basic(), token });
            var reference = settings.Connections[0].SecretReference;
            var exported = settings.ExportJson();
            Assert.DoesNotContain("fixture-only", exported); Assert.DoesNotContain("test-token-sensitive", exported); Assert.DoesNotContain(reference, exported);
            Assert.DoesNotContain("\"Password\"", exported); Assert.DoesNotContain("\"Token\"", exported);
            var root = JObject.Parse(exported); root["Connections"][0]["SecretReference"] = reference;
            settings.ImportJson(root.ToString());
            Assert.All(settings.Connections, c => { Assert.True(c.NeedsSecret); Assert.Null(c.Password); Assert.Null(c.Token); Assert.Null(c.SecretReference); });
            Assert.Throws<InvalidOperationException>(() => InfluxDbClientFactory.CreateSession(settings.Connections[0]));
            settings.Connections[0].Password = "entered-again";
            settings.SaveAll();
            var reload = new AppSettings(new SettingsRepository(files)); reload.LoadAll();
            Assert.Equal("entered-again", reload.Connections[0].Password);
            Assert.True(reload.Connections[1].NeedsSecret);
        }

        [Fact]
        public void Endpoint_and_profile_changes_cannot_reuse_runtime_or_stored_credentials()
        {
            var files = new MemoryFiles(); var settings = new AppSettings(new SettingsRepository(files));
            settings.ReplaceConnections(new[] { Basic() });
            var c = settings.Connections[0];
            c.Endpoint = "https://other.example.test/";
            Assert.Null(c.Password); Assert.True(c.NeedsSecret); Assert.Null(new ProtectedSettingsStore(files).Get(c));
            c.Generation = InfluxGeneration.V2; c.Edition = InfluxEdition.OssV2; c.AuthMode = ConnectionAuthMode.Token;
            Assert.Null(c.Token); Assert.Null(c.Password);
            c.Token = "new-token"; c.Organization = "another-org";
            Assert.Null(c.Token);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Missing_or_corrupt_vault_keeps_authenticated_profile_and_requires_reentry(bool corrupt)
        {
            var files = new MemoryFiles(); var settings = new AppSettings(new SettingsRepository(files));
            settings.ReplaceConnections(new[] { Basic() });
            var name = settings.Connections[0].SecretReference + ".secret";
            if (corrupt) files.Files[name] = new byte[] { 1, 2, 3 }; else files.Files.Remove(name);
            var reload = new AppSettings(new SettingsRepository(files)); reload.LoadAll();
            var c = Assert.Single(reload.Connections);
            Assert.Equal(ConnectionAuthMode.Basic, c.AuthMode); Assert.True(c.NeedsSecret);
            Assert.Throws<InvalidOperationException>(() => InfluxDbClientFactory.CreateSession(c));
        }

        [Theory]
        [InlineData("{broken-secret-value")]
        [InlineData("{\"SchemaVersion\":999,\"Connections\":[],\"Password\":\"secret-value\"}")]
        [InlineData("{\"Connections\":[{\"Host\":\"localhost\",\"Generation\":999,\"Password\":\"secret-value\"}]}")]
        [InlineData("{\"Connections\":[],\"Connections\":[],\"Password\":\"secret-value\"}")]
        public void Invalid_unknown_or_duplicate_input_does_not_replace_settings_or_expose_values(string input)
        {
            var files = new MemoryFiles(); var settings = new AppSettings(new SettingsRepository(files));
            settings.ReplaceConnections(new[] { Basic() }); var before = files.Metadata;
            var error = Assert.Throws<InvalidDataException>(() => settings.ImportJson(input));
            Assert.DoesNotContain("secret-value", error.ToString()); Assert.Equal(before, files.Metadata);
            Assert.Equal("fixture-only", settings.Connections[0].Password);
        }

        [Fact]
        public void Unknown_local_schema_is_neither_loaded_nor_overwritten_by_save()
        {
            var files = new MemoryFiles(); files.Files[SettingsRepository.SettingsName] = Encoding.UTF8.GetBytes("{\"SchemaVersion\":999,\"Connections\":[]}");
            var settings = new AppSettings(new SettingsRepository(files)); var before = files.Metadata;
            Assert.Throws<InvalidDataException>(() => settings.LoadAll());
            Assert.Throws<InvalidDataException>(() => settings.SaveAll());
            Assert.Equal(before, files.Metadata);
        }

        [Fact]
        public void Protected_previous_backup_restores_profiles_and_credentials()
        {
            var files = new MemoryFiles(); var settings = new AppSettings(new SettingsRepository(files));
            settings.ReplaceConnections(new[] { Basic() });
            var revised = Basic(); revised.Name = "revised"; revised.Password = "revised-secret";
            settings.ReplaceConnections(new[] { revised });
            Assert.Equal("revised-secret", settings.Connections[0].Password);
            settings.RestorePrevious();
            Assert.Equal("Küche", settings.Connections[0].Name);
            Assert.Equal("fixture-only", settings.Connections[0].Password);
            var reload = new AppSettings(new SettingsRepository(files)); reload.LoadAll();
            Assert.Equal("fixture-only", reload.Connections[0].Password);
        }

        [Fact]
        public void Recovery_cannot_bypass_pending_legacy_cleanup()
        {
            var files = new MemoryFiles(); var legacy = new FakeLegacy { FailRetire = true };
            var settings = new AppSettings(new SettingsRepository(files, legacy));
            Assert.Throws<IOException>(() => settings.LoadAll());
            Assert.Throws<IOException>(() => settings.RestorePrevious());
            Assert.True((bool)JObject.Parse(files.Metadata)["LegacyMigrationPending"]);
            legacy.FailRetire = false;
            settings.LoadAll();
            Assert.True(legacy.Retired);
            Assert.Equal("fixture-only", Assert.Single(settings.Connections).Password);
        }

        [Fact]
        public void File_store_replaces_metadata_atomically_in_an_isolated_directory()
        {
            var temporaryRoot = Path.GetFullPath(Path.GetTempPath());
            var directory = Path.GetFullPath(Path.Combine(temporaryRoot, "influxstudio-settings-test-" + Guid.NewGuid().ToString("N")));
            Assert.StartsWith(temporaryRoot, directory);
            try
            {
                var files = new SettingsFiles(directory);
                files.WriteAtomic("settings.json", Encoding.UTF8.GetBytes("first"));
                files.WriteAtomic("settings.json", Encoding.UTF8.GetBytes("second"));
                Assert.Equal("second", Encoding.UTF8.GetString(files.Read("settings.json")));
                Assert.Single(Directory.GetFiles(directory));
                Assert.Throws<ArgumentException>(() => files.WriteAtomic("../outside", new byte[0]));
            }
            finally
            {
                if (directory.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(directory).StartsWith("influxstudio-settings-test-", StringComparison.Ordinal)
                    && Directory.Exists(directory)) Directory.Delete(directory, true);
            }
        }

        [Fact]
        public void Profile_editor_switches_clear_credentials_and_keep_identity_when_editing()
        {
            ExportTests.OnSta(() =>
            {
                using (var dialog = new ConnectionDialog())
                {
                    dialog.BindToConnection(Basic());
                    Assert.Equal("test-id", dialog.CreateConnection().Id);
                    Assert.Equal("fixture-only", dialog.CreateConnection().Password);
                    var generation = (ComboBox)typeof(ConnectionDialog).GetField("generation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(dialog);
                    generation.SelectedIndex = 1;
                    var c = dialog.CreateConnection();
                    Assert.Equal(InfluxGeneration.V2, c.Generation); Assert.Equal(InfluxEdition.OssV2, c.Edition);
                    Assert.True(c.NeedsSecret); Assert.Null(c.Token); Assert.Null(c.Password); Assert.Null(c.SecretReference);
                    var secret = (TextBox)typeof(ConnectionDialog).GetField("password", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(dialog);
                    Assert.True(secret.UseSystemPasswordChar);
                    secret.Text = "token-fixture";
                    var endpoint = (TextBox)typeof(ConnectionDialog).GetField("endpoint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(dialog);
                    endpoint.Text = "https://other.example.test/proxy";
                    Assert.Null(dialog.CreateConnection().Token);
                }
            });
        }

        [Fact]
        public async Task Reverse_proxy_base_path_is_preserved_by_v1_adapter()
        {
            using (var server = new FixtureServer("empty.json"))
            {
                var c = new InfluxDbConnection("proxy", "Proxy", "127.0.0.1", server.Port, "reader", null, false) { Endpoint = "http://127.0.0.1:" + server.Port + "/influx" };
                c.Password = "fixture-only";
                using (var session = InfluxDbClientFactory.CreateSession(c))
                    Assert.Empty(await session.Queries.QueryAsync("studio_fixture", "SELECT * FROM absent"));
                Assert.Contains(" /influx/query", server.Request());
                Assert.DoesNotContain("/influx/influx/", server.Request());
                var requestLine = server.Request().Split('\n')[0];
                Assert.DoesNotContain("fixture-only", requestLine); Assert.DoesNotContain("p=", requestLine); Assert.DoesNotContain("u=", requestLine);
                Assert.Contains("Authorization: Basic ", server.Request());
            }
        }

        [Fact]
        public async Task Explicit_anonymous_profile_never_sends_a_leftover_username_or_password()
        {
            using (var server = new FixtureServer("empty.json"))
            {
                var c = new InfluxDbConnection("anon", "Anonymous", "127.0.0.1", server.Port, "stale-user", "stale-password", false);
                c.AuthMode = ConnectionAuthMode.Anonymous;
                using (var session = InfluxDbClientFactory.CreateSession(c))
                    await session.Queries.QueryAsync("studio_fixture", "SELECT * FROM absent");
                Assert.DoesNotContain("stale-user", server.Request()); Assert.DoesNotContain("stale-password", server.Request());
                Assert.DoesNotContain("Authorization:", server.Request());
            }
        }

        [Theory]
        [InlineData(204, "2.7.12")]
        [InlineData(401, "3.0.0")]
        [InlineData(403, "3.0.0")]
        public async Task Detection_is_read_only_sends_no_credentials_and_never_switches_profile(int status, string version)
        {
            using (var server = new FixtureServer(null, status, version))
            {
                var c = new InfluxDbConnection("probe", "Probe", "127.0.0.1", server.Port, "secret-user", "secret-password", false);
                var hint = await ProfileProbe.ProbeAsync(c);
                Assert.Equal(InfluxGeneration.V1, c.Generation);
                Assert.DoesNotContain("secret-user", server.Request()); Assert.DoesNotContain("secret-password", server.Request());
                Assert.DoesNotContain("Authorization:", server.Request()); Assert.Contains("GET /ping", server.Request());
                Assert.Contains(status == 204 ? "2.7.12" : "requires permission", hint);
            }
        }
    }
}
