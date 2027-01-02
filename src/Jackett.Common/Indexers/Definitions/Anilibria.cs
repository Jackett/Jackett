using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Jackett.Common.Extensions;
using Jackett.Common.Models;
using Jackett.Common.Models.IndexerConfig.Bespoke;
using Jackett.Common.Services.Interfaces;
using Jackett.Common.Utils.Clients;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;
using WebClient = Jackett.Common.Utils.Clients.WebClient;

namespace Jackett.Common.Indexers.Definitions
{
    [ExcludeFromCodeCoverage]
    public class Anilibria : IndexerBase
    {
        public override string Id => "anilibria";
        public override string Name => "Anilibria";
        public override string Description => "Anilibria is a russian-language anime distribution platform";
        public override string SiteLink { get; protected set; } = "https://aniliberty.top/";
        public override string[] LegacySiteLinks => new[]
        {
            "https://www.anilibria.tv/",
            "https://anilibria.top/",
        };
        // API DOCS at https://aniliberty.top/api/docs/v1
        private string ApiBase => $"{SiteLink}api/v1/";
        public override string Language => "ru-RU";
        public override string Type => "public";
        public override TorznabCapabilities TorznabCaps => SetCapabilities();
        private ConfigurationDataAnilibria ConfigData => (ConfigurationDataAnilibria)configData;
        private const int DefaultRssLimit = 15;
        public Anilibria(IIndexerConfigurationService configService, WebClient wc, Logger l, IProtectionService ps,
                            ICacheService cs) : base(
            configService: configService, client: wc, logger: l, p: ps, cacheService: cs,
            configData: new ConfigurationDataAnilibria())
        {
            // requestDelay to try to avoid DDoS-Guard and having to wait for Flaresolverr to resolve challenges
            webclient.requestDelay = 2.1;
        }

        private static TorznabCapabilities SetCapabilities()
        {
            var caps = new TorznabCapabilities
            {
                TvSearchParams = new List<TvSearchParam> { TvSearchParam.Q, TvSearchParam.Season, TvSearchParam.Ep },
                MovieSearchParams = new List<MovieSearchParam> { MovieSearchParam.Q }
            };
            caps.Categories.AddCategoryMapping("TV", TorznabCatType.TVAnime, "Аниме TV");
            caps.Categories.AddCategoryMapping("MOVIE", TorznabCatType.Movies, "Аниме Фильмы");
            caps.Categories.AddCategoryMapping("OVA", TorznabCatType.TVAnime, "Аниме OVA");
            caps.Categories.AddCategoryMapping("ONA", TorznabCatType.TVAnime, "Аниме ONA");
            caps.Categories.AddCategoryMapping("SPECIAL", TorznabCatType.TVAnime, "Аниме Спешл");
            caps.Categories.AddCategoryMapping("WEB", TorznabCatType.TVAnime, "Аниме WEB");
            caps.Categories.AddCategoryMapping("OAD", TorznabCatType.TVAnime, "Аниме OAD");
            caps.Categories.AddCategoryMapping("DORAMA", TorznabCatType.TV, "Дорамы");
            return caps;
        }

        public override async Task<IndexerConfigurationStatus> ApplyConfiguration(JToken configJson)
        {
            LoadValuesFromJson(configJson);
            IsConfigured = false;

            try
            {
                var results = await PerformQuery(new TorznabQuery());

                if (!results.Any())
                {
                    throw new Exception("API unavailable or unknown error");
                }

                IsConfigured = true;
                SaveConfig();
            }
            catch (Exception e)
            {
                throw new ExceptionWithConfigData(e.Message, configData);
            }

            return IndexerConfigurationStatus.Completed;
        }

        protected override async Task<IEnumerable<ReleaseInfo>> PerformQuery(TorznabQuery query)
        {
            return query?.GetQueryString().IsNotNullOrWhiteSpace() ?? false
                ? await SearchReleasesAsync(query)
                : await ReturnLastReleasesAsync(query);
        }

        private async Task<IEnumerable<ReleaseInfo>> ReturnLastReleasesAsync(TorznabQuery query)
        {
            var limit = query.IsTest || !IsConfigured ? 1 : DefaultRssLimit;
            var response = await RequestWithCookiesAsync($"{ApiBase}anime/torrents?limit={limit}");
            return MapToReleaseInfo(response, query);
        }

