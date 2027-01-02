using System;
using System.Collections.Generic;
using System.Net.Http;
using Jackett.Common.Models;
using Jackett.Common.Models.Config;

namespace Jackett.Common.Services.AppSync
{
    public class LidarrClient : ServarrClientBase
    {
        public LidarrClient(RuntimeSettings runtimeSettings)
            : base(runtimeSettings)
        {
        }

        public LidarrClient(HttpMessageHandler handler, TimeSpan timeout, TimeSpan saveTimeout)
            : base(handler, timeout, saveTimeout)
        {
        }

        public override AppSyncAppType Type => AppSyncAppType.Lidarr;

        public override AppSyncCategories Categories { get; } = new AppSyncCategories
        {
            AvailableCategories = new[] { TorznabCatType.Audio, TorznabCatType.Other },
            DefaultCategories = AppSyncCategories.GetIds(
                TorznabCatType.Audio, TorznabCatType.AudioMP3, TorznabCatType.AudioLossless, TorznabCatType.AudioOther,
                TorznabCatType.AudioForeign, TorznabCatType.Other)
        };

        protected override IReadOnlyList<string> ApiVersions { get; } = new[] { "v1" };
    }
}
