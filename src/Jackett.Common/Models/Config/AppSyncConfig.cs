using System.Collections.Generic;
using Jackett.Common.Models.DTO;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Jackett.Common.Models.Config
{
    // Kept apart from ServerConfig because that object is returned in full by the server configuration API
    public class AppSyncConfig
    {
        public List<AppSyncApp> Apps { get; set; } = new List<AppSyncApp>();
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum AppSyncAppType
    {
        Sonarr,
        Radarr,
        Lidarr
    }

    public class AppSyncApp
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public AppSyncAppType Type { get; set; }

        // App address as seen from Jackett
        public string Url { get; set; }

        // Encrypted, never store or return it in clear text
        public string ApiKey { get; set; }

        // Jackett address as seen from the app. Null to use the Base URL Override of the server configuration
        public string JackettUrl { get; set; }

        // Added to the names of the indexers created by Jackett. Null to use the default one
        public string NameSuffix { get; set; }

        public bool Enabled { get; set; } = true;
        public List<string> ExcludedIndexers { get; set; } = new List<string>();

        // Indexers created or adopted by Jackett in this app. Anything else belongs to the user
        public List<AppSyncOwnedIndexer> OwnedIndexers { get; set; } = new List<AppSyncOwnedIndexer>();

        // Null until the first sync
        public AppSyncRunResult LastResult { get; set; }
    }

    public class AppSyncOwnedIndexer
    {
        public string IndexerId { get; set; }
        public int RemoteId { get; set; }

        // Last name set by Jackett. If the remote one is different, the user renamed it
        public string Name { get; set; }

        // Last address set by Jackett. Null in the records saved before this field existed
        public string BaseUrl { get; set; }

        // Hash of the last Jackett API key sent. Stored per indexer so a failed update is retried in the next sync
        public string ApiKeyHash { get; set; }

        // Set when the URL of the app changes. It could be a different instance, where the same remote ID may belong
        // to an indexer of the user or of another Jackett, so the name and the address have to be checked too
        public bool NeedsConfirmation { get; set; }
    }
}
