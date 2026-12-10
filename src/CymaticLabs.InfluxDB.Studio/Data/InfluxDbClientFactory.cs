using System;

namespace CymaticLabs.InfluxDB.Data
{
    /// <summary>
    /// Factory class for creating <see cref="InfluxDbClient">InfluxDB clients</see>.
    /// </summary>
    public static class InfluxDbClientFactory
    {
        #region Fields

        #endregion Fields

        #region Properties

        #endregion Properties

        #region Constructors

        #endregion Constructors

        #region Methods

        /// <summary>
        /// Creates a new <see cref="InfluxDbClient">InfluxDB client</see> using the default client implementation.
        /// </summary>
        /// <param name="connection">The connection information to use when creating the client.</param>
        /// <returns>An InfluxDB client that can be used to communicate with the InfluxDB server API.</returns>
        public static InfluxDbClient Create(InfluxDbConnection connection)
        {
            if (connection == null) throw new ArgumentNullException("connection");

            // TODO Support config/dependency injected concrete client type
            if (connection.Generation != InfluxGeneration.V1) throw new NotSupportedException("Use CreateSession for non-v1 adapters.");
            return (InfluxDbClient)CreateSession(connection);
        }

        public static IInfluxSession CreateSession(InfluxDbConnection connection)
        {
            if (connection == null) throw new ArgumentNullException("connection");
            return CreateSession(connection, connection.Profile);
        }

        public static IInfluxSession CreateSession(InfluxDbConnection connection, ServerProfile profile)
        {
            if (connection == null) throw new ArgumentNullException("connection");
            if (profile == null) throw new ArgumentNullException("profile");
            if (!((profile.Generation == InfluxGeneration.V1 && profile.Edition == InfluxEdition.LegacyV1)
                || (profile.Generation == InfluxGeneration.V2 && profile.Edition == InfluxEdition.OssV2)
                || (profile.Generation == InfluxGeneration.V3 && profile.Edition == InfluxEdition.V3Core)))
                throw new NotSupportedException("No adapter is installed for the selected server profile.");
            connection.Validate();
            if (connection.Generation != profile.Generation || connection.Edition != profile.Edition)
                throw new ArgumentException("The selected adapter does not match the connection profile.");
            if (connection.NeedsSecret) throw new InvalidOperationException("Credentials are missing or unavailable. Edit this connection and enter them again.");
            if (profile.Generation == InfluxGeneration.V2) return new V2Session(connection);
            if (profile.Generation == InfluxGeneration.V3) return new V3CoreSession(connection);
            var tls = new ConnectionTlsPolicy { AllowUntrustedCertificates = V1TlsDefaults.AllowUntrusted };
            return new V1Session(new InfluxDataNetClient(connection, tls), tls);
        }

        #endregion Methods
    }
}
