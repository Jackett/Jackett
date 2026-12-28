using System.Collections.Generic;
using System.Linq;
using Jackett.Common.Models;
using Jackett.Common.Models.Config;

namespace Jackett.Common.Services.AppSync
{
    public class AppSyncCategories
    {
        public static readonly IReadOnlyDictionary<AppSyncAppType, AppSyncCategories> ByApp =
            new Dictionary<AppSyncAppType, AppSyncCategories>
            {
                [AppSyncAppType.Sonarr] = new AppSyncCategories
                {
                    AvailableCategories = new[] { TorznabCatType.TV, TorznabCatType.Other, TorznabCatType.Movies },
                    SyncCategories = GetIds(
                        TorznabCatType.TV, TorznabCatType.TVWEBDL, TorznabCatType.TVForeign, TorznabCatType.TVSD,
                        TorznabCatType.TVHD, TorznabCatType.TVUHD, TorznabCatType.TVOther, TorznabCatType.TVSport,
                        TorznabCatType.TVDocumentary, TorznabCatType.Other),
                    SyncAnimeCategories = GetIds(TorznabCatType.TVAnime)
                },
                [AppSyncAppType.Radarr] = new AppSyncCategories
                {
                    AvailableCategories = new[] { TorznabCatType.Movies, TorznabCatType.Other, TorznabCatType.TV },
                    SyncCategories = GetIds(
                        TorznabCatType.Movies, TorznabCatType.MoviesForeign, TorznabCatType.MoviesOther,
                        TorznabCatType.MoviesSD, TorznabCatType.MoviesHD, TorznabCatType.MoviesUHD,
                        TorznabCatType.MoviesBluRay, TorznabCatType.Movies3D, TorznabCatType.MoviesDVD,
                        TorznabCatType.MoviesWEBDL, TorznabCatType.Other)
                },
                [AppSyncAppType.Lidarr] = new AppSyncCategories
                {
                    AvailableCategories = new[] { TorznabCatType.Audio, TorznabCatType.Other },
                    SyncCategories = GetIds(
                        TorznabCatType.Audio, TorznabCatType.AudioMP3, TorznabCatType.AudioLossless,
                        TorznabCatType.AudioOther, TorznabCatType.AudioForeign, TorznabCatType.Other)
                }
            };

        // The same ones that the app shows in its own settings
        public IReadOnlyCollection<TorznabCategory> AvailableCategories { get; private set; }

        // Default ones
        public IReadOnlyCollection<int> SyncCategories { get; private set; }
        public IReadOnlyCollection<int> SyncAnimeCategories { get; private set; }

        public bool AreAvailable(IEnumerable<int> categories) =>
            !categories.Except(AvailableCategories.SelectMany(c => c.SubCategories.Append(c)).Select(c => c.ID)).Any();

        private static int[] GetIds(params TorznabCategory[] categories) => categories.Select(c => c.ID).ToArray();
    }
}
