using System.Collections.Generic;
using Jackett.Common.Models.Config;

namespace Jackett.Common.Models.DTO
{
    // What the user can edit
    public class AppSyncAppRequest
    {
        public string Name { get; set; }
        public AppSyncAppType Type { get; set; }
        public string Url { get; set; }

        // Empty to keep the current one
        public string ApiKey { get; set; }

        // Empty to use the Base URL Override of the server configuration
        public string JackettUrl { get; set; }

        // Ignored when the app is added, because new apps are always disabled
        public bool Enabled { get; set; }
        public List<string> ExcludedIndexers { get; set; }
    }

    // What the API returns. It must never include the API key
    public class AppSyncAppResponse
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public AppSyncAppType Type { get; set; }
        public string Url { get; set; }
        public bool HasApiKey { get; set; }

        // Null if it uses the Base URL Override of the server configuration
        public string JackettUrl { get; set; }

        public bool Enabled { get; set; }
        public List<string> ExcludedIndexers { get; set; }

        // True while a sync is running or waiting for its turn
        public bool IsSyncing { get; set; }

        public AppSyncRunResult LastResult { get; set; }
    }
}
