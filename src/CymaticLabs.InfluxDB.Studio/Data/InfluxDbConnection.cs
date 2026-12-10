using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace CymaticLabs.InfluxDB.Data
{
    public enum ConnectionAuthMode { Anonymous = 0, Basic = 1, Token = 2 }

    public class InfluxDbConnection
    {
        private string endpoint;
        private string passwordValue;
        private string tokenValue;
        private string passwordBinding;
        private string tokenBinding;
        public string Id { get; set; }
        public string Name { get; set; }
        public string Host { get; set; }
        public ushort Port { get; set; }
        public string Database { get; set; }
        public string Username { get; set; }
        public bool UseSsl { get; set; }
        public InfluxGeneration Generation { get; set; } = InfluxGeneration.V1;
        public InfluxEdition Edition { get; set; } = InfluxEdition.LegacyV1;
        public ConnectionAuthMode AuthMode { get; set; } = ConnectionAuthMode.Anonymous;
        public string Endpoint
        {
            get { return string.IsNullOrWhiteSpace(endpoint) ? string.Format("{0}://{1}:{2}", UseSsl ? "https" : "http", Host, Port == 0 ? 8086 : Port) : endpoint; }
            set { endpoint = value; }
        }
        public string Organization { get; set; }
        public string OrganizationId { get; set; }
        public string Bucket { get; set; }
        public string BucketId { get; set; }
        public string RetentionPolicy { get; set; }
        public string SecretReference { get; set; }
        [JsonIgnore]
        public string Password
        {
            get { return passwordBinding == CredentialBinding() && AuthMode == ConnectionAuthMode.Basic ? passwordValue : null; }
            set { passwordValue = string.IsNullOrEmpty(value) ? null : value; passwordBinding = CredentialBinding(); }
        }
        [JsonIgnore]
        public string Token
        {
            get { return tokenBinding == CredentialBinding() && AuthMode == ConnectionAuthMode.Token ? tokenValue : null; }
            set { tokenValue = string.IsNullOrEmpty(value) ? null : value; tokenBinding = CredentialBinding(); }
        }
        [JsonIgnore]
        public bool NeedsSecret { get { return AuthMode == ConnectionAuthMode.Basic ? string.IsNullOrEmpty(Password) : AuthMode == ConnectionAuthMode.Token && string.IsNullOrEmpty(Token); } }
        [JsonIgnore]
        public ServerProfile Profile { get { return new ServerProfile(Generation, Edition); } }
        [JsonIgnore]
        public string HttpConnectionString { get { return EndpointUri().AbsoluteUri.TrimEnd('/'); } }

        [JsonConstructor]
        public InfluxDbConnection() { }

        public InfluxDbConnection(string id, string name, string host, ushort port, string username, string password, bool useSsl = true, string database = null)
        {
            Id = id; Name = name; Host = host; Port = port; Username = username;
            UseSsl = useSsl; Database = database;
            AuthMode = string.IsNullOrEmpty(username) ? ConnectionAuthMode.Anonymous : ConnectionAuthMode.Basic;
            Password = password;
        }

        public Uri EndpointUri()
        {
            Uri uri;
            if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https")
                || string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException("Enter an HTTP or HTTPS server URL without credentials, query or fragment.");
            return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
        }

        internal string CredentialBinding()
        {
            var identity = JsonConvert.SerializeObject(new object[] { (int)Generation, (int)Edition, (int)AuthMode,
                Endpoint, Username ?? "", Organization ?? "", OrganizationId ?? "" });
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(identity)));
        }

        public void Validate()
        {
            EndpointUri();
            Guid reference;
            if (!string.IsNullOrEmpty(SecretReference) && !Guid.TryParseExact(SecretReference, "N", out reference))
                throw new ArgumentException("Invalid stored credential reference.");
            if (!Enum.IsDefined(typeof(InfluxGeneration), Generation) || !Enum.IsDefined(typeof(InfluxEdition), Edition)
                || !Enum.IsDefined(typeof(ConnectionAuthMode), AuthMode)) throw new ArgumentException("Unknown connection profile.");
            if (!((Generation == InfluxGeneration.V1 && Edition == InfluxEdition.LegacyV1)
                || (Generation == InfluxGeneration.V2 && Edition == InfluxEdition.OssV2)
                || (Generation == InfluxGeneration.V3 && Edition == InfluxEdition.V3Core))) throw new ArgumentException("The selected generation and edition do not match.");
            if (Generation == InfluxGeneration.V1 && AuthMode == ConnectionAuthMode.Token
                || Generation != InfluxGeneration.V1 && AuthMode == ConnectionAuthMode.Basic) throw new ArgumentException("The authentication mode does not match the profile.");
        }

        public InfluxDbConnection Copy(bool includeSecrets = true)
        {
            var copy = JsonConvert.DeserializeObject<InfluxDbConnection>(JsonConvert.SerializeObject(this));
            if (includeSecrets) { copy.Password = Password; copy.Token = Token; }
            return copy;
        }

        public void ClearCredentials()
        {
            passwordValue = tokenValue = passwordBinding = tokenBinding = null;
            SecretReference = null;
        }
    }
}
