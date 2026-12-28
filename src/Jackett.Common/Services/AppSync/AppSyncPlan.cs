using System;
using System.Collections.Generic;
using Jackett.Common.Models.Config;
using Jackett.Common.Models.DTO;

namespace Jackett.Common.Services.AppSync
{
    // Indexer loaded in Jackett, configured or not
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

    // Indexer that exists in the app
    public class AppSyncRemoteIndexer
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string BaseUrl { get; set; }
        public IReadOnlyCollection<int> Categories { get; set; } = Array.Empty<int>();
        public IReadOnlyCollection<int> AnimeCategories { get; set; } = Array.Empty<int>();
    }

    public class AppSyncAction
    {
        public AppSyncActionType Type { get; set; }
        public string IndexerId { get; set; }
        public string Name { get; set; }

        // Only for Update, if the indexer has to be renamed
        public string NewName { get; set; }

        // Only for Create and Update. Name to remember as the last one set by Jackett
        public string OwnedName { get; set; }

        // Null when the indexer has to be created
        public int? RemoteId { get; set; }

        // URL the remote indexer had when the plan was made, used to detect later changes before touching it
        public string RemoteBaseUrl { get; set; }

        // The properties below are only set for Create and Update
        public string BaseUrl { get; set; }
        public IReadOnlyCollection<int> Categories { get; set; }

        // Null when the app does not support anime categories
        public IReadOnlyCollection<int> AnimeCategories { get; set; }
    }

    public class AppSyncPlan
    {
        public List<AppSyncAction> Actions { get; } = new List<AppSyncAction>();

        // Ownership records to forget: the remote indexer is gone or now points to something else
        public List<AppSyncOwnedIndexer> StaleRecords { get; } = new List<AppSyncOwnedIndexer>();
    }
}
