using System;
using System.Collections.Generic;
using System.Net.Http;
using Jackett.Common.Models;
using Jackett.Common.Models.Config;
using Newtonsoft.Json.Linq;

namespace Jackett.Common.Services.AppSync
{
    public class SonarrClient : ServarrClientBase
    {
        public SonarrClient(RuntimeSettings runtimeSettings)
            : base(runtimeSettings)
        {
        }

        public SonarrClient(HttpMessageHandler handler, TimeSpan timeout, TimeSpan saveTimeout)
            : base(handler, timeout, saveTimeout)
        {
        }

        public override AppSyncAppType Type => AppSyncAppType.Sonarr;

        public override AppSyncCategories Categories { get; } = new AppSyncCategories
        {
            AvailableCategories = new[] { TorznabCatType.TV, TorznabCatType.Other, TorznabCatType.Movies },
            DefaultCategories = AppSyncCategories.GetIds(
                TorznabCatType.TV, TorznabCatType.TVWEBDL, TorznabCatType.TVForeign, TorznabCatType.TVSD,
                TorznabCatType.TVHD, TorznabCatType.TVUHD, TorznabCatType.TVOther, TorznabCatType.TVSport,
                TorznabCatType.TVDocumentary, TorznabCatType.Other),
            DefaultAnimeCategories = AppSyncCategories.GetIds(TorznabCatType.TVAnime)
        };

        protected override IReadOnlyList<string> ApiVersions { get; } = new[] { "v3" };

        protected override AppSyncRemoteIndexer ReadIndexer(JObject indexer)
        {
            var remote = base.ReadIndexer(indexer);
            remote.AnimeCategories = GetCategories(indexer, "animeCategories");
            return remote;
        }

        protected override void SetFields(AppSyncConnection connection, JObject indexer, AppSyncAction action,
                                          string jackettApiKey)
        {
            base.SetFields(connection, indexer, action, jackettApiKey);
            SetField(indexer, "animeCategories", new JArray(action.AnimeCategories));
        }
    }
}
