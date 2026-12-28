using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Jackett.Common.Indexers.Definitions;
using Jackett.Common.Models;
using Jackett.Common.Utils;
using Jackett.Common.Utils.Clients;
using Jackett.Test.TestHelpers;
using Newtonsoft.Json.Linq;
using NLog;
using NUnit.Framework;
using WebRequest = Jackett.Common.Utils.Clients.WebRequest;

namespace Jackett.Test.Common.Indexers
{
    [TestFixture]
    public class TorrentSyndikatTests
    {

        private static TorrentSyndikat CreateIndexer(TestWebClient webClient, bool productsOnly = false)
        {
            var indexer = new TorrentSyndikat(null, webClient, LogManager.GetCurrentClassLogger(), null, new TestCacheService());
            var config = new JArray
            {
                new JObject { ["id"] = "apikey", ["value"] = "testkey" },
                new JObject { ["id"] = "productsonly", ["value"] = productsOnly },
                new JObject { ["id"] = "releasetype", ["values"] = new JArray { "P2P", "Scene", "O-Scene" } }
            };
            indexer.LoadValuesFromJson(config);
            return indexer;
        }

        private static void RegisterAllSearch(TestWebClient webClient, string path, string responseFileName, string additionalParameters = null)
        {
            var baseQuery = "apiKey=testkey&releaseType=";
            var parameters = additionalParameters == null ? string.Empty : "&" + additionalParameters;
            webClient.RegisterRequestCallback(
                "https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2" + path + "?" + baseQuery + "p2p" + parameters,
                responseFileName);
            webClient.RegisterRequestCallback(
                "https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2" + path + "?" + baseQuery + "scene" + parameters,
                responseFileName);
            webClient.RegisterRequestCallback(
                "https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2" + path + "?" + baseQuery + "oscene" + parameters,
                responseFileName);
        }

        [Test]
        public async Task TestSearchAsync()
        {
            var webClient = new TestWebClient();
            RegisterAllSearch(webClient, "/torrents/all.php", "TorrentSyndikat/all-response.json", "searchTerm=Spartacus");
            var indexer = CreateIndexer(webClient);

            var result = await indexer.ResultsForQuery(
                new TorznabQuery { QueryType = "search", SearchTerm = "Spartacus" }, false);

            var releases = result.Releases.ToList();
            releases.Should().HaveCount(3); // duplicate Guids from the 3 release type requests are deduplicated

            var release = releases.First(r => r.Title.Contains("Spartacus"));
            release.Guid.ToString().Should().Be("https://torrent-syndikat.org/details.php?id=68755");
            release.Link.ToString().Should().Be("https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2/torrents/download.php?id=68755");
            release.Size.Should().Be(4404019200);
            release.Files.Should().Be(1);
            release.Seeders.Should().Be(12);
            release.Peers.Should().Be(12);
            release.Grabs.Should().Be(42);
            release.Imdb.Should().Be(29921437);
            release.TMDb.Should().Be(240459);
            release.TVDBId.Should().Be(465189);
            release.TVMazeId.Should().Be(72619);
            release.PublishDate.Should().Be(DateTimeUtil.UnixTimestampToDateTime(1767437380));
            release.Category.Should().Contain(5000); // TV
            release.Description.Should().Contain("Title: Spartacus: House of Ashur");
            release.Description.Should().Contain("Original Title: Spartacus: House of Ashur");
            release.Description.Should().Contain("Year: 2025");
            release.Description.Should().Contain("Product-Link: https://torrent-syndikat.org/product.php?pid=68755");
            release.Description.Should().Contain("Genres: Action, Mystery");
            release.Description.Should().Contain("Tags: 1080p, web, avc, sdr");
            release.Description.Should().Contain("Release Type: p2p");
            release.Description.Should().Contain("Group: ZeroTwo");
        }

        [Test]
        public async Task TestForeignReleasesMapToForeignCategoriesAsync()
        {
            var webClient = new TestWebClient();
            RegisterAllSearch(webClient, "/torrents/all.php", "TorrentSyndikat/all-response.json");
            var indexer = CreateIndexer(webClient);

            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search" }, false);

            var foreign = result.Releases.First(r => r.Title.Contains("Annihilation"));
            foreign.Category.Should().Contain(2010); // Movies/Foreign

            var german = result.Releases.First(r => r.Title.Contains("Spartacus"));
            german.Category.Should().Contain(5000);
            german.Category.Should().NotContain(5020);
        }

        [Test]
        public async Task TestCategorySearchFiltersSubCatsClientSideAsync()
        {
            var webClient = new TestWebClient();
            RegisterAllSearch(webClient, "/torrents/video.php", "TorrentSyndikat/video-response.json");
            var indexer = CreateIndexer(webClient);

            var result = await indexer.ResultsForQuery(
                new TorznabQuery { QueryType = "tvsearch", Categories = new[] { 5000 } }, false);

            var releases = result.Releases.ToList();
            releases.Should().NotBeEmpty();
            releases.Should().OnlyContain(r => r.Title.Contains("Spartacus"));
        }

