using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    internal interface ILegacySettings
    {
        string Read();
        void Retire();
    }

    internal sealed class LegacySettings : ILegacySettings
    {
        public string Read()
        {
            // Never replace an existing current-version profile with an older version's values.
            var currentFile = System.Configuration.ConfigurationManager.OpenExeConfiguration(System.Configuration.ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
            if (!File.Exists(currentFile)) Studio.Properties.Settings.Default.Upgrade();
            var old = Studio.Properties.Settings.Default;
            return new JObject { ["Connections"] = string.IsNullOrWhiteSpace(old.ConnectionsJson) ? new JArray() : JArray.Parse(old.ConnectionsJson),
                ["TimeFormat"] = old.TimeFormat, ["DateFormat"] = old.DateFormat, ["AllowUntrustedSsl"] = old.AllowUntrustedSsl }.ToString();
        }
        public void Retire()
        {
            Studio.Properties.Settings.Default.ConnectionsJson = "[]";
            Studio.Properties.Settings.Default.Save();
        }
    }

    internal sealed class SettingsRepository
    {
        internal const int CurrentSchema = 2;
        internal const string SettingsName = "settings.json";
        private readonly ISettingsFiles files;
        private readonly ProtectedSettingsStore secrets;
        private readonly ILegacySettings legacy;
        private string migrationBackup;

        public SettingsRepository(ISettingsFiles files, ILegacySettings legacy = null)
        {
            this.files = files;
            this.legacy = legacy;
            secrets = new ProtectedSettingsStore(files);
        }

        public static SettingsRepository CreateDefault()
        {
            return new SettingsRepository(new SettingsFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfluxDBStudio", "Profiles")), new LegacySettings());
        }

        internal static Studio.AppSettings Parse(string json, bool imported)
        {
            try
            {
                if (json == null || json.Length > 5 * 1024 * 1024) throw new InvalidDataException();
                var root = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                int schema = root["SchemaVersion"] == null ? 1 : (int)root["SchemaVersion"];
                if (schema < 1 || schema > CurrentSchema) throw new InvalidDataException();
                var settings = new Studio.AppSettings(null)
                {
                    TimeFormat = (string)root["TimeFormat"] ?? Studio.AppSettings.TimeFormat12Hour,
                    DateFormat = (string)root["DateFormat"] ?? Studio.AppSettings.DateFormatMonth,
                    AllowUntrustedSsl = (bool?)root["AllowUntrustedSsl"] ?? false
                };
                var connections = root["Connections"] as JArray;
                if (connections == null) throw new InvalidDataException();
                var ids = new HashSet<string>();
                foreach (JObject item in connections)
                {
                    var c = item.ToObject<InfluxDbConnection>();
                    if (schema == 1 && item["AuthMode"] == null)
                        c.AuthMode = string.IsNullOrEmpty(c.Username) ? ConnectionAuthMode.Anonymous : ConnectionAuthMode.Basic;
                    if (schema == CurrentSchema && (item["Generation"] == null || item["Edition"] == null || item["AuthMode"] == null || item["Endpoint"] == null)) throw new InvalidDataException();
                    if (string.IsNullOrWhiteSpace(c.Id)) c.Id = Guid.NewGuid().ToString("N");
                    if (!ids.Add(c.Id)) throw new InvalidDataException();
                    if (imported || schema == 1) c.SecretReference = null;
                    c.Validate();
                    // JSON deserialization never populates secrets. Only this migration/import path reads old plaintext fields.
                    c.Password = (string)item["Password"];
                    c.Token = (string)item["Token"];
                    // Imported references cannot retrieve a local user's secret.
                    settings.Connections.Add(c);
                }
                return settings;
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException || ex is InvalidDataException || ex is InvalidCastException || ex is OverflowException)
            { throw new InvalidDataException("Invalid or unsupported settings file. The original settings were not changed."); }
        }

        public Studio.AppSettings Load()
        {
            if (!files.Exists(SettingsName))
            {
                var oldJson = legacy == null ? "{\"Connections\":[]}" : legacy.Read();
                var old = Parse(oldJson, false);
                migrationBackup = "legacy-" + Guid.NewGuid().ToString("N") + ".backup";
                secrets.WriteProtected(migrationBackup, oldJson);
                var migrated = Save(old, legacy != null);
                FinishLegacyMigration(migrated);
                return migrated;
            }
            var json = Encoding.UTF8.GetString(files.Read(SettingsName));
            var settings = Parse(json, false);
            var root = JObject.Parse(json);
            migrationBackup = (string)root["MigrationBackup"];
            if ((bool?)root["LegacyMigrationPending"] == true) FinishLegacyMigration(settings);
            foreach (var c in settings.Connections)
            {
                if (!c.NeedsSecret) continue;
                var secret = secrets.Get(c);
                if (c.AuthMode == ConnectionAuthMode.Basic) c.Password = secret;
                else if (c.AuthMode == ConnectionAuthMode.Token) c.Token = secret;
            }
            return settings;
        }

        private void FinishLegacyMigration(Studio.AppSettings settings)
        {
            if (legacy == null) return;
            legacy.Retire(); // Only after protected backup, vault writes and atomic metadata commit succeeded.
            WriteMetadata(settings, false);
        }

        public Studio.AppSettings Save(Studio.AppSettings settings, bool legacyMigrationPending = false, bool explicitRecovery = false)
        {
            if (legacy != null && !files.Exists(SettingsName) && !legacyMigrationPending && !explicitRecovery)
                throw new IOException("Load and migrate the existing settings before saving changes.");
            if (files.Exists(SettingsName) && !explicitRecovery)
            {
                var existing = Encoding.UTF8.GetString(files.Read(SettingsName));
                Parse(existing, false);
                if ((bool?)JObject.Parse(existing)["LegacyMigrationPending"] == true)
                    throw new IOException("Legacy settings cleanup is incomplete. Reload the settings before saving changes.");
            }
            var saved = new Studio.AppSettings(null) { TimeFormat = settings.TimeFormat, DateFormat = settings.DateFormat, AllowUntrustedSsl = settings.AllowUntrustedSsl };
            var ids = new HashSet<string>();
            foreach (var original in settings.Connections)
            {
                original.Validate();
                if (string.IsNullOrWhiteSpace(original.Id) || !ids.Add(original.Id)) throw new InvalidDataException("Connection IDs must be present and unique.");
                var c = original.Copy();
                if (c.AuthMode == ConnectionAuthMode.Anonymous) c.ClearCredentials();
                var value = c.AuthMode == ConnectionAuthMode.Basic ? c.Password : c.Token;
                // Immutable secret records: never overwrite a key still referenced by a committed settings file.
                if (!string.IsNullOrEmpty(value) && (string.IsNullOrEmpty(c.SecretReference) || secrets.Get(c) != value)) c.SecretReference = secrets.Put(c, value);
                saved.Connections.Add(c);
            }
            if (files.Exists(SettingsName)) secrets.WriteProtected("previous-settings.backup", Encoding.UTF8.GetString(files.Read(SettingsName)));
            WriteMetadata(saved, legacyMigrationPending);
            return saved;
        }

        public Studio.AppSettings RestorePrevious()
        {
            var backup = "previous-settings.backup";
            if (!files.Exists(backup))
            {
                try { backup = (string)JObject.Parse(Encoding.UTF8.GetString(files.Read(SettingsName)))["MigrationBackup"]; }
                catch (Exception ex) when (ex is JsonException || ex is IOException) { throw new InvalidDataException("No readable settings backup is available."); }
            }
            if (string.IsNullOrEmpty(backup) || !files.Exists(backup)) throw new InvalidDataException("No settings backup is available.");
            var restored = Parse(secrets.ReadProtected(backup), false);
            foreach (var c in restored.Connections)
            {
                if (!c.NeedsSecret) continue;
                var value = secrets.Get(c);
                if (c.AuthMode == ConnectionAuthMode.Basic) c.Password = value;
                else if (c.AuthMode == ConnectionAuthMode.Token) c.Token = value;
            }
            bool pending = false;
            if (files.Exists(SettingsName))
            {
                try { pending = (bool?)JObject.Parse(Encoding.UTF8.GetString(files.Read(SettingsName)))["LegacyMigrationPending"] == true; }
                catch (JsonException) { }
            }
            var saved = Save(restored, pending && legacy != null, true);
            if (pending && legacy != null) FinishLegacyMigration(saved);
            return saved;
        }

        private void WriteMetadata(Studio.AppSettings settings, bool pending)
        {
            var root = JObject.FromObject(settings);
            root["LegacyMigrationPending"] = pending;
            root["MigrationBackup"] = migrationBackup;
            files.WriteAtomic(SettingsName, Encoding.UTF8.GetBytes(root.ToString(Formatting.Indented)));
        }

        public static string Export(Studio.AppSettings settings)
        {
            var copy = new Studio.AppSettings(null) { TimeFormat = settings.TimeFormat, DateFormat = settings.DateFormat, AllowUntrustedSsl = settings.AllowUntrustedSsl };
            foreach (var original in settings.Connections)
            {
                var c = original.Copy(false);
                c.SecretReference = null;
                copy.Connections.Add(c);
            }
            return JsonConvert.SerializeObject(copy, Formatting.Indented);
        }
    }
}
