using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Jackett.Common.Models;
using Jackett.Common.Models.Config;
using Jackett.Common.Models.DTO;

namespace Jackett.Common.Services.AppSync
{
    /// <summary>
    /// Decides what has to change in an app to match the indexers configured in Jackett.
    /// Pure logic: it does not access the network or the disk.
    /// </summary>
    public static class AppSyncPlanner
    {
        public const string DefaultNameSuffix = "(Jackett)";

        private static readonly Regex _TorznabUrlRegex = new Regex(
            "/indexers/([^/]+)/results/torznab", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <param name="app">App to synchronize</param>
        /// <param name="loadedIndexers">All the indexers loaded in Jackett, including the ones not configured</param>
        /// <param name="remoteIndexers">All the indexers that exist in the app</param>
        /// <param name="apiKeyHash">Hash of the current Jackett API key</param>
        public static AppSyncPlan BuildPlan(AppSyncApp app, IReadOnlyCollection<AppSyncLocalIndexer> loadedIndexers,
                                            IReadOnlyCollection<AppSyncRemoteIndexer> remoteIndexers, string apiKeyHash)
        {
            var plan = new AppSyncPlan();

            // Loading the definitions may have failed. Doing nothing is safer than deleting everything
            if (loadedIndexers.Count == 0)
                return plan;

            var currentIds = GetCurrentIds(loadedIndexers);
            var names = loadedIndexers.GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
                                      .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
            var remotes = GetRemoteMatches(app, remoteIndexers, currentIds, names, plan);

            var excludedIds = new HashSet<string>(
                app.ExcludedIndexers.Select(id => ResolveId(id, currentIds)), StringComparer.OrdinalIgnoreCase);
            var wantedIndexers = loadedIndexers
                .Where(i => i.IsConfigured && !excludedIds.Contains(i.Id))
                .OrderBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var indexer in wantedIndexers)
            {
                var action = PlanIndexer(app, indexer, remotes[indexer.Id].ToList(), apiKeyHash);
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

        /// <summary>
        /// Returns the categories of an indexer that are useful for an app, sorted and without duplicates.
        /// </summary>
        public static List<int> GetAppCategories(AppSyncAppType appType, IEnumerable<int> categories)
        {
            Func<int, bool> isSupported = appType switch
            {
                AppSyncAppType.Sonarr => c => c >= 5000 && c < 6000,
                AppSyncAppType.Radarr => c => c >= 2000 && c < 3000,
                AppSyncAppType.Lidarr => c => c >= 3000 && c < 4000 &&
                                              c != TorznabCatType.AudioVideo.ID && c != TorznabCatType.AudioAudiobook.ID,
                _ => throw new ArgumentOutOfRangeException(nameof(appType), appType, null)
            };

            return categories.Where(isSupported).Distinct().OrderBy(c => c).ToList();
        }

        private static AppSyncAction PlanIndexer(AppSyncApp app, AppSyncLocalIndexer indexer,
                                                 IReadOnlyCollection<RemoteMatch> matches, string apiKeyHash)
        {
            var categories = GetAppCategories(app.Type, indexer.Categories);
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
                AnimeCategories = app.Type == AppSyncAppType.Sonarr
                    ? categories.Where(c => c == TorznabCatType.TVAnime.ID).ToList()
                    : null
            };

            if (matches.Count == 0)
                return action;

            // Prefer the indexer we already manage over the ones that could be adopted
            var owned = matches.Where(m => m.IsOwned)
                               .OrderBy(m => m.Record == null)
                               .ThenBy(m => m.Remote.Id)
                               .FirstOrDefault();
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
            var lastName = owned.Record?.Name ?? GetName(indexer.Name, null);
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

        // Adopted indexers are always updated, because the API key they have is unknown
        private static bool NeedsUpdate(RemoteMatch owned, AppSyncAction wanted, string apiKeyHash) =>
            owned.Record == null ||
            owned.Record.ApiKeyHash != apiKeyHash ||
            owned.Remote.BaseUrl.TrimEnd('/') != wanted.BaseUrl.TrimEnd('/') ||
            !SameCategories(owned.Remote.Categories, wanted.Categories) ||
            (wanted.AnimeCategories != null && !SameCategories(owned.Remote.AnimeCategories, wanted.AnimeCategories));

        private static bool SameCategories(IEnumerable<int> current, IEnumerable<int> wanted) =>
            new HashSet<int>(current ?? Enumerable.Empty<int>()).SetEquals(wanted);

        private static ILookup<string, RemoteMatch> GetRemoteMatches(
            AppSyncApp app, IEnumerable<AppSyncRemoteIndexer> remoteIndexers, IDictionary<string, string> currentIds,
            IDictionary<string, string> names, AppSyncPlan plan)
        {
            var matches = new Dictionary<int, RemoteMatch>();
            foreach (var remote in remoteIndexers)
            {
                var urlMatch = _TorznabUrlRegex.Match(remote.BaseUrl ?? "");
                if (urlMatch.Success)
                {
                    var urlId = Uri.UnescapeDataString(urlMatch.Groups[1].Value);
                    var indexerId = ResolveId(urlId, currentIds);
                    names.TryGetValue(indexerId, out var name);
                    matches[remote.Id] = new RemoteMatch
                    {
                        Remote = remote,
                        IndexerId = indexerId,
                        IsOwned = CanBeAdopted(app, remote, urlId, name)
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
                    match.IsOwned = true;
                }
                else
                {
                    plan.StaleRecords.Add(record);
                }
            }

            return matches.Values.ToLookup(m => m.IndexerId, StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsConfirmed(AppSyncApp app, AppSyncOwnedIndexer record, AppSyncRemoteIndexer remote) =>
            (remote.Name == record.Name || HasDefaultSuffix(remote)) &&
            (string.Equals(remote.BaseUrl.TrimEnd('/'), record.BaseUrl?.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ||
             remote.BaseUrl.StartsWith(GetIndexersUrl(app), StringComparison.OrdinalIgnoreCase));

        // Indexers created by the external sync script are recognized by their name and by pointing to this Jackett.
        // A custom suffix could be any word, so with it the whole name has to match.
        // The "all" indexer and the filters (type:public, tag:foo...) are never synchronized, so the user created them
        private static bool CanBeAdopted(AppSyncApp app, AppSyncRemoteIndexer remote, string urlId, string name) =>
            (HasDefaultSuffix(remote) || (name != null && remote.Name == GetName(name, app.NameSuffix))) &&
            remote.BaseUrl.StartsWith(GetIndexersUrl(app), StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(urlId, "all", StringComparison.OrdinalIgnoreCase) &&
            !urlId.Contains(":");

        private static bool HasDefaultSuffix(AppSyncRemoteIndexer remote) =>
            remote.Name != null && remote.Name.EndsWith($" {DefaultNameSuffix}", StringComparison.Ordinal);

        private static string GetName(string indexerName, string suffix) => $"{indexerName} {suffix ?? DefaultNameSuffix}";

        private static string GetIndexersUrl(AppSyncApp app) => $"{app.JackettUrl.TrimEnd('/')}/api/v2.0/indexers/";

        // Maps every known ID, including the ones used before a rename, to the current one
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
            public bool IsOwned { get; set; }

            // Null when it is not owned, or when it is going to be adopted
            public AppSyncOwnedIndexer Record { get; set; }
        }
    }
}