        private async Task<IEnumerable<ReleaseInfo>> SearchReleasesAsync(TorznabQuery query)
        {
            var queryString = query.GetQueryString();
            var primaryQuery = string.IsNullOrWhiteSpace(query.SearchTerm) ? queryString : query.SearchTerm.Trim();
            var fallbackQuery = query.SanitizedSearchTerm.Trim();
            var releases = new List<ReleaseInfo>();
            IReadOnlyList<AnilibriaSearchResult> searchResults = Array.Empty<AnilibriaSearchResult>();
            var usedQuery = primaryQuery;

            foreach (var candidate in new[] { primaryQuery, fallbackQuery }
                         .Where(c => !string.IsNullOrWhiteSpace(c))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var searchResponse = await RequestWithCookiesAsync($"{ApiBase}app/search/releases?query={Uri.EscapeDataString(candidate)}");
                searchResults = JsonConvert.DeserializeObject<IReadOnlyList<AnilibriaSearchResult>>(searchResponse.ContentString)
                                ?? Array.Empty<AnilibriaSearchResult>();
                usedQuery = candidate;
                if (searchResults.Any(r => r?.Id.HasValue == true))
                    break;
            }

            var releaseIds = FilterSearchReleaseIds(query, usedQuery, searchResults);

            const int batchSize = 50;
            for (var offset = 0; offset < releaseIds.Count; offset += batchSize)
            {
                var ids = string.Join(",", releaseIds.Skip(offset).Take(batchSize));
                var url = $"{ApiBase}anime/releases/list?ids={ids}&include=torrents&limit={batchSize}";
                try
                {
                    var torrentsResponse = await RequestWithCookiesAsync(url);
                    releases.AddRange(MapToReleaseInfo(torrentsResponse, query));
                }
                catch (Exception ex)
                {
                    logger.Error(ex, "Anilibria: Failed to load url [{0}]: {1}", url, ex.Message);
                }
            }

            return releases;
        }

        private IReadOnlyList<long> FilterSearchReleaseIds(TorznabQuery torznabQuery, string query, IReadOnlyList<AnilibriaSearchResult> results)
        {
            var valid = results.Where(r => r?.Id.HasValue == true).ToList();
            if (torznabQuery != null && torznabQuery.Categories.Length > 0)
            {
                var allowedCategories = TorznabCaps.Categories.ExpandTorznabQueryCategories(torznabQuery);
                valid = valid
                    .Where(r => GetCategory(r.Type?.Value).Any(allowedCategories.Contains))
                    .ToList();
            }

            var tokens = Tokenize(query).Distinct().ToList();
            if (tokens.Count >= 2)
            {
                var matching = valid
                    .Where(r => MatchesAllTokens(r, tokens))
                    .Select(r => r.Id.Value)
                    .Distinct()
                    .ToList();
                if (matching.Count > 0)
                    return matching;
            }

            return valid.Select(r => r.Id.Value).Distinct().ToList();
        }

        private static IEnumerable<string> Tokenize(string text) =>
            Regex.Matches(text ?? string.Empty, @"[\p{L}\p{N}]+")
                .Cast<Match>()
                .Select(m => m.Value.ToLowerInvariant().Replace('ё', 'е'))
                .Where(t => t.Length > 1 || char.IsDigit(t[0]));

