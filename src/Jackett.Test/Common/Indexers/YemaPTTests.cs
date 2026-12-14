using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Jackett.Common.Exceptions;
using Jackett.Common.Indexers.Definitions;
using Jackett.Common.Models;
using Jackett.Common.Utils.Clients;
using Jackett.Test.TestHelpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;
using NUnit.Framework;

namespace Jackett.Test.Common.Indexers
{
    [TestFixture]
    public class YemaPTTests
    {
        private sealed class Client : TestWebClient
        {
            public readonly List<WebRequest> Requests = new List<WebRequest>();
            public readonly Queue<string> Responses = new Queue<string>();
            public System.Net.HttpStatusCode Status = System.Net.HttpStatusCode.OK;

            public override Task<WebResult> GetResultAsync(WebRequest request)
            {
                Requests.Add(request);
                var result = new WebResult
                {
                    Request = request,
                    Status = Status,
                    ContentBytes = Encoding.UTF8.GetBytes(Responses.Dequeue())
                };
                result.Headers["retry-after"] = new[] { "60" };
                return Task.FromResult(result);
            }
        }

        private sealed class TestIndexer : YemaPT
        {
            public TestIndexer(Client client)
                : base(null, client, LogManager.GetCurrentClassLogger(), null, new TestCacheService()) { }

            public override void SaveConfig() { }
        }

        private static YemaPT Create(Client client, bool free = false)
        {
            var indexer = new TestIndexer(client);
            indexer.LoadValuesFromJson(JArray.FromObject(new[]
            {
                new { id = "apikey", value = "test-key" },
                new { id = "searchfreeleechonly", value = free.ToString() }
            }));
            return indexer;
        }

        private const string Caps = @"<caps><limits max='100' default='50'/><searching>
            <search available='yes' supportedParams='q,tag'/>
            <movie-search available='yes' supportedParams='q,imdbid,tmdbid,year,tag'/>
            <tv-search available='yes' supportedParams='q,season,imdbid,tmdbid,year,tag'/>
            <audio-search available='yes' supportedParams='q,tag'/>
            <book-search available='yes' supportedParams='q,tag'/></searching>
            <categories><category id='2000' name='Movies'><subcat id='2045' name='Movies/UHD'/></category>
            <category id='5000' name='TV'/><category id='100099' name='Local'/></categories>
            <tags><tag name='freeleech'/></tags></caps>";

        private static string Rss(string items) =>
            $"<rss xmlns:torznab='http://torznab.com/schemas/2015/feed'><channel>{items}</channel></rss>";

        private static string Item(int id, string factor = "0") => $@"<item>
            <title>Example &amp; {id}</title><description>说明</description>
            <pubDate>Fri, 02 Jan 2026 08:00:00 +0800</pubDate><size>5000000000</size>
            <link>https://example.invalid/download?token=temporary</link>
            <category>2000</category><category>2045</category>
            <torznab:attr name='category' value='2045'/><torznab:attr name='category' value='100099'/>
            <torznab:attr name='torrentid' value='{id}'/><torznab:attr name='imdbid' value='tt0012345'/>
            <torznab:attr name='tmdbid' value='456'/><torznab:attr name='year' value='2020'/>
            <torznab:attr name='seeders' value='5'/><torznab:attr name='peers' value='8'/>
            <torznab:attr name='grabs' value='9'/><torznab:attr name='files' value='3'/>
            <torznab:attr name='downloadvolumefactor' value='{factor}'/>
            <torznab:attr name='uploadvolumefactor' value='2'/></item>";

        private static string Success(object data) => JsonConvert.SerializeObject(new { success = true, data });

        [Test]
        public async Task ConfigurationValidatesBothApisAndEscapesTheKeyOnce()
        {
            var client = new Client();
            client.Responses.Enqueue(Success(new { id = 1 }));
            client.Responses.Enqueue(Caps);
            var indexer = new TestIndexer(client);
            await indexer.ApplyConfiguration(JArray.FromObject(new[] { new { id = "apikey", value = "a+/=" } }));
            indexer.IsConfigured.Should().BeTrue();
            client.Requests[0].Url.Should().EndWith("/openApi/user/fetchBasicInfo.json");
            client.Requests[0].Headers["Authorization"].Should().Be("a+/=");
            client.Requests[1].Url.Should().EndWith("apikey=a%2B%2F%3D&t=caps");
        }

