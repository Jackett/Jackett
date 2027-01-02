using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Jackett.Common.Models;
using Jackett.Common.Models.IndexerConfig;
using Jackett.Common.Services.Interfaces;
using Jackett.Common.Utils;
using Jackett.Common.Utils.Clients;
using Newtonsoft.Json.Linq;
using NLog;
using static Jackett.Common.Models.IndexerConfig.ConfigurationData;
using WebClient = Jackett.Common.Utils.Clients.WebClient;

namespace Jackett.Common.Indexers.Definitions
{
    [ExcludeFromCodeCoverage]
    public class TorrentSyndikat : IndexerBase
    {
        public override string Id => "torrentsyndikat";
        public override string Name => "Torrent-Syndikat";
        public override string Description => "Torrent-Syndikat is a GERMAN Private general tracker";
        public override string SiteLink { get; protected set; } = "https://torrent-syndikat.org/";
        public override string Language => "de-DE";
        public override string Type => "private";

        public override TorznabCapabilities TorznabCaps => SetCapabilities();

        private string ApiBase => SiteLink + "api_9djWe8Tb2NE3p6opyqnh/v2";

        // Jackett targets ~100 results, API returns a fixed maximum of 30 items per page
        private const int MaxPages = 4;

        // `cat` search parameter values with their `subCat` enum values
        private static readonly Dictionary<string, string[]> _CatSubCats = new Dictionary<string, string[]>
        {
            { "apps", new[] { "awindows", "alinux", "amacos" } },
            { "games", new[] { "gwindows", "glinux", "gmacos", "playstation", "nintendo", "xbox" } },
            { "video", new[] { "movie", "series", "sports", "vmusic" } },
            { "audio", new[] { "amusic", "audiobook", "podcast" } },
            { "ebook", new[] { "novel", "nfiction", "comic", "npaper", "magazine" } },
            { "misc", new[] { "misc", "grabbel" } }
        };

        private static readonly Dictionary<string, string> _ReleaseTypeValues = new Dictionary<string, string>
        {
            { "P2P", "p2p" },
            { "Scene", "scene" },
            { "O-Scene", "oscene" }
        };

        private static readonly Dictionary<string, string> _JsonHeaders = new Dictionary<string, string>
        {
            { "Accept", "application/json" }
        };

        private bool ProductsOnly => ((BoolConfigurationItem)configData.GetDynamic("productsOnly")).Value;
        private string[] ReleaseType => ((MultiSelectConfigurationItem)configData.GetDynamic("releaseType")).Values;

        private string MetaApiKey => string.IsNullOrWhiteSpace(ConfigData.MetaApiKey.Value) ? ConfigData.ApiKey.Value : ConfigData.MetaApiKey.Value;

        private ConfigurationDataAPIKeyAndMetaKey ConfigData
        {
            get => (ConfigurationDataAPIKeyAndMetaKey)configData;
            set => configData = value;
        }

        public TorrentSyndikat(IIndexerConfigurationService configService, WebClient w, Logger l,
            IProtectionService ps, ICacheService cs)
            : base(configService: configService,
                   client: w,
                   logger: l,
                   p: ps,
                   cacheService: cs,
                   configData: new ConfigurationDataAPIKeyAndMetaKey())
        {
            // TorrentSyndikat requires all API clients to send a user agent that identifies the application and its version
            webclient.EmulateBrowser = false;

            ConfigData.AddDynamic("keyInfo", new DisplayInfoConfigurationItem(String.Empty, "Generate a new v2 key <a href=\"https://torrent-syndikat.org/profile/api/keys.php\" target=_blank>here</a>. The Meta API Key is optional and only used for torrent downloads; if not given, the main API key is used."));
            ConfigData.AddDynamic("productsOnly", new BoolConfigurationItem("Products only"));
            ConfigData.AddDynamic("productsOnlyInfo", new DisplayInfoConfigurationItem(String.Empty, "Limit search to torrents linked to a product."));
            ConfigData.AddDynamic("releaseType", new MultiSelectConfigurationItem("Release Type", new Dictionary<string, string>()
            {
                    { "P2P", "P2P"},
                    { "Scene", "Scene"},
                    { "O-Scene", "O-Scene"}
            })
            {
                Values = new[] { "P2P", "Scene", "O-Scene" }
            });
            ConfigData.AddDynamic("releaseTypeInfo", new DisplayInfoConfigurationItem(String.Empty, "Limit search to specific release types."));
        }

