using System.Collections.Generic;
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

        // Jackett address as seen from the app
        public string JackettUrl { get; set; }

        public bool Enabled { get; set; } = true;
        public List<string> ExcludedIndexers { get; set; } = new List<string>();

        // Indexers created or adopted by Jackett in this app. Anything else belongs to the user
        public List<AppSyncOwnedIndexer> OwnedIndexers { get; set; } = new List<AppSyncOwnedIndexer>();
    }

    public class AppSyncOwnedIndexer
    {
        public string IndexerId { get; set; }
        public int RemoteId { get; set; }

        // Hash of the last Jackett API key sent. Stored per indexer so a failed update is retried in the next sync
        public string ApiKeyHash { get; set; }
    }
}
