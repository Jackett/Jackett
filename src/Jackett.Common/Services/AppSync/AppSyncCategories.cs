using System.Collections.Generic;
using System.Linq;
using Jackett.Common.Models;

namespace Jackett.Common.Services.AppSync
{
    public class AppSyncCategories
    {
        // The same ones that the app shows in its own settings
        public IReadOnlyCollection<TorznabCategory> AvailableCategories { get; set; }

        public IReadOnlyCollection<int> DefaultCategories { get; set; }
        public IReadOnlyCollection<int> DefaultAnimeCategories { get; set; }

        public bool AreAvailable(IEnumerable<int> categories) =>
            !categories.Except(AvailableCategories.SelectMany(c => c.SubCategories.Append(c)).Select(c => c.ID)).Any();

        public static int[] GetIds(params TorznabCategory[] categories) => categories.Select(c => c.ID).ToArray();
    }
}