        [TestCase("torznab")]
        [TestCase("openapi")]
        public void RedactsSignedCredentialsInResponses(string purpose)
        {
            var signature = new string('a', 43);
            var token = $"2.{purpose}.1.2.3.4.5.6.{signature}";
            var message = Success(token) + $" <link>https://example.org/?token={token}</link>";
            Jackett.Common.Utils.Logging.CleanseLogMessage.Cleanse(message).Should().NotContain(signature);
        }

        [Test]
        public async Task ReadsCapsAndUsesServerFilteringAndPaging()
        {
            var client = new Client();
            client.Responses.Enqueue(Caps);
            client.Responses.Enqueue(Rss(Item(7) + Item(8, "0.5") + Item(9)));
            var indexer = Create(client, true);
            var result = await indexer.ResultsForQuery(new TorznabQuery
            {
                QueryType = "movie",
                SearchTerm = "中文 +",
                ImdbID = "tt0012345",
                TmdbID = 456,
                Year = 2020,
                Categories = new[] { 2045, 100099 },
                Limit = 500,
                Offset = 123
            }, false);
            client.Requests.Should().HaveCount(2);
            client.Requests.First().Url.Should().EndWith("apikey=test-key&t=caps");
            var search = client.Requests.Last();
            search.Type.Should().Be(RequestType.GET);
            (search.Headers?.ContainsKey("Authorization") ?? false).Should().BeFalse();
            var args = System.Web.HttpUtility.ParseQueryString(new Uri(search.Url).Query);
            args["t"].Should().Be("movie");
            args["q"].Should().Be("中文 +");
            args["imdbid"].Should().Be("tt0012345");
            args["tmdbid"].Should().Be("456");
            args["year"].Should().Be("2020");
            args["cat"].Should().Be("2045,100099");
            args["tag"].Should().Be("freeleech");
            args["limit"].Should().Be("100");
            args["offset"].Should().Be("123");
            result.Releases.Should().HaveCount(2);
            var release = result.Releases.First();
            release.Title.Should().Be("Example & 7");
            release.Category.Should().Equal(2000, 2045, 100099);
            release.Imdb.Should().Be(12345);
            release.TMDb.Should().Be(456);
            release.Year.Should().Be(2020);
            release.Seeders.Should().Be(5);
            release.Peers.Should().Be(8);
            release.Files.Should().Be(3);
            release.Grabs.Should().Be(9);
            release.DownloadVolumeFactor.Should().Be(0);
            release.UploadVolumeFactor.Should().Be(2);
            release.PublishDate.ToUniversalTime().Should().Be(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            release.Size.Should().Be(5000000000L);
            release.Guid.Should().Be(release.Link);
            release.Link.Query.Should().Be("?id=7");
        }

        [Test]
        public async Task SendsSeasonZeroAndReusesCapabilitiesWithoutAdvertisingEpisodes()
        {
            var client = new Client();
            client.Responses.Enqueue(Caps);
            client.Responses.Enqueue(Rss(""));
            client.Responses.Enqueue(Rss(""));
            var indexer = Create(client);
            await indexer.ResultsForQuery(new TorznabQuery { QueryType = "tvsearch", Season = 0, SearchTerm = "Example" }, false);
            client.Requests.Last().Url.Should().Contain("t=tvsearch").And.Contain("season=0").And.Contain("q=Example&").And.Contain("limit=50");
            indexer.TorznabCaps.TvSearchParams.Should().Contain(TvSearchParam.Season).And.NotContain(TvSearchParam.Ep);
            await indexer.ResultsForQuery(new TorznabQuery { QueryType = "tvsearch", Episode = "1" }, false);
            await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search", Offset = 50 }, false);
            client.Requests.Should().HaveCount(3);
        }

        [Test]
        public async Task FallsBackToLocalCommentsOnlyAndSkipsMalformedItems()
        {
            var client = new Client();
            client.Responses.Enqueue(Caps);
            var legacy = Item(7, "0.5").Replace("<torznab:attr name='torrentid' value='7'/>",
                "<comments>https://www.yemapt.org/#/torrent/detail/7</comments>");
            client.Responses.Enqueue(Rss(legacy + legacy.Replace("www.yemapt.org", "example.invalid") + Item(0) + "<item/>"));
            var result = await Create(client).ResultsForQuery(new TorznabQuery { QueryType = "search" }, false);
            result.Releases.Single().DownloadVolumeFactor.Should().Be(0.5);
        }

        [Test]
        public void FreeOnlyRequiresAdvertisedTag()
        {
            var client = new Client();
            client.Responses.Enqueue(Caps.Replace("freeleech", "internal"));
            Assert.CatchAsync<Exception>(() => Create(client, true).ResultsForQuery(new TorznabQuery { QueryType = "search" }, false))
                .Message.Should().Contain("freeleech");
            client.Requests.Should().HaveCount(1);
        }

        [TestCase("<error code='100' description='secret'/>", "100")]
        [TestCase("<!DOCTYPE caps><caps/>", "XML")]
        [TestCase("{\"success\":false,\"errorCode\":403}", "403")]
        public void RejectsErrorsAndUnsafeXml(string response, string expected)
        {
            var client = new Client();
            client.Responses.Enqueue(response);
            Assert.CatchAsync<Exception>(() => Create(client).ResultsForQuery(new TorznabQuery { QueryType = "search" }, false))
                .Message.Should().Contain(expected).And.NotContain("secret").And.NotContain("test-key");
        }

        [Test]
        public async Task CachedReleaseGetsFreshEscapedKeyForEachDownload()
        {
            var client = new Client();
            var indexer = Create(client);
            client.Responses.Enqueue(Caps);
            client.Responses.Enqueue(Rss(Item(42)));
            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search" }, false);
            var link = result.Releases.Single().Link;
            foreach (var suffix in new[] { "A", "B" })
            {
                client.Responses.Enqueue(Success(suffix + "+/="));
                client.Responses.Enqueue("d4:infodee");
                await indexer.Download(link);
                var post = client.Requests[client.Requests.Count - 2];
                post.Url.Should().Be("https://www.yemapt.org/openApi/torrent/generateDownloadKey.json?id=42");
                post.Headers["Authorization"].Should().Be("test-key");
                var get = client.Requests.Last();
                get.Url.Should().Be($"https://www.yemapt.org/api/torrent/download1?token={suffix}%2B%2F%3D");
                (get.Headers?.ContainsKey("Authorization") ?? false).Should().BeFalse();
            }
        }

        [Test]
        public void RejectsBusinessErrorDespiteSuccessfulHttpStatus()
        {
            var client = new Client();
            client.Responses.Enqueue("{\"success\":false,\"errorCode\":403}");
            Assert.CatchAsync<Exception>(() => Create(client).ApplyConfiguration(null)).Message.Should().Contain("403");
        }

        [Test]
        public void RejectsMissingKeyBeforeSendingRequests()
        {
            var client = new Client();
            var indexer = new TestIndexer(client);
            Assert.CatchAsync<Exception>(() => indexer.ApplyConfiguration(null)).Message.Should().Contain("Missing");
            client.Requests.Should().BeEmpty();
        }

        [Test]
        public void TorznabRateLimitPreservesRetryAfter()
        {
            var client = new Client { Status = (System.Net.HttpStatusCode)429 };
            client.Responses.Enqueue("<error code='500'/>");
            Assert.ThrowsAsync<TooManyRequestsException>(() => Create(client).ResultsForQuery(new TorznabQuery { QueryType = "search" }, false))
                .RetryAfter.Should().Be(TimeSpan.FromMinutes(1));
        }

        [Test]
        public void ReportsRetryAfter()
        {
            var client = new Client { Status = (System.Net.HttpStatusCode)429 };
            client.Responses.Enqueue("");
            Assert.ThrowsAsync<TooManyRequestsException>(() => Create(client).ApplyConfiguration(null))
                .RetryAfter.Should().Be(TimeSpan.FromMinutes(1));
        }
    }
}
