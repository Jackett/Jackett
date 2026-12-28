using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Jackett.Common.Models.Config;
using Jackett.Common.Models.DTO;

namespace Jackett.Common.Services.AppSync
{
    public static class AppSyncPlanner
    {
        public const string DefaultNameSuffix = "(Jackett)";

        private static readonly Regex _TorznabUrlRegex = new Regex(
            "/indexers/([^/]+)/results/torznab", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static AppSyncPlan BuildPlan(AppSyncApp app, AppSyncCategories defaults,
                                            IReadOnlyCollection<AppSyncLocalIndexer> loadedIndexers,
                                            IReadOnlyCollection<AppSyncRemoteIndexer> remoteIndexers, string apiKeyHash)
        {
            var plan = new AppSyncPlan();

            // Loading the definitions may have failed. Doing nothing is safer than deleting everything
            if (loadedIndexers.Count == 0)
                return plan;

            var currentIds = GetCurrentIds(loadedIndexers);
            var remotes = GetRemoteMatches(app, remoteIndexers, currentIds, plan);

            var excludedIds = new HashSet<string>(
                app.ExcludedIndexers.Select(id => ResolveId(id, currentIds)), StringComparer.OrdinalIgnoreCase);
            var wantedIndexers = loadedIndexers
                .Where(i => i.IsConfigured && !excludedIds.Contains(i.Id))
                .OrderBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var indexer in wantedIndexers)
            {
                var action = PlanIndexer(app, defaults, indexer, remotes[indexer.Id].ToList(), apiKeyHash);
                if (action != null)
                    plan.Actions.Add(action);
            }

            var keptIds = new HashSet<string>(
                loadedIndexers.Where(i => (i.IsConfigured || i.HasSavedConfig) && !excludedIds.Contains(i.Id)).Select(i => i.Id),
                StringComparer.OrdinalIgnoreCase);
            plan.Actions.AddRange(
                remotes.Where(group => !keptIds.Contains(group.Key))
                       .SelectMany(group => group)
                       .Where(match => match.IsOwned)
                       .Select(match => new AppSyncAction
                       {
                           Type = AppSyncActionType.Delete,
                           IndexerId = match.IndexerId,
                           Name = match.Remote.Name,
                           RemoteId = match.Remote.Id,
                           RemoteBaseUrl = match.Remote.BaseUrl
                       }));

            // the ones that are going to be deleted are already in the plan
            plan.Actions.AddRange(
                loadedIndexers.Where(i => i.IsConfigured && excludedIds.Contains(i.Id) && !remotes[i.Id].Any(m => m.IsOwned))
                              .OrderBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
                              .Select(i => new AppSyncAction
                              {
                                  Type = AppSyncActionType.Excluded,
                                  IndexerId = i.Id,
                                  Name = i.Name
                              }));

            return plan;
        }

        public static List<int> GetAppCategories(AppSyncApp app, AppSyncCategories defaults,
                                                 IEnumerable<int> indexerCategories)
        {
            var wanted = app.SyncCategories ?? defaults.DefaultCategories;
            var categories = indexerCategories.Intersect(wanted).OrderBy(c => c).ToList();

            // Most indexers have Other, so alone it does not mean that the indexer is useful for the app
            return categories.All(IsOther) && !wanted.All(IsOther) ? new List<int>() : categories;
        }

        private static List<int> GetAnimeCategories(AppSyncApp app, AppSyncCategories defaults,
                                                    IEnumerable<int> indexerCategories)
        {
            var wanted = app.SyncAnimeCategories ?? defaults.DefaultAnimeCategories;
            return wanted == null ? null : indexerCategories.Intersect(wanted).OrderBy(c => c).ToList();
        }

        private static bool IsOther(int category) => category >= 8000 && category < 9000;

        private static AppSyncAction PlanIndexer(AppSyncApp app, AppSyncCategories defaults,
                                                 AppSyncLocalIndexer indexer, IReadOnlyCollection<RemoteMatch> matches, string apiKeyHash)
        {
            var categories = GetAppCategories(app, defaults, indexer.Categories);
            if (categories.Count == 0)
                return null;

            var name = GetName(indexer.Name, app.NameSuffix);
            var action = new AppSyncAction
            {
                Type = AppSyncActionType.Create,
                IndexerId = indexer.Id,
                Name = name,
                OwnedName = name,
                BaseUrl = $"{GetIndexersUrl(app)}{indexer.Id}/results/torznab/",
                Categories = categories,
                AnimeCategories = GetAnimeCategories(app, defaults, indexer.Categories)
            };

            if (matches.Count == 0)
                return action;

            var owned = matches.Where(m => m.IsOwned).OrderBy(m => m.Remote.Id).FirstOrDefault();
            if (owned == null)
            {
                var existing = matches.First().Remote;
                return new AppSyncAction
                {
                    Type = AppSyncActionType.AlreadyExists,
                    IndexerId = indexer.Id,
                    Name = existing.Name,
                    RemoteId = existing.Id
                };
            }

            // follow the changes of the suffix, but respect the names chosen by the user
            var lastName = owned.Record.Name ?? GetName(indexer.Name, null);
            if (owned.Remote.Name == lastName && lastName != name)
                action.NewName = name;

            if (action.NewName == null && !NeedsUpdate(owned, action, apiKeyHash))
                return null;

            action.Type = AppSyncActionType.Update;
            action.Name = owned.Remote.Name;
            action.OwnedName = action.NewName ?? lastName;
            action.RemoteId = owned.Remote.Id;
            action.RemoteBaseUrl = owned.Remote.BaseUrl;
            return action;
        }

