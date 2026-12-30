using System;
using System.Collections.Generic;
using Jackett.Common.Models.Config;
using Jackett.Common.Models.DTO;

namespace Jackett.Common.Services.AppSync
{
    public class AppSyncLocalIndexer
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsConfigured { get; set; }

        // True with IsConfigured false when a configured indexer could not be loaded or its last edit failed.
        // The user has not deleted it, so it must not be deleted from the apps
        public bool HasSavedConfig { get; set; }

        public IReadOnlyCollection<string> Replaces { get; set; } = Array.Empty<string>();
        public IReadOnlyCollection<int> Categories { get; set; } = Array.Empty<int>();
    }

    public class AppSyncRemoteIndexer
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string BaseUrl { get; set; }
        public IReadOnlyCollection<int> Categories { get; set; } = Array.Empty<int>();
        public IReadOnlyCollection<int> AnimeCategories { get; set; } = Array.Empty<int>();
        public AppSyncIndexerSettings Settings { get; set; } = new AppSyncIndexerSettings();
    }

    public class AppSyncAction
    {
        public AppSyncActionType Type { get; set; }
        public string IndexerId { get; set; }
        public string Name { get; set; }
        public string NewName { get; set; }
        public string OwnedName { get; set; }
        public string RemoteId { get; set; }

        // URL the remote indexer had when the plan was made, used to detect later changes before touching it
        public string RemoteBaseUrl { get; set; }

        public string BaseUrl { get; set; }
        public IReadOnlyCollection<int> Categories { get; set; }
        public IReadOnlyCollection<int> AnimeCategories { get; set; }
        public AppSyncIndexerSettings Settings { get; set; } = new AppSyncIndexerSettings();
    }

    public class AppSyncPlan
    {
        public List<AppSyncAction> Actions { get; } = new List<AppSyncAction>();
        public List<AppSyncOwnedIndexer> RecoveredRecords { get; } = new List<AppSyncOwnedIndexer>();
        public List<AppSyncOwnedIndexer> StaleRecords { get; } = new List<AppSyncOwnedIndexer>();
    }
}
