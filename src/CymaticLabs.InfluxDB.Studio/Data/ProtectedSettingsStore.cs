using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    internal interface ISettingsFiles
    {
        bool Exists(string name);
        byte[] Read(string name);
        void WriteAtomic(string name, byte[] bytes);
    }

    internal sealed class SettingsFiles : ISettingsFiles
    {
        private readonly string directory;
        public SettingsFiles(string directory) { this.directory = directory; }
        private string PathFor(string name)
        {
            if (name == null || !System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9][A-Za-z0-9._-]*$") || Path.GetFileName(name) != name)
                throw new ArgumentException("Invalid settings filename.");
            return Path.Combine(directory, name);
        }
        public bool Exists(string name) { return File.Exists(PathFor(name)); }
        public byte[] Read(string name) { return File.ReadAllBytes(PathFor(name)); }
        public void WriteAtomic(string name, byte[] bytes)
        {
            Directory.CreateDirectory(directory);
            var destination = PathFor(name);
            var temporary = PathFor(Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { file.Write(bytes, 0, bytes.Length); file.Flush(true); }
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    internal sealed class ProtectedSettingsStore
    {
        private readonly ISettingsFiles files;
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("InfluxDBStudio.Settings.v2");
        public ProtectedSettingsStore(ISettingsFiles files) { this.files = files; }

        public string Put(InfluxDbConnection connection, string secret)
        {
            var reference = Guid.NewGuid().ToString("N");
            var record = new JObject { ["Binding"] = connection.CredentialBinding(), ["Value"] = secret };
            WriteProtected(reference + ".secret", record.ToString());
            return reference;
        }

        public string Get(InfluxDbConnection connection)
        {
            Guid reference;
            if (!Guid.TryParseExact(connection.SecretReference, "N", out reference)) return null;
            var name = reference.ToString("N") + ".secret";
            if (!files.Exists(name)) return null;
            try
            {
                var record = JObject.Parse(ReadProtected(name));
                return (string)record["Binding"] == connection.CredentialBinding() ? (string)record["Value"] : null;
            }
            catch (CryptographicException) { return null; }
            catch (Newtonsoft.Json.JsonException) { return null; }
        }

        public void WriteProtected(string name, string text)
        {
            var plain = Encoding.UTF8.GetBytes(text);
            try { files.WriteAtomic(name, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser)); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        public string ReadProtected(string name)
        {
            var plain = ProtectedData.Unprotect(files.Read(name), Entropy, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(plain); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
    }
}
