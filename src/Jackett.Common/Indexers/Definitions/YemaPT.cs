using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Jackett.Common.Exceptions;
using Jackett.Common.Models;
using Jackett.Common.Models.IndexerConfig.Bespoke;
using Jackett.Common.Services.Interfaces;
using Jackett.Common.Utils.Clients;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;

namespace Jackett.Common.Indexers.Definitions
{
    public class YemaPT : IndexerBase
    {
        public override string Id => "yemapt";
        public override string Name => "YemaPT";
        public override string Description => "YemaPT is a CHINESE Private Torrent Tracker for GENERAL";
        public override string SiteLink { get; protected set; } = "https://www.yemapt.org/";
        public override string Language => "zh-CN";
        public override string Type => "private";
        public override bool SupportsPagination => true;
        private const int MaxPageSize = 40;
        public override int PageSize => MaxPageSize;
        public override TorznabCapabilities TorznabCaps { get; protected set; } = SetCapabilities();

        private ConfigurationDataYemaPT Settings => (ConfigurationDataYemaPT)configData;

        public YemaPT(IIndexerConfigurationService configService, WebClient client, Logger logger, IProtectionService p, ICacheService cs)
            : base(configService, client, logger, new ConfigurationDataYemaPT(), p, cs)
        {
        }

        private static TorznabCapabilities SetCapabilities()
        {
            var caps = new TorznabCapabilities
            {
                LimitsDefault = MaxPageSize,
                LimitsMax = MaxPageSize,
                TvSearchParams = { TvSearchParam.Q, TvSearchParam.Season, TvSearchParam.Ep },
                MovieSearchParams = { MovieSearchParam.Q },
                MusicSearchParams = { MusicSearchParam.Q },
                BookSearchParams = { BookSearchParam.Q }
            };
            caps.Categories.AddCategoryMapping(3, TorznabCatType.PC, "软件");
            caps.Categories.AddCategoryMapping(4, TorznabCatType.Movies, "电影");
            caps.Categories.AddCategoryMapping(5, TorznabCatType.TV, "剧集");
            caps.Categories.AddCategoryMapping(6, TorznabCatType.TV, "短剧");
            caps.Categories.AddCategoryMapping(8, TorznabCatType.Audio, "音乐");
            caps.Categories.AddCategoryMapping(9, TorznabCatType.AudioAudiobook, "广播剧");
            caps.Categories.AddCategoryMapping(10, TorznabCatType.PCGames, "游戏");
            caps.Categories.AddCategoryMapping(12, TorznabCatType.Books, "书籍");
            caps.Categories.AddCategoryMapping(13, TorznabCatType.TV, "综艺");
            caps.Categories.AddCategoryMapping(14, TorznabCatType.TVAnime, "动漫");
            caps.Categories.AddCategoryMapping(15, TorznabCatType.TVDocumentary, "纪录片");
            caps.Categories.AddCategoryMapping(16, TorznabCatType.AudioVideo, "MV/演唱会");
            caps.Categories.AddCategoryMapping(17, TorznabCatType.TVSport, "体育");
            caps.Categories.AddCategoryMapping(19, TorznabCatType.Books, "教育书籍");
            caps.Categories.AddCategoryMapping(20, TorznabCatType.Audio, "教育音频");
            caps.Categories.AddCategoryMapping(21, TorznabCatType.Other, "教育视频");
            caps.Categories.AddCategoryMapping(22, TorznabCatType.Other, "其他");
            return caps;
        }

        public override async Task<IndexerConfigurationStatus> ApplyConfiguration(JToken configJson)
        {
            LoadValuesFromJson(configJson);
            await PerformQuery(new TorznabQuery { Limit = 1 });
            await ConfigureIfOK(string.Empty, true, null);
            return IndexerConfigurationStatus.Completed;
        }

        private async Task<T> PostAsync<T>(string path, object body = null) where T : class
        {
            if (string.IsNullOrWhiteSpace(Settings.ApiKey.Value))
                throw new Exception("Missing YemaPT API Auth Key.");

            var response = await RequestWithCookiesAsync($"{SiteLink}openApi/torrent/{path}",
                method: RequestType.POST,
                rawbody: body == null ? null : JsonConvert.SerializeObject(body, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }),
                headers: new Dictionary<string, string>
                {
                    { "Authorization", Settings.ApiKey.Value.Trim() },
                    { "Content-Type", "application/json" }
                });

            if ((int)response.Status == 429)
                throw new TooManyRequestsException("YemaPT request limit reached.", response);
            if (response.HasHttpError || response.IsRedirect)
                throw new Exception($"YemaPT returned HTTP {(int)response.Status}. Check your API Auth Key.");

            var result = JsonConvert.DeserializeObject<ApiResult<T>>(response.ContentString);
            if (result?.Success != true || result.Data == null)
                throw new Exception($"YemaPT API error {result?.ErrorCode}. Check your API Auth Key and permissions.");
            return result.Data;
        }