        private TorznabCapabilities SetCapabilities()
        {
            var caps = new TorznabCapabilities
            {
                TvSearchParams = new List<TvSearchParam>
                {
                    TvSearchParam.Q, TvSearchParam.Season, TvSearchParam.Ep
                },
                MovieSearchParams = new List<MovieSearchParam>
                {
                    MovieSearchParam.Q, MovieSearchParam.ImdbId
                },
                MusicSearchParams = new List<MusicSearchParam>
                {
                    MusicSearchParam.Q
                },
                BookSearchParams = new List<BookSearchParam>
                {
                    BookSearchParam.Q
                }
            };

            caps.Categories.AddCategoryMapping("awindows", TorznabCatType.PC, "Apps / Windows");
            caps.Categories.AddCategoryMapping("alinux", TorznabCatType.PC, "Apps / Linux");
            caps.Categories.AddCategoryMapping("amacos", TorznabCatType.PCMac, "Apps / MacOS");

            caps.Categories.AddCategoryMapping("gwindows", TorznabCatType.PCGames, "Spiele / Windows");
            caps.Categories.AddCategoryMapping("gmacos", TorznabCatType.PCGames, "Spiele / MacOS");
            caps.Categories.AddCategoryMapping("glinux", TorznabCatType.PCGames, "Spiele / Linux");
            caps.Categories.AddCategoryMapping("playstation", TorznabCatType.ConsoleOther, "Spiele / Playstation");
            caps.Categories.AddCategoryMapping("nintendo", TorznabCatType.ConsoleOther, "Spiele / Nintendo");
            caps.Categories.AddCategoryMapping("xbox", TorznabCatType.ConsoleOther, "Spiele / XBOX");

            caps.Categories.AddCategoryMapping("movie", TorznabCatType.Movies, "Filme");
            caps.Categories.AddCategoryMapping("series", TorznabCatType.TV, "Serien");
            caps.Categories.AddCategoryMapping("sports", TorznabCatType.TVSport, "Sport");

            caps.Categories.AddCategoryMapping("amusic", TorznabCatType.AudioOther, "Audio / Musik");
            caps.Categories.AddCategoryMapping("audiobook", TorznabCatType.AudioAudiobook, "Audio / Hörbücher");
            caps.Categories.AddCategoryMapping("podcast", TorznabCatType.AudioOther, "Audio / Podcasts");
            caps.Categories.AddCategoryMapping("vmusic", TorznabCatType.AudioVideo, "Audio / Musikvideos");

            caps.Categories.AddCategoryMapping("novel", TorznabCatType.Books, "eBooks / Romane");
            caps.Categories.AddCategoryMapping("nfiction", TorznabCatType.Books, "eBooks / Sachbücher");
            caps.Categories.AddCategoryMapping("comic", TorznabCatType.BooksComics, "eBooks / Comics");
            caps.Categories.AddCategoryMapping("npaper", TorznabCatType.BooksMags, "eBooks / Zeitungen");
            caps.Categories.AddCategoryMapping("magazine", TorznabCatType.BooksMags, "eBooks / Magazine");

            caps.Categories.AddCategoryMapping("misc", TorznabCatType.Other, "Misc");
            caps.Categories.AddCategoryMapping("grabbel", TorznabCatType.Other, "Misc / Grabbel");

            return caps;
        }

        public override async Task<IndexerConfigurationStatus> ApplyConfiguration(JToken configJson)
        {
            LoadValuesFromJson(configJson);
            var releases = await PerformQuery(new TorznabQuery());

            await ConfigureIfOK(
                string.Empty,
                releases.Any(),
                () => throw new Exception("Could not find any releases"));

            return IndexerConfigurationStatus.Completed;
        }

