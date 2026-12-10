using System.Collections.Generic;
using CymaticLabs.InfluxDB.Data;
using Newtonsoft.Json;

namespace CymaticLabs.InfluxDB.Studio
{
    public class AppSettings
    {
        public const string TimeFormat12Hour = "hh:mm:ss tt";
        public const string TimeFormat24Hour = "HH:mm:ss";
        public const string DateFormatDay = "d/MM/yyyy";
        public const string DateFormatMonth = "M/dd/yyyy";
        private readonly SettingsRepository repository;
        public int SchemaVersion { get { return SettingsRepository.CurrentSchema; } }
        public string Version { get { return GetType().Assembly.GetName().Version.ToString(); } }
        public string TimeFormat { get; set; } = TimeFormat12Hour;
        public string DateFormat { get; set; } = DateFormatMonth;
        public bool AllowUntrustedSsl { get; set; }
        public List<InfluxDbConnection> Connections { get; set; } = new List<InfluxDbConnection>();
        [JsonIgnore]
        public bool IsLoaded { get; private set; }

        public AppSettings() : this(SettingsRepository.CreateDefault()) { }
        internal AppSettings(SettingsRepository repository) { this.repository = repository; }
        private void Assign(AppSettings settings)
        {
            TimeFormat = settings.TimeFormat;
            DateFormat = settings.DateFormat;
            AllowUntrustedSsl = settings.AllowUntrustedSsl;
            Connections = settings.Connections;
            IsLoaded = true;
        }
        public void LoadAll() { Assign(repository.Load()); }
        public void LoadConnections() { LoadAll(); }
        public void SaveAll() { Assign(repository.Save(this)); }
        public void SaveConnections() { SaveAll(); }
        public string ExportJson()
        {
            if (!IsLoaded) throw new System.InvalidOperationException("Load the settings before exporting.");
            return SettingsRepository.Export(this);
        }
        public void RestorePrevious() { Assign(repository.RestorePrevious()); }
        public void ImportJson(string json)
        {
            var candidate = SettingsRepository.Parse(json, true);
            Assign(repository.Save(candidate));
        }
        public void ReplaceConnections(IEnumerable<InfluxDbConnection> connections)
        {
            var candidate = new AppSettings(null) { TimeFormat = TimeFormat, DateFormat = DateFormat, AllowUntrustedSsl = AllowUntrustedSsl,
                Connections = new List<InfluxDbConnection>(connections) };
            Assign(repository.Save(candidate));
        }
    }
}