        protected override async Task<IEnumerable<ReleaseInfo>> PerformQuery(TorznabQuery query)
        {
            var keyword = query.GetQueryString();
            if (keyword.Length >= 128 || query.Offset < 0 || query.Offset >= PageSize * 1000)
                return Array.Empty<ReleaseInfo>();

            var categories = MapTorznabCapsToTrackers(query);
            var releases = new List<ReleaseInfo>();
            // OpenAPI accepts only one category. For grouped searches count matching rows
            // before applying offset and limit. Bound the scan to protect the user's quota.
            var grouped = categories.Count > 1;
            var skip = grouped ? query.Offset : query.Offset % PageSize;
            var firstPage = grouped ? 1 : query.Offset / PageSize + 1;
            var lastPage = grouped ? 5 : 1000;
            var limit = query.Limit > 0 ? Math.Min(PageSize, query.Limit) : PageSize;
            for (var page = firstPage; page <= lastPage; page++)
            {
                var torrents = await PostAsync<List<Torrent>>("fetchOpenTorrentList.json", new
                {
                    keyword = string.IsNullOrWhiteSpace(keyword) ? null : keyword,
                    categoryId = categories.Count == 1 ? int.Parse(categories[0], CultureInfo.InvariantCulture) : (int?)null,
                    downloadPromotionType = Settings.FreeleechOnly.Value ? "free" : null,
                    pageParam = new { current = page, pageSize = PageSize },
                    sorter = new { field = "listingTime", order = "descend" }
                });

                foreach (var torrent in torrents)
                {
                    if (grouped && !categories.Contains(torrent.CategoryId.ToString(CultureInfo.InvariantCulture)))
                        continue;
                    if (skip > 0)
                    {
                        skip--;
                        continue;
                    }

                    var release = ToRelease(torrent);
                    if (Settings.FreeleechOnly.Value && release.DownloadVolumeFactor != 0)
                        continue;
                    releases.Add(release);
                    if (releases.Count == limit)
                        return releases;
                }
                if (torrents.Count < PageSize)
                    break;
            }
            return releases;
        }

        private ReleaseInfo ToRelease(Torrent torrent)
        {
            var now = DateTime.UtcNow;
            var categories = MapTrackerCatToNewznab(torrent.CategoryId.ToString(CultureInfo.InvariantCulture));
            return new ReleaseInfo
            {
                // Jackett deduplicates by URI without fragments. Use the stable Link as the default GUID.
                Details = new Uri($"{SiteLink}#/torrent/detail/{torrent.Id}"),
                Link = new Uri($"{SiteLink}openApi/torrent/generateDownloadKey.json?id={torrent.Id}"),
                Title = torrent.ShowName,
                Description = torrent.ShortDesc,
                Category = categories.Count > 0 ? categories : new[] { TorznabCatType.Other.ID },
                Size = torrent.FileSize,
                PublishDate = ParseTime(torrent.ListingTime).ToLocalTime(),
                Seeders = torrent.SeedNum,
                Peers = torrent.SeedNum + torrent.LeechNum,
                DownloadVolumeFactor = ParseTime(torrent.DownloadPromotionEndTime) > now
                    ? torrent.DownloadPromotion switch { "free" => 0, "half" => 0.5, _ => 1 } : 1,
                UploadVolumeFactor = ParseTime(torrent.UploadPromotionEndTime) > now
                    ? torrent.UploadPromotion switch { "double_upload" => 2, "one_half" => 1.5, _ => 1 } : 1
            };
        }

        private static DateTime ParseTime(string value)
        {
            if (string.IsNullOrEmpty(value))
                return DateTime.MinValue;
            if (DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
                return new DateTimeOffset(local, TimeSpan.FromHours(8)).UtcDateTime;
            return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture).UtcDateTime;
        }

        public override async Task<byte[]> Download(Uri link)
        {
            if (!long.TryParse(System.Web.HttpUtility.ParseQueryString(link.Query)["id"], out var id) || id <= 0)
                throw new ArgumentException("Missing YemaPT torrent ID.", nameof(link));

            var token = await PostAsync<string>($"generateDownloadKey.json?id={id}");
            if (string.IsNullOrWhiteSpace(token))
                throw new Exception("YemaPT returned an empty download key.");
            return await base.Download(new Uri($"{SiteLink}api/torrent/download1?token={Uri.EscapeDataString(token)}"));
        }

        private sealed class ApiResult<T>
        {
            public bool Success { get; set; }
            public int? ErrorCode { get; set; }
            public T Data { get; set; }
        }

        private sealed class Torrent
        {
            public long Id { get; set; }
            public long FileSize { get; set; }
            public int CategoryId { get; set; }
            public int SeedNum { get; set; }
            public int LeechNum { get; set; }
            public string ShowName { get; set; }
            public string ShortDesc { get; set; }
            public string ListingTime { get; set; }
            public string DownloadPromotion { get; set; }
            public string UploadPromotion { get; set; }
            public string DownloadPromotionEndTime { get; set; }
            public string UploadPromotionEndTime { get; set; }
        }
    }
}