        protected override async Task<IEnumerable<ReleaseInfo>> PerformQuery(TorznabQuery query)
        {
            var releases = new List<ReleaseInfo>();

            var (requestList, wantedSubCats) = BuildRequests(query);
            var maxResults = query.Limit;

            foreach (var request in requestList)
            {
                var pageId = 0;
                while (maxResults <= 0 || releases.Count < maxResults)
                {
                    var parameters = request.BaseParameters.ToList();
                    if (pageId > 0)
                        parameters.Add(new KeyValuePair<string, string>("pageId", pageId.ToString()));

                    var searchUrl = ApiBase + request.Path + "?" + BuildQueryString(parameters);
                    var response = await RequestWithCookiesAsync(searchUrl, string.Empty, RequestType.GET, headers: _JsonHeaders);

                    try
                    {
                        CheckResponseStatus(response);

                        var jsonContent = JObject.Parse(response.ContentString);

                        foreach (var row in jsonContent.Value<JArray>("data"))
                        {
                            var release = ParseRelease(row);
                            if (release == null)
                                continue;
                            if (ProductsOnly && !HasProduct(row))
                                continue;
                            if (wantedSubCats != null && !wantedSubCats.Contains(row.Value<string>("subCat")))
                                continue;

                            releases.Add(release);

                            if (maxResults > 0 && releases.Count >= maxResults)
                                break;
                        }

                        pageId = jsonContent.Value<int?>("nextPageId") ?? 0;
                        if (pageId <= 0 || ++request.PageCount > MaxPages)
                            break;
                    }
                    catch (Exception ex)
                    {
                        OnParseError(response.ContentString, ex);
                    }
                }
            }

            return releases;
        }

        private (IReadOnlyList<Request> Requests, HashSet<string> WantedSubCats) BuildRequests(TorznabQuery query)
        {
            var requests = new List<Request>();
            HashSet<string> wantedSubCats = null;

            foreach (var releaseType in ReleaseType.Where(r => _ReleaseTypeValues.ContainsKey(r)))
            {
                var searchParameters = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("apiKey", ConfigData.ApiKey.Value)
                };
                if (releaseType != null)
                    searchParameters.Add(new KeyValuePair<string, string>("releaseType", _ReleaseTypeValues[releaseType]));

                var searchPaths = new List<string>();

                if (query.IsImdbQuery)
                {
                    searchPaths.Add("/torrents/uniqueId.php");
                    searchParameters.Add(new KeyValuePair<string, string>("id", "imdb:" + query.ImdbIDShort));
                }
                else
                {
                    var searchProvider = query.GetQueryString();
                    if (!string.IsNullOrWhiteSpace(searchProvider))
                    {
                        // Suffix the first occurence of `s01` surrounded by whitespace with *
                        // That way we also search for single episodes in a whole season search
                        var regex = new Regex(@"(^|\s)(s\d{2})(\s|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
                        searchParameters.Add(new KeyValuePair<string, string>(
                            "searchTerm", regex.Replace(searchProvider.Trim(), @"$1$2*$3")));
                    }

                    var trackerSubCats = new HashSet<string>(TorznabCaps.Categories.MapTorznabCapsToTrackers(query)
                        .Select(c => c.ToString()));

                    if (trackerSubCats.Any())
                    {
                        wantedSubCats = trackerSubCats;
                        foreach (var cat in _CatSubCats.Where(kv => kv.Value.Any(trackerSubCats.Contains)).Select(kv => kv.Key))
                            searchPaths.Add("/torrents/" + cat + ".php");
                    }
                    else
                    {
                        searchPaths.Add("/torrents/all.php");
                    }
                }

                foreach (var searchPath in searchPaths)
                    requests.Add(new Request
                    {
                        Path = searchPath,
                        BaseParameters = searchParameters
                    });
            }

            return (requests, wantedSubCats);
        }

