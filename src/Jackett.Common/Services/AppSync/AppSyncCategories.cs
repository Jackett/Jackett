using System.Collections.Generic;
using System.Linq;
using Jackett.Common.Models;

namespace Jackett.Common.Services.AppSync
{
    public class AppSyncCategories
    {
        // The same ones that the app shows in its own settings
        public IReadOnlyCollection<TorznabCategory> AvailableCategories { get; set; }

        // Default ones
        public IReadOnlyCollection<int> SyncCategories { get; set; }

        // Null when the app does not have anime categories
        public IReadOnlyCollection<int> SyncAnimeCategories { get; set; }

        public bool AreAvailable(IEnumerable<int> categories) =>
            !categories.Except(AvailableCategories.SelectMany(c => c.SubCategories.Append(c)).Select(c => c.ID)).Any();

        public static int[] GetIds(params TorznabCategory[] categories) => categories.Select(c => c.ID).ToArray();
    }
}
