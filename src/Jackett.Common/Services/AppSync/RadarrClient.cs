using System;
using System.Collections.Generic;
using System.Net.Http;
using Jackett.Common.Models;
using Jackett.Common.Models.Config;

namespace Jackett.Common.Services.AppSync
{
    public class RadarrClient : ServarrClientBase
    {
        public RadarrClient(RuntimeSettings runtimeSettings)
            : base(runtimeSettings)
        {
        }

        public RadarrClient(HttpMessageHandler handler, TimeSpan timeout, TimeSpan saveTimeout)
            : base(handler, timeout, saveTimeout)
        {
        }

        public override AppSyncAppType Type => AppSyncAppType.Radarr;

        public override AppSyncCategories Categories { get; } = new AppSyncCategories
        {
            AvailableCategories = new[] { TorznabCatType.Movies, TorznabCatType.Other, TorznabCatType.TV },
            DefaultCategories = AppSyncCategories.GetIds(
                TorznabCatType.Movies, TorznabCatType.MoviesForeign, TorznabCatType.MoviesOther, TorznabCatType.MoviesSD,
                TorznabCatType.MoviesHD, TorznabCatType.MoviesUHD, TorznabCatType.MoviesBluRay, TorznabCatType.Movies3D,
                TorznabCatType.MoviesDVD, TorznabCatType.MoviesWEBDL, TorznabCatType.Other)
        };

        protected override IReadOnlyList<string> ApiVersions { get; } = new[] { "v3" };
    }
}