        [Test]
        public async Task TestImdbSearchUsesUniqueIdEndpointAsync()
        {
            var webClient = new TestWebClient();
            RegisterAllSearch(
                webClient,
                "/torrents/uniqueId.php",
                "TorrentSyndikat/video-response.json",
                "id=imdb%3A29921437");
            var indexer = CreateIndexer(webClient);

            var result = await indexer.ResultsForQuery(
                new TorznabQuery { QueryType = "movie", ImdbID = "tt29921437" }, false);

            var releases = result.Releases.ToList();
            releases.Should().HaveCount(2); // 2 rows, deduplicated across release type requests
            releases.Select(r => r.Imdb).Should().BeEquivalentTo(new long?[] { 29921437, null });
        }

        [Test]
        public async Task TestProductsOnlyFilterAsync()
        {
            var webClient = new TestWebClient();
            RegisterAllSearch(webClient, "/torrents/all.php", "TorrentSyndikat/all-response.json");
            var indexer = CreateIndexer(webClient, productsOnly: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search" }, false);

            var releases = result.Releases.ToList();
            releases.Should().HaveCount(1); // deduplicated, products only
            releases.Should().OnlyContain(r => r.Title.Contains("Spartacus"));
        }

        [Test]
        public async Task TestDownloadAsync()
        {
            var webClient = new TestWebClient();
            webClient.RegisterRequestCallback(
                "https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2/torrents/download.php?id=68755&apiKey=testkey",
                "TorrentSyndikat/all-response.json");
            var indexer = CreateIndexer(webClient);

            var link = new Uri("https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2/torrents/download.php?id=68755");
            var download = await indexer.Download(link);
            System.Text.Encoding.UTF8.GetString(download).Should().Be(TestUtil.LoadTestFile("TorrentSyndikat/all-response.json"));
        }

        [Test]
        public async Task TestDownloadErrorIncludesApiMessageAsync()
        {
            var webClient = new TestWebClientWithStatus();
            webClient.RegisterRequestCallback(
                "https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2/torrents/download.php?id=68755&apiKey=testkey",
                "TorrentSyndikat/error-with-msg.json",
                HttpStatusCode.Unauthorized);
            var indexer = CreateIndexer(webClient);

            var link = new Uri("https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2/torrents/download.php?id=68755");
            Func<Task> act = () => indexer.Download(link);
            (await act.Should().ThrowAsync<Exception>())
                .WithMessage("Authentication failed: some backend message");
        }

        [Test]
        public async Task TestDownloadErrorWithoutMessageFallsBackToReasonAsync()
        {
            var webClient = new TestWebClientWithStatus();
            webClient.RegisterRequestCallback(
                "https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2/torrents/download.php?id=68755&apiKey=testkey",
                "TorrentSyndikat/error-html.json",
                HttpStatusCode.InternalServerError);
            var indexer = CreateIndexer(webClient);

            var link = new Uri("https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2/torrents/download.php?id=68755");
            Func<Task> act = () => indexer.Download(link);
            (await act.Should().ThrowAsync<Exception>())
                .WithMessage("Internal server error");
        }

        [Test]
        public async Task TestSearchErrorIncludesApiMessageAsync()
        {
            var webClient = new TestWebClientWithStatus();
            foreach (var releaseType in new[] { "p2p", "scene", "oscene" })
            {
                webClient.RegisterRequestCallback(
                    "https://torrent-syndikat.org/api_9djWe8Tb2NE3p6opyqnh/v2/torrents/all.php?apiKey=testkey&releaseType=" + releaseType + "&searchTerm=Spartacus",
                    "TorrentSyndikat/error-with-msg.json",
                    (HttpStatusCode)429);
            }
            var indexer = CreateIndexer(webClient);

            Func<Task> act = () => indexer.ResultsForQuery(
                new TorznabQuery { QueryType = "search", SearchTerm = "Spartacus" }, false);
            (await act.Should().ThrowAsync<Exception>())
                .WithMessage("*Rate limit reached: some backend message*");
        }

        private sealed class TestWebClientWithStatus : TestWebClient
        {
            private readonly Dictionary<string, WebResult> _requestCallbacks = new Dictionary<string, WebResult>();

            public void RegisterRequestCallback(string requestUrl, string responseFileName, HttpStatusCode status)
            {
                _requestCallbacks.Add(requestUrl, new WebResult
                {
                    ContentBytes = Encoding.UTF8.GetBytes(TestUtil.LoadTestFile(responseFileName)),
                    Status = status
                });
            }

            public override Task<WebResult> GetResultAsync(WebRequest request)
            {
                if (_requestCallbacks.TryGetValue(request.Url, out var response))
                {
                    response.Request = request;
                    return Task.FromResult(response);
                }
                return base.GetResultAsync(request);
            }
        }
    }
}