        private static bool MatchesAllTokens(AnilibriaSearchResult result, IReadOnlyCollection<string> tokens)
        {
            var text = string.Join(" ", new[]
            {
                result.Name?.Main,
                result.Name?.English,
                result.Name?.Alternative,
                result.Alias
            }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var words = Tokenize(text).ToHashSet();
            return tokens.All(words.Contains);
        }

        private List<ReleaseInfo> MapToReleaseInfo(WebResult torrentsResponse, TorznabQuery query = null)
        {
            var releases = new List<ReleaseInfo>();
            if (string.IsNullOrWhiteSpace(torrentsResponse?.ContentString))
                return releases;

            var token = JToken.Parse(torrentsResponse.ContentString);
            if (token == null || token.Type == JTokenType.Null)
                return releases;

            IReadOnlyList<AnilibriaTorrent> torrents;
            if (token is JObject rootObject && rootObject["data"] is JArray dataArray)
            {
                var releaseWrappers = dataArray.OfType<JObject>()
                    .Where(item => item["torrents"] is JArray)
                    .ToList();
                if (releaseWrappers.Count > 0)
                {
                    var flattened = new JArray();
                    foreach (var wrapper in releaseWrappers)
                    {
                        foreach (var torrentToken in wrapper["torrents"])
                            flattened.Add(torrentToken);
                    }
                    torrents = flattened.ToObject<IReadOnlyList<AnilibriaTorrent>>();
                }
                else
                {
                    torrents = dataArray.ToObject<IReadOnlyList<AnilibriaTorrent>>();
                }
            }
            else
            {
                switch (token.Type)
                {
                    case JTokenType.Array:
                        torrents = token.ToObject<IReadOnlyList<AnilibriaTorrent>>();
                        break;
                    case JTokenType.Object:
                        {
                            var singleTorrent = token.ToObject<AnilibriaTorrent>();
                            torrents = new List<AnilibriaTorrent> { singleTorrent };
                            break;
                        }
                    default:
                        return releases;
                }
            }

            if (torrents == null)
                return releases;

            releases.AddRange(
                from torrent in torrents
                where torrent?.Release?.Name != null
                      && torrent.Hash.IsNotNullOrWhiteSpace()
                      && MatchesSeasonEpisode(torrent, query)
                let category = torrent.Release.Type?.Value
                let mainTitle = WebUtility.HtmlDecode(torrent.Release.Name.Main ?? string.Empty).Trim()
                let englishTitle = WebUtility.HtmlDecode(torrent.Release.Name.English ?? torrent.Release.Name.Main ?? string.Empty).Trim()
                let formatLabel = GetFormatLabel(WebUtility.HtmlDecode(torrent.Label ?? string.Empty).Trim(), category)
                let title = BuildTitle(mainTitle, englishTitle, formatLabel)
                let publishDate = torrent.UpdateAt ?? torrent.CreatedAt ?? default
                select new ReleaseInfo
                {
                    Guid = GetGuidLink(torrent.Hash),
                    Link = GetDownloadLink(torrent.Hash),
                    Details = GetReleaseLink(torrent.Release.Alias),
                    Title = title,
                    Category = GetCategory(category),
                    Year = torrent.Release.Year,
                    InfoHash = torrent.Hash,
                    Size = torrent.Size,
                    Seeders = torrent.Seeders,
                    Peers = (torrent.Seeders ?? 0) + (torrent.Leechers ?? 0),
                    Grabs = torrent.Grabs,
                    PublishDate = publishDate,
                    DownloadVolumeFactor = 0,
                    UploadVolumeFactor = 1,
                    Poster = GetPosterLink(torrent.Release.Poster?.Original),
                });

            return releases;
        }

        private static bool MatchesSeasonEpisode(AnilibriaTorrent torrent, TorznabQuery query)
        {
            if (query == null || !query.IsTVSearch || (query.Season is not > 0 && string.IsNullOrWhiteSpace(query.Episode)))
                return true;

            if (string.Equals(torrent.Release.Type?.Value, "MOVIE", StringComparison.OrdinalIgnoreCase))
                return false;

            var (parsedSeason, parsedEpisodes) = ParseSeasonEpisodes(torrent.Label ?? string.Empty);
            if (string.IsNullOrEmpty(parsedEpisodes))
                return false;

            if (query.Season is > 0)
            {
                if (!int.TryParse(parsedSeason.TrimStart('S'), out var releaseSeason) || releaseSeason != query.Season.Value)
                    return false;
            }

            if (string.IsNullOrWhiteSpace(query.Episode))
                return true;

            if (!int.TryParse(query.Episode.Trim(), out var requestedEpisode))
                return true;

            var episodeMatch = Regex.Match(parsedEpisodes, @"^E(?<start>\d+)(?:-E(?<end>\d+))?$");
            if (!episodeMatch.Success || !int.TryParse(episodeMatch.Groups["start"].Value, out var start))
                return false;

            var end = episodeMatch.Groups["end"].Success
                      && int.TryParse(episodeMatch.Groups["end"].Value, out var parsedEnd)
                ? parsedEnd
                : start;

            return requestedEpisode >= start && requestedEpisode <= end;
        }

        private ICollection<int> GetCategory(string category)
        {
            var mapped = category.IsNotNullOrWhiteSpace() ? MapTrackerCatToNewznab(category) : null;
            return mapped is { Count: > 0 } ? mapped : MapTrackerCatToNewznab("TV");
        }

        private string BuildTitle(string mainTitle, string englishTitle, string formatLabel)
        {
            if (string.IsNullOrWhiteSpace(formatLabel))
                return ConfigData.EnglishTitleOnly.Value ? englishTitle : mainTitle;

            return ConfigData.EnglishTitleOnly.Value ? formatLabel : $"{mainTitle} / {formatLabel}";
        }

        private string GetFormatLabel(string label, string releaseType)
        {
            var suffix = ConfigData.AddRussianToTitle.Value ? " RUS" : string.Empty;
            if (string.Equals(releaseType, "MOVIE", StringComparison.OrdinalIgnoreCase))
                return $"{label}{suffix}";

            var (season, episodes) = ParseSeasonEpisodes(label);
            if (string.IsNullOrEmpty(episodes))
                return $"{label}{suffix}";

            var prefix = $"{(ConfigData.AddSeasonToTitle.Value ? season : string.Empty)}{episodes}";
            return $"{prefix} {label}{suffix}";
        }

        private Uri GetGuidLink(string hash) => new($"{ApiBase}anime/torrents/{hash}");

        private Uri GetReleaseLink(string alias) => new($"{SiteLink}anime/releases/release/{alias ?? string.Empty}");

        private Uri GetPosterLink(string posterSrc) =>
            string.IsNullOrWhiteSpace(posterSrc) ? null : new Uri(new Uri(SiteLink), posterSrc);

        private Uri GetDownloadLink(string hash) => new($"{ApiBase}anime/torrents/{hash}/file");

        public static (string season, string episodes) ParseSeasonEpisodes(string title)
        {
            title ??= string.Empty;
            string seasonPart;
            string episodesPart;
            const string marker = " - AniLiberty.TOP";
            var markerIndex = title.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (markerIndex >= 0)
            {
                seasonPart = title.Substring(0, markerIndex);
                episodesPart = GetLastBracketContent(title.Substring(markerIndex + marker.Length));
            }
            else
            {
                var firstBracket = title.IndexOf('[');
                seasonPart = firstBracket >= 0 ? title.Substring(0, firstBracket) : title;
                episodesPart = firstBracket >= 0 ? GetLastBracketContent(title) : string.Empty;
            }

            seasonPart = Regex.Replace(seasonPart, @"\s*-\s*AniLiberty\.TOP\s*$", "", RegexOptions.IgnoreCase);
            seasonPart = Regex.Replace(seasonPart, @"\(\d{4}\)", "");
            seasonPart = Regex.Replace(seasonPart, @"\b\d{4}\b$", "").Trim();

            return (ParseSeason(seasonPart), ParseEpisodes(episodesPart));
        }

        private static string GetLastBracketContent(string text)
        {
            var lastClose = text.LastIndexOf(']');
            if (lastClose < 0)
                return string.Empty;
            var lastOpen = text.LastIndexOf('[', lastClose);
            return lastOpen >= 0 && lastClose > lastOpen
                ? text.Substring(lastOpen + 1, lastClose - lastOpen - 1)
                : string.Empty;
        }

        private static string ParseSeason(string title)
        {
            var seasonNumber = 0;
            var match = Regex.Match(title,
                @"\b(?:Season|Series|Сезон)\s*(?<number>\d+)\b|\b(?<number>\d+)\s*сезон\b|\bS(?<number>\d+)\b",
                RegexOptions.IgnoreCase);
            if (!match.Success)
                match = Regex.Match(title, @"\b(?<number>\d+)(?:st|nd|rd|th)\b", RegexOptions.IgnoreCase);

            if (match.Success && int.TryParse(match.Groups["number"].Value, out var parsed))
                seasonNumber = parsed;

            if (seasonNumber == 0)
            {
                var wordMatch = Regex.Match(title,
                    @"\b(First|Second|Third|Fourth|Fifth|Sixth|Seventh|Eighth|Ninth|Tenth)\s+Season\b",
                    RegexOptions.IgnoreCase);
                if (wordMatch.Success)
                {
                    var words = new[] { "First", "Second", "Third", "Fourth", "Fifth", "Sixth", "Seventh", "Eighth", "Ninth", "Tenth" };
                    seasonNumber = Array.FindIndex(words, w => w.Equals(wordMatch.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) + 1;
                }
            }

            if (seasonNumber == 0)
            {
                var romanMatch = Regex.Match(title,
                    @"(?-i:(?=[IVXLCDM]+\b)\b(?<roman>M{0,4}(?:CM|CD|D?C{0,3})(?:XC|XL|L?X{0,3})(?:IX|IV|V?I{0,3}))\b)");
                if (romanMatch.Success)
                {
                    var romanNumber = RomanToArabic(romanMatch.Groups["roman"].Value);
                    if (romanNumber > 0 && romanNumber <= 20)
                        seasonNumber = romanNumber;
                }
            }

            if (seasonNumber == 0
                && !Regex.IsMatch(title, @"\b(?:Part|Часть)\s+\d+\b", RegexOptions.IgnoreCase))
            {
                var trailingMatch = Regex.Match(title, @"\b(?<number>\d+)\s*$");
                if (trailingMatch.Success
                    && int.TryParse(trailingMatch.Groups["number"].Value, out var trailing)
                    && trailing > 1 && trailing <= 20)
                    seasonNumber = trailing;
            }

            return seasonNumber > 0 ? $"S{seasonNumber:D2}" : "S01";
        }

        private static string ParseEpisodes(string episodesPart)
        {
            var epMatch = Regex.Match(episodesPart.Trim(),
                @"^(?:(?:SP|OVA|Спешл|Special)[\s(]*)?(?<start>\d+)(?:\s*[-‐‑‒–—―]\s*(?<end>\d+))?\)?$",
                RegexOptions.IgnoreCase);
            if (!epMatch.Success || !int.TryParse(epMatch.Groups["start"].Value, out var start))
                return string.Empty;

            if (epMatch.Groups["end"].Success
                && int.TryParse(epMatch.Groups["end"].Value, out var end)
                && end != start)
                return $"E{start:D2}-E{end:D2}";

            return $"E{start:D2}";
        }

        private static int RomanToArabic(string roman)
        {
            var values = new Dictionary<char, int>
            {
                ['I'] = 1,
                ['V'] = 5,
                ['X'] = 10,
                ['L'] = 50,
                ['C'] = 100,
                ['D'] = 500,
                ['M'] = 1000
            };
            var result = 0;
            roman = roman.ToUpperInvariant();
            for (var i = 0; i < roman.Length; i++)
            {
                var value = values[roman[i]];
                if (i + 1 < roman.Length && values[roman[i + 1]] > value)
                    result -= value;
                else
                    result += value;
            }
            return result;
        }
    }

    public sealed class AnilibriaSearchResult
    {
        public long? Id { get; set; }
        public AnilibriaTorrentReleaseType Type { get; set; }
        public AnilibriaTorrentReleaseName Name { get; set; }
        public string Alias { get; set; }
    }

    public sealed class AnilibriaTorrent
    {
        public AnilibriaTorrentRelease Release { get; set; }
        public string Label { get; set; }
        public string Hash { get; set; }
        public long? Size { get; set; }
        public long? Seeders { get; set; }
        public long? Leechers { get; set; }

        [JsonProperty("completed_times")]
        public long? Grabs { get; set; }

        [JsonProperty("created_at")]
        public DateTime? CreatedAt { get; set; }

        [JsonProperty("updated_at")]
        public DateTime? UpdateAt { get; set; }
    }

    public sealed class AnilibriaTorrentRelease
    {
        public long? Id { get; set; }
        public AnilibriaTorrentReleaseType Type { get; set; }
        public AnilibriaTorrentReleaseName Name { get; set; }
        public string Alias { get; set; }
        public int? Year { get; set; }
        public AnilibriaTorrentReleasePoster Poster { get; set; }
    }

    public sealed class AnilibriaTorrentReleaseType
    {
        public string Value { get; set; }
    }

    public sealed class AnilibriaTorrentReleaseName
    {
        public string Main { get; set; }
        public string English { get; set; }
        public string Alternative { get; set; }
    }

    public sealed class AnilibriaTorrentReleasePoster
    {
        [JsonProperty("src")]
        public string Original { get; set; }
    }
}