        private static bool NeedsUpdate(RemoteMatch owned, AppSyncAction wanted, string apiKeyHash) =>
            owned.Record.ApiKeyHash != apiKeyHash ||
            owned.Remote.BaseUrl.TrimEnd('/') != wanted.BaseUrl.TrimEnd('/') ||
            !SameCategories(owned.Remote.Categories, wanted.Categories) ||
            (wanted.AnimeCategories != null && !SameCategories(owned.Remote.AnimeCategories, wanted.AnimeCategories));

        private static bool SameCategories(IEnumerable<int> current, IEnumerable<int> wanted) =>
            new HashSet<int>(current ?? Enumerable.Empty<int>()).SetEquals(wanted);

        private static ILookup<string, RemoteMatch> GetRemoteMatches(
            AppSyncApp app, IEnumerable<AppSyncRemoteIndexer> remoteIndexers, IDictionary<string, string> currentIds,
            AppSyncPlan plan)
        {
            var matches = new Dictionary<int, RemoteMatch>();
            foreach (var remote in remoteIndexers)
            {
                var urlMatch = _TorznabUrlRegex.Match(remote.BaseUrl ?? "");
                if (urlMatch.Success)
                {
                    var urlId = Uri.UnescapeDataString(urlMatch.Groups[1].Value);
                    matches[remote.Id] = new RemoteMatch
                    {
                        Remote = remote,
                        IndexerId = ResolveId(urlId, currentIds)
                    };
                }
            }

            foreach (var record in app.OwnedIndexers)
            {
                // The user may have edited the remote indexer, or the app may have reused its ID
                if (matches.TryGetValue(record.RemoteId, out var match) &&
                    string.Equals(match.IndexerId, ResolveId(record.IndexerId, currentIds), StringComparison.OrdinalIgnoreCase) &&
                    (!record.NeedsConfirmation || IsConfirmed(app, record, match.Remote)))
                {
                    match.Record = record;
                }
                else
                {
                    plan.StaleRecords.Add(record);
                }
            }

            foreach (var pending in app.PendingIndexers)
            {
                var match = matches.Values.FirstOrDefault(
                    m => !m.IsOwned && m.Remote.Name == pending.Name && m.Remote.BaseUrl == pending.BaseUrl);
                if (match == null)
                    continue;

                match.Record = new AppSyncOwnedIndexer
                {
                    IndexerId = pending.IndexerId,
                    RemoteId = match.Remote.Id,
                    Name = pending.Name,
                    BaseUrl = pending.BaseUrl,
                    ApiKeyHash = pending.ApiKeyHash
                };
                plan.RecoveredRecords.Add(match.Record);
            }

            return matches.Values.ToLookup(m => m.IndexerId, StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsConfirmed(AppSyncApp app, AppSyncOwnedIndexer record, AppSyncRemoteIndexer remote) =>
            (remote.Name == record.Name || HasDefaultSuffix(remote)) &&
            (string.Equals(remote.BaseUrl.TrimEnd('/'), record.BaseUrl?.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ||
             remote.BaseUrl.StartsWith(GetIndexersUrl(app), StringComparison.OrdinalIgnoreCase));

        private static bool HasDefaultSuffix(AppSyncRemoteIndexer remote) =>
            remote.Name != null && remote.Name.EndsWith($" {DefaultNameSuffix}", StringComparison.Ordinal);

        private static string GetName(string indexerName, string suffix) => $"{indexerName} {suffix ?? DefaultNameSuffix}";

        private static string GetIndexersUrl(AppSyncApp app) => $"{app.JackettUrl.TrimEnd('/')}/api/v2.0/indexers/";

        private static Dictionary<string, string> GetCurrentIds(IReadOnlyCollection<AppSyncLocalIndexer> loadedIndexers)
        {
            var currentIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var indexer in loadedIndexers)
                currentIds[indexer.Id] = indexer.Id;

            foreach (var indexer in loadedIndexers)
            {
                foreach (var oldId in indexer.Replaces ?? Array.Empty<string>())
                {
                    if (!string.IsNullOrEmpty(oldId) && !currentIds.ContainsKey(oldId))
                        currentIds[oldId] = indexer.Id;
                }
            }

            return currentIds;
        }

        private static string ResolveId(string id, IDictionary<string, string> currentIds) =>
            currentIds.TryGetValue(id, out var currentId) ? currentId : id;

        private class RemoteMatch
        {
            public AppSyncRemoteIndexer Remote { get; set; }
            public string IndexerId { get; set; }
            public AppSyncOwnedIndexer Record { get; set; }
            public bool IsOwned => Record != null;
        }
    }
}
