using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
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
        public override int PageSize => TorznabCaps.LimitsMax ?? 100;
        public override TorznabCapabilities TorznabCaps { get; protected set; } = InitialCapabilities();
        private ConfigurationDataYemaPT Settings => (ConfigurationDataYemaPT)configData;
        private readonly SemaphoreSlim capsLock = new SemaphoreSlim(1, 1);
        private DateTime refreshAt;
        private bool freeleechAvailable;
        private static readonly XNamespace Torznab = "http://torznab.com/schemas/2015/feed";

        public YemaPT(IIndexerConfigurationService configService, WebClient client, Logger logger, IProtectionService p, ICacheService cs)
            : base(configService, client, logger, new ConfigurationDataYemaPT(), p, cs)
        {
        }

        // No network access during startup. Replace these standard categories on the first query.
        private static TorznabCapabilities InitialCapabilities(bool fallback = true)
        {
            var caps = new TorznabCapabilities
            {
                LimitsDefault = 50,
                LimitsMax = 100,
                TvSearchParams = { TvSearchParam.Q, TvSearchParam.Season, TvSearchParam.ImdbId, TvSearchParam.TmdbId, TvSearchParam.Year },
                MovieSearchParams = { MovieSearchParam.Q, MovieSearchParam.ImdbId, MovieSearchParam.TmdbId, MovieSearchParam.Year },
                MusicSearchParams = { MusicSearchParam.Q },
                BookSearchParams = { BookSearchParam.Q }
            };
            if (!fallback)
                return caps;
            foreach (var cat in new[] { TorznabCatType.Movies, TorznabCatType.Audio, TorznabCatType.PC, TorznabCatType.TV, TorznabCatType.Books, TorznabCatType.Other })
                caps.Categories.AddCategoryMapping(cat.ID, cat.CopyWithoutSubCategories());
            return caps;
        }

        public override async Task<IndexerConfigurationStatus> ApplyConfiguration(JToken configJson)
        {
            LoadValuesFromJson(configJson);
            refreshAt = DateTime.MinValue;
            await PostAsync<JObject>("user/fetchBasicInfo.json");
            await EnsureCapabilities();
            await ConfigureIfOK(string.Empty, true, null);
            return IndexerConfigurationStatus.Completed;
        }

        private string ApiKey => !string.IsNullOrWhiteSpace(Settings.ApiKey.Value)
            ? Settings.ApiKey.Value.Trim() : throw new Exception("Missing YemaPT API Auth Key.");

        private static void CheckResponse(WebResult response)
        {
            if ((int)response.Status == 429)
                throw new TooManyRequestsException("YemaPT request limit reached.", response);
            if (response.HasHttpServerError)
                throw new HttpRequestException($"YemaPT returned HTTP {(int)response.Status}.");
            if (response.HasHttpError || response.IsRedirect)
                throw new Exception($"YemaPT returned HTTP {(int)response.Status}. Check your API Auth Key and request parameters.");
        }

        private static T ReadJson<T>(string content) where T : class
        {
            try
            {
                var result = JsonConvert.DeserializeObject<ApiResult<T>>(content);
                if (result?.Success != true || result.Data == null)
                    throw new Exception($"YemaPT API error {result?.ErrorCode}. Check your API Auth Key and permissions.");
                return result.Data;
            }
            catch (JsonException)
            {
                throw new Exception("Invalid YemaPT JSON response.");
            }
        }

        private async Task<T> PostAsync<T>(string path) where T : class
        {
            var response = await RequestWithCookiesAsync($"{SiteLink}openApi/{path}", method: RequestType.POST,
                headers: new Dictionary<string, string> { { "Authorization", ApiKey }, { "Content-Type", "application/json" } });
            CheckResponse(response);
            return ReadJson<T>(response.ContentString);
        }

        private async Task<XElement> GetTorznab(string type, Dictionary<string, string> parameters = null)
        {
            var url = $"{SiteLink}openApi/torznab/api?apikey={Uri.EscapeDataString(ApiKey)}&t={type}";
            if (parameters != null)
                url += string.Concat(parameters.Select(p => $"&{p.Key}={Uri.EscapeDataString(p.Value)}"));
            var response = await RequestWithCookiesAsync(url);
            var content = response.ContentString?.TrimStart() ?? "";
            var protocolError = ((int)response.Status == 400 || (int)response.Status == 401) &&
                content.StartsWith("<error", StringComparison.Ordinal);
            if (!protocolError)
                CheckResponse(response);
            if (content.StartsWith("{", StringComparison.Ordinal))
            {
                ReadJson<JToken>(content);
                throw new Exception("Expected YemaPT Torznab XML.");
            }

            XElement root;
            try
            {
                using var input = new StringReader(content);
                using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                root = XElement.Load(reader);
            }
            catch (XmlException)
            {
                throw new Exception("Invalid YemaPT Torznab XML.");
            }
            if (root.Name == "error")
            {
                var code = Number((string)root.Attribute("code"));
                if (code == 500)
                    throw new TooManyRequestsException("YemaPT request limit reached.", response);
                throw new Exception($"YemaPT Torznab error {code}. Check your API Auth Key and request parameters.");
            }
            return root;
        }

        private async Task EnsureCapabilities()
        {
            await capsLock.WaitAsync();
            try
            {
                if (DateTime.UtcNow >= refreshAt)
                {
                    try
                    {
                        ReadCapabilities(await GetTorznab("caps"));
                        refreshAt = DateTime.UtcNow.AddDays(1);
                    }
                    catch (HttpRequestException) when (refreshAt != DateTime.MinValue)
                    {
                        // Retain the last successful snapshot during a temporary outage.
                        refreshAt = DateTime.UtcNow.AddMinutes(5);
                    }
                }
                if (Settings.FreeleechOnly.Value && !freeleechAvailable)
                    throw new Exception("YemaPT does not advertise the freeleech tag. Disable 'Search freeleech only' or upgrade the tracker.");
            }
            finally
            {
                capsLock.Release();
            }
        }

        private void ReadCapabilities(XElement root)
        {
            var searching = root.Element("searching");
            string[] Params(string name)
            {
                var node = searching?.Element(name);
                return (string)node?.Attribute("available") == "yes"
                    ? ((string)node.Attribute("supportedParams") ?? "").Split(',') : Array.Empty<string>();
            }
            var caps = InitialCapabilities(fallback: false);
            caps.SearchAvailable = Params("search").Contains("q");
            caps.LimitsMax = (int?)root.Element("limits")?.Attribute("max");
            caps.LimitsDefault = (int?)root.Element("limits")?.Attribute("default");
            if (root.Name != "caps" || !caps.SearchAvailable || !(caps.LimitsDefault > 0 && caps.LimitsMax >= caps.LimitsDefault))
                throw new Exception("Invalid YemaPT Torznab capabilities.");

            var tv = Params("tv-search");
            var movie = Params("movie-search");
            caps.TvSearchParams.RemoveAll(p => !tv.Contains(p.ToString(), StringComparer.OrdinalIgnoreCase));
            caps.MovieSearchParams.RemoveAll(p => !movie.Contains(p.ToString(), StringComparer.OrdinalIgnoreCase));
            if (!Params("audio-search").Contains("q"))
                caps.MusicSearchParams.Clear();
            if (!Params("book-search").Contains("q"))
                caps.BookSearchParams.Clear();
            foreach (var node in root.Element("categories")?.Descendants() ?? Enumerable.Empty<XElement>())
            {
                if ((node.Name == "category" || node.Name == "subcat") && int.TryParse((string)node.Attribute("id"), out var id) && id > 0)
                    caps.Categories.AddCategoryMapping(id, new TorznabCategory(id, (string)node.Attribute("name") ?? id.ToString(CultureInfo.InvariantCulture)));
            }
            if (!caps.Categories.GetTorznabCategoryList().Any())
                throw new Exception("YemaPT returned no Torznab categories.");
            freeleechAvailable = Params("search").Contains("tag") &&
                root.Element("tags")?.Elements("tag").Any(t => (string)t.Attribute("name") == "freeleech") == true;
            TorznabCaps = caps;
        }

        public override async Task<IndexerResult> ResultsForQuery(TorznabQuery query, bool isMetaIndexer)
        {
            if (!string.IsNullOrWhiteSpace(query.Episode) || query.Offset < 0)
                return new IndexerResult(this, Array.Empty<ReleaseInfo>(), 0, false);
            await EnsureCapabilities();
            return await base.ResultsForQuery(query, isMetaIndexer);
        }

        protected override async Task<IEnumerable<ReleaseInfo>> PerformQuery(TorznabQuery query)
        {
            var type = query.IsTVSearch ? "tvsearch" : query.IsMovieSearch ? "movie" :
                query.IsMusicSearch ? "music" : query.IsBookSearch ? "book" : "search";
            var args = new Dictionary<string, string>
            {
                ["extended"] = "1",
                ["limit"] = (query.Limit > 0 ? Math.Min(query.Limit, PageSize) : TorznabCaps.LimitsDefault.Value).ToString(CultureInfo.InvariantCulture),
                ["offset"] = query.Offset.ToString(CultureInfo.InvariantCulture)
            };
            if (!string.IsNullOrWhiteSpace(query.SanitizedSearchTerm))
                args["q"] = query.SanitizedSearchTerm;
            if (query.HasSpecifiedCategories)
                args["cat"] = string.Join(",", query.Categories.Distinct());
            if (query.IsTVSearch && query.Season.HasValue)
                args["season"] = query.Season.Value.ToString(CultureInfo.InvariantCulture);
            if (!query.IsMusicSearch && !query.IsBookSearch)
            {
                if (query.Year > 0)
                    args["year"] = query.Year.Value.ToString(CultureInfo.InvariantCulture);
                if (query.IsImdbQuery)
                    args["imdbid"] = query.ImdbID;
                if (query.TmdbID > 0)
                    args["tmdbid"] = query.TmdbID.Value.ToString(CultureInfo.InvariantCulture);
            }
            if (Settings.FreeleechOnly.Value)
                args["tag"] = "freeleech";

            var rss = await GetTorznab(type, args);
            var channel = rss.Element("channel");
            if (rss.Name != "rss" || channel == null)
                throw new Exception("Invalid YemaPT RSS response.");
            return channel.Elements("item").Select(ToRelease)
                .Where(r => r != null && (!Settings.FreeleechOnly.Value || r.DownloadVolumeFactor == 0)).ToList();
        }

        private static long? Number(string text) =>
            long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : (long?)null;

        private static double Factor(string text) =>
            double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : 1;

        private ReleaseInfo ToRelease(XElement item)
        {
            var attrs = item.Elements(Torznab + "attr").ToLookup(a => (string)a.Attribute("name"), a => (string)a.Attribute("value"));
            string Attr(string name) => attrs[name].FirstOrDefault();
            var id = Number(Attr("torrentid"));
            const string prefix = "#/torrent/detail/";
            if (!id.HasValue && Uri.TryCreate((string)item.Element("comments"), UriKind.Absolute, out var details)
                && details.GetLeftPart(UriPartial.Authority) == new Uri(SiteLink).GetLeftPart(UriPartial.Authority)
                && details.Fragment.StartsWith(prefix, StringComparison.Ordinal))
                id = Number(details.Fragment.Substring(prefix.Length));

            var title = (string)item.Element("title");
            var size = Number((string)item.Element("size") ?? Attr("size"));
            if (!(id > 0) || string.IsNullOrWhiteSpace(title) || !size.HasValue ||
                !DateTimeOffset.TryParse((string)item.Element("pubDate"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return null;

            // Never cache a signed download URL or use a fragment-only URI for deduplication.
            var link = new Uri($"{SiteLink}openApi/torrent/generateDownloadKey.json?id={id}");
            var imdb = Attr("imdb") ?? Attr("imdbid");
            return new ReleaseInfo
            {
                Guid = link,
                Link = link,
                Details = new Uri($"{SiteLink}#/torrent/detail/{id}"),
                Title = title,
                Description = (string)item.Element("description"),
                Category = item.Elements("category").Select(c => c.Value).Concat(attrs["category"])
                    .Select(Number).Where(c => c > 0 && c <= int.MaxValue).Select(c => (int)c.Value).Distinct().ToList(),
                Size = size,
                PublishDate = date.LocalDateTime,
                Seeders = Number(Attr("seeders")),
                Peers = Number(Attr("peers")),
                Grabs = Number(Attr("grabs")),
                Files = Number(Attr("files")),
                InfoHash = Attr("infohash"),
                Imdb = Number(imdb?.StartsWith("tt", StringComparison.OrdinalIgnoreCase) == true ? imdb.Substring(2) : imdb),
                TMDb = Number(Attr("tmdbid")),
                Year = Number(Attr("year")),
                DownloadVolumeFactor = Factor(Attr("downloadvolumefactor")),
                UploadVolumeFactor = Factor(Attr("uploadvolumefactor"))
            };
        }

        public override async Task<byte[]> Download(Uri link)
        {
            if (!long.TryParse(System.Web.HttpUtility.ParseQueryString(link.Query)["id"], out var id) || id <= 0)
                throw new ArgumentException("Missing YemaPT torrent ID.", nameof(link));

            var token = await PostAsync<string>($"torrent/generateDownloadKey.json?id={id}");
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
    }
}
