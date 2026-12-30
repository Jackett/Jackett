using System.Collections.Generic;
using Jackett.Common.Models.Config;

namespace Jackett.Common.Models.DTO
{
    public class AppSyncAppRequest
    {
        public string Name { get; set; }
        public AppSyncAppType Type { get; set; }
        public string Url { get; set; }
        public string ApiKey { get; set; }
        public string JackettUrl { get; set; }
        public string NameSuffix { get; set; }

        // Ignored when the app is added, because new apps are always disabled
        public bool Enabled { get; set; }
        public List<string> ExcludedIndexers { get; set; }
        public List<int> SyncCategories { get; set; }
        public List<int> SyncAnimeCategories { get; set; }
        public AppSyncIndexerSettings IndexerSettings { get; set; }
    }

    public class AppSyncProgress
    {
        public string Name { get; set; }
        public int Current { get; set; }
        public int Total { get; set; }
    }

    // It must never include the API key
    public class AppSyncAppResponse
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public AppSyncAppType Type { get; set; }
        public string Url { get; set; }
        public bool HasApiKey { get; set; }
        public string JackettUrl { get; set; }
        public string NameSuffix { get; set; }
        public bool Enabled { get; set; }
        public List<string> ExcludedIndexers { get; set; }
        public List<int> SyncCategories { get; set; }
        public List<int> SyncAnimeCategories { get; set; }
        public AppSyncIndexerSettings IndexerSettings { get; set; }
        public bool IsSyncing { get; set; }
        public AppSyncProgress Progress { get; set; }
        public AppSyncRunResult LastResult { get; set; }
    }
}