        private ReleaseInfo ParseRelease(JToken row)
        {
            var id = row.Value<string>("id");
            var details = new Uri(SiteLink + "details.php?id=" + id);
            var seeders = row.Value<int>("seeders");

            var release = new ReleaseInfo
            {
                MinimumRatio = 1,
                MinimumSeedTime = 96 * 60 * 60,
                DownloadVolumeFactor = 1,
                UploadVolumeFactor = 1,
                Guid = details,
                Details = details,
                Link = new Uri(ApiBase + "/torrents/download.php?id=" + id),
                Title = row.Value<string>("name"),
                Category = MapTrackerCatToNewznab(row.Value<string>("subCat")),
                PublishDate = DateTimeUtil.UnixTimestampToDateTime(row.Value<long>("added")),
                Size = row.Value<long>("size"),
                Files = row.Value<int>("files"),
                Seeders = seeders,
                Peers = seeders,
                Grabs = row.Value<int>("downloads")
            };

            // `isForeign` releases contain no German audio or text, they map to the foreign Torznab categories
            if (row.Value<int>("isForeign") == 1)
            {
                release.Category = release.Category
                    .Concat(MapForeignCategory(row.Value<string>("subCat")))
                    .Distinct()
                    .ToList();
            }

            var product = row["product"] as JObject;
            if (product != null && product.Type == JTokenType.Object)
            {
                release.Imdb = product.Value<long?>("imdbId");
                release.TVDBId = product.Value<long?>("tvdbId");
                release.TMDb = product.Value<long?>("tmdbId");
                release.TVMazeId = product.Value<long?>("tvmazeId");
            }

            var descriptions = new List<string>();
            var title = product?.Value<string>("title");
            var titleOrigin = product?.Value<string>("titleOrigin");
            var year = product?.Value<int?>("year");
            var pid = product?.Value<int?>("pid");
            var grpname = row.Value<string>("grpname");
            var releaseType = row.Value<string>("releaseType");
            var tags = row["tags"] as JArray;
            var genres = product?["genres"] as JArray;

            if (!string.IsNullOrWhiteSpace(title))
                descriptions.Add("Title: " + title);
            if (!string.IsNullOrWhiteSpace(titleOrigin))
                descriptions.Add("Original Title: " + titleOrigin);
            if (year > 0)
                descriptions.Add("Year: " + year);
            if (pid > 0)
                descriptions.Add("Product-Link: " + SiteLink + "product.php?pid=" + pid);
            if (genres != null && genres.Any())
                descriptions.Add("Genres: " + string.Join(", ", genres.Select(g => g.Value<string>("name"))));
            if (tags != null && tags.Any())
                descriptions.Add("Tags: " + string.Join(", ", tags));
            if (!string.IsNullOrWhiteSpace(releaseType))
                descriptions.Add("Release Type: " + releaseType);
            if (!string.IsNullOrWhiteSpace(grpname))
                descriptions.Add("Group: " + grpname);

            if (descriptions.Any())
                release.Description = string.Join("<br />\n", descriptions);

            return release;
        }

        private static IEnumerable<int> MapForeignCategory(string subCat) => subCat switch
        {
            "movie" => new[] { TorznabCatType.MoviesForeign.ID },
            "series" => new[] { TorznabCatType.TVForeign.ID },
            "novel" or "nfiction" or "comic" or "npaper" or "magazine" => new[] { TorznabCatType.BooksForeign.ID },
            _ => Array.Empty<int>()
        };

        private bool HasProduct(JToken row) => row["product"] is JObject;

        public override async Task<byte[]> Download(Uri link)
        {
            var response = await RequestWithCookiesAsync(
                link + (link.ToString().Contains("?") ? "&" : "?") + "apiKey=" + MetaApiKey,
                string.Empty, RequestType.GET, headers: _JsonHeaders);
            CheckResponseStatus(response);
            return response.ContentBytes;
        }

        private static string BuildQueryString(IEnumerable<KeyValuePair<string, string>> parameters) =>
            string.Join("&", parameters.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));

        private class Request
        {
            public string Path { get; set; }
            public IReadOnlyList<KeyValuePair<string, string>> BaseParameters { get; set; }
            public int PageCount { get; set; }
        }

        private static void CheckResponseStatus(WebResult response)
        {
            switch (response.Status)
            {
                case HttpStatusCode.OK:
                    return;
                case HttpStatusCode.BadRequest:
                    throw CreateResponseException(response, "Unknown or missing parameters");
                case HttpStatusCode.Unauthorized:
                    throw CreateResponseException(response, "Authentication failed");
                case HttpStatusCode.Forbidden:
                    throw CreateResponseException(response, "Missing permissions");
                case (HttpStatusCode)429:
                    throw CreateResponseException(response, "Rate limit reached");
                case HttpStatusCode.InternalServerError:
                    throw CreateResponseException(response, "Internal server error");
                default:
                    throw CreateResponseException(response, "Unexpected response status code " + response.Status);
            }
        }

        private static Exception CreateResponseException(WebResult response, string reason)
        {
            string msg = null;
            try
            {
                msg = JObject.Parse(response.ContentString).Value<string>("msg");
            }
            catch
            {
                // non-JSON error pages have no msg
            }
            return new Exception(string.IsNullOrWhiteSpace(msg) ? reason : reason + ": " + msg);
        }
    }
}
