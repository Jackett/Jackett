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
        public string Url { get; set; }

        // Encrypted, never store or return it in clear text
        public string ApiKey { get; set; }

        // Jackett address as seen from the app. Null to use the Base URL Override of the server configuration
        public string JackettUrl { get; set; }

        public string NameSuffix { get; set; }
        public bool Enabled { get; set; } = true;
        public List<string> ExcludedIndexers { get; set; } = new List<string>();

        // Null to use the default ones
        public List<int> SyncCategories { get; set; }
        public List<int> SyncAnimeCategories { get; set; }
        public AppSyncIndexerSettings IndexerSettings { get; set; } = new AppSyncIndexerSettings();
        public List<AppSyncOwnedIndexer> OwnedIndexers { get; set; } = new List<AppSyncOwnedIndexer>();

        // Sent to the app without knowing yet if it created them, so they do not have a remote ID
        public List<AppSyncOwnedIndexer> PendingIndexers { get; set; } = new List<AppSyncOwnedIndexer>();

        public AppSyncRunResult LastResult { get; set; }
    }

    // Null to not manage them, so the user can set them per indexer in the app
    public class AppSyncIndexerSettings
    {
        public int? MinimumSeeders { get; set; }
        public double? SeedRatio { get; set; }
    }

    public class AppSyncOwnedIndexer
    {
        public string IndexerId { get; set; }
        public string RemoteId { get; set; }
        public string Name { get; set; }
        public string BaseUrl { get; set; }

        // Hash of the last Jackett API key sent. Stored per indexer so a failed update is retried in the next sync
        public string ApiKeyHash { get; set; }

        // Set when the URL of the app changes. It could be a different instance, where the same remote ID may belong
        // to an indexer of the user or of another Jackett, so the name and the address have to be checked too
        public bool NeedsConfirmation { get; set; }
    }
}
