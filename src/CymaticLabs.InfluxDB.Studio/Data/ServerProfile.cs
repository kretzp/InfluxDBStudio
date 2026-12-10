using System;
using System.Collections.Generic;

namespace CymaticLabs.InfluxDB.Data
{
    public enum InfluxGeneration { Unknown = 0, V1 = 1, V2 = 2, V3 = 3 }
    public enum InfluxEdition { Unknown = 0, LegacyV1 = 1, OssV2 = 2, V3Core = 3 }

    // Adapter identity, not a claim that the server or the user's rights were detected.
    public sealed class ServerProfile
    {
        public InfluxGeneration Generation { get; private set; }
        public InfluxEdition Edition { get; private set; }
        public string Version { get; private set; }
        public static readonly ServerProfile Unknown = new ServerProfile(InfluxGeneration.Unknown, InfluxEdition.Unknown);
        public static readonly ServerProfile V1 = new ServerProfile(InfluxGeneration.V1, InfluxEdition.LegacyV1);

        public ServerProfile(InfluxGeneration generation, InfluxEdition edition, string version = null)
        {
            if (!Enum.IsDefined(typeof(InfluxGeneration), generation)) throw new ArgumentOutOfRangeException("generation");
            if (!Enum.IsDefined(typeof(InfluxEdition), edition)) throw new ArgumentOutOfRangeException("edition");
            Generation = generation;
            Edition = edition;
            Version = version;
        }
    }

    public enum InfluxCapability
    {
        Unknown = 0, Ping, ListDatabases, ListMeasurements, ReadSchema, ReadSeries,
        QueryInfluxQL, ManageDatabases, ReadRetentionPolicies, ManageRetentionPolicies,
        ManageMeasurements, ManageSeries, ReadRunningQueries, KillQueries,
        ReadContinuousQueries, ManageContinuousQueries, Backfill, WritePoints,
        Diagnostics, Statistics, ReadUsers, ReadPrivileges, ManageUsers, ManagePrivileges, QueryFlux, QuerySql,
        ManageBuckets, ReadDbrp, ManageDbrp, ManageCoreDatabases, ManageCoreTables, AddCoreColumns, ChangeCoreRetention
    }

    public sealed class ServerCapabilities
    {
        private readonly HashSet<InfluxCapability> supported;
        public static readonly ServerCapabilities None = new ServerCapabilities();
        public static readonly ServerCapabilities V1 = new ServerCapabilities(new[]
        {
            InfluxCapability.Ping, InfluxCapability.ListDatabases, InfluxCapability.ListMeasurements,
            InfluxCapability.ReadSchema, InfluxCapability.ReadSeries, InfluxCapability.QueryInfluxQL,
            InfluxCapability.ManageDatabases, InfluxCapability.ReadRetentionPolicies,
            InfluxCapability.ManageRetentionPolicies, InfluxCapability.ManageMeasurements,
            InfluxCapability.ManageSeries, InfluxCapability.ReadRunningQueries, InfluxCapability.KillQueries,
            InfluxCapability.ReadContinuousQueries, InfluxCapability.ManageContinuousQueries,
            InfluxCapability.Backfill, InfluxCapability.WritePoints, InfluxCapability.Diagnostics,
            InfluxCapability.Statistics, InfluxCapability.ReadUsers, InfluxCapability.ReadPrivileges,
            InfluxCapability.ManageUsers, InfluxCapability.ManagePrivileges
        });

        public ServerCapabilities(params InfluxCapability[] capabilities)
        {
            if (capabilities == null) throw new ArgumentNullException("capabilities");
            supported = new HashSet<InfluxCapability>();
            foreach (var capability in capabilities)
            {
                if (capability == InfluxCapability.Unknown || !Enum.IsDefined(typeof(InfluxCapability), capability))
                    throw new ArgumentOutOfRangeException("capabilities");
                supported.Add(capability);
            }
        }

        public bool Supports(InfluxCapability capability) { return supported.Contains(capability); }
    }

    public sealed class CapabilityNotSupportedException : NotSupportedException
    {
        public InfluxCapability Capability { get; private set; }
        public CapabilityNotSupportedException(InfluxCapability capability)
            : base("The selected connection profile does not support this operation.") { Capability = capability; }
    }
}
