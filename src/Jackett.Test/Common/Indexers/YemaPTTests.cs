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

        private static YemaPT Create(Client client, bool free = false)
        {
            var indexer = new YemaPT(null, client, LogManager.GetCurrentClassLogger(), null, new TestCacheService());
            indexer.LoadValuesFromJson(JArray.FromObject(new[]
            {
                new { id = "apikey", value = "test-key" },
                new { id = "searchfreeleechonly", value = free.ToString() }
            }));
            return indexer;
        }

        private static object Item(int id, string promotion = "free", string end = "2099-01-01 00:00:00", int categoryId = 4) => new
        {
            id,
            categoryId,
            showName = $"Example {id}",
            listingTime = "2026-01-02 08:00:00",
            fileSize = 5000000000L,
            seedNum = 5,
            leechNum = 3,
            downloadPromotion = promotion,
            downloadPromotionEndTime = end,
            uploadPromotion = "double_upload",
            uploadPromotionEndTime = "2099-01-01T00:00:00Z"
        };

        private static string Success(object data) => JsonConvert.SerializeObject(new { success = true, data });

        [Test]
        public async Task SearchUsesAuthKeyAndMapsActivePromotions()
        {
            var client = new Client();
            client.Responses.Enqueue(Success(new[] { Item(7), Item(8, "free", "2000-01-01 00:00:00") }));
            var result = await Create(client, true).ResultsForQuery(new TorznabQuery
            {
                QueryType = "search",
                SearchTerm = "电影",
                Categories = new[] { 100004 }
            }, false);

            var request = client.Requests.Single();
            request.Type.Should().Be(RequestType.POST);
            request.Url.Should().Be("https://www.yemapt.org/openApi/torrent/fetchOpenTorrentList.json");
            request.Headers["Authorization"].Should().Be("test-key");
            var body = JObject.Parse(request.RawBody);
            body.Value<string>("keyword").Should().Be("电影");
            body.Value<int>("categoryId").Should().Be(4);
            body.Value<string>("downloadPromotionType").Should().Be("free");
            var release = result.Releases.Single();
            release.Category.Should().Contain(2000);
            release.DownloadVolumeFactor.Should().Be(0);
            release.UploadVolumeFactor.Should().Be(2);
            release.PublishDate.ToUniversalTime().Should().Be(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            release.Size.Should().Be(5000000000L);
            release.Peers.Should().Be(8);
            release.Details.AbsoluteUri.Should().Be("https://www.yemapt.org/#/torrent/detail/7");
        }

        [TestCase(0, 2)]
        [TestCase(1, 4)]
        public async Task GroupedSearchPaginatesMatchingCategoriesOnly(int offset, int expectedId)
        {
            var client = new Client();
            client.Responses.Enqueue(Success(new[] { Item(1), Item(2, categoryId: 5), Item(3), Item(4, categoryId: 15) }));
            var result = await Create(client).ResultsForQuery(new TorznabQuery
            {
                QueryType = "tvsearch",
                Categories = new[] { 5000 },
                Offset = offset,
                Limit = 1
            }, false);
            result.Releases.Single().Title.Should().Be($"Example {expectedId}");
        }

        [Test]
        public async Task LatestResultsSpanPageBoundary()
        {
            var client = new Client();
            client.Responses.Enqueue(Success(Enumerable.Range(1, 40).Select(i => Item(i))));
            client.Responses.Enqueue(Success(new[] { Item(41, "half") }));
            var result = await Create(client).ResultsForQuery(new TorznabQuery { QueryType = "search", Offset = 39, Limit = 2 }, false);
            result.Releases.Select(r => r.Title).Should().Equal("Example 40", "Example 41");
            result.Releases.Last().DownloadVolumeFactor.Should().Be(0.5);
            client.Requests.Select(r => (int)JObject.Parse(r.RawBody)["pageParam"]["current"]).Should().Equal(1, 2);
        }

        [Test]
        public async Task CachedReleaseGetsFreshEscapedKeyForEachDownload()
        {
            var client = new Client();
            var indexer = Create(client);
            client.Responses.Enqueue(Success(new[] { Item(42) }));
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
            var indexer = new YemaPT(null, client, LogManager.GetCurrentClassLogger(), null, new TestCacheService());
            Assert.CatchAsync<Exception>(() => indexer.ApplyConfiguration(null)).Message.Should().Contain("Missing");
            client.Requests.Should().BeEmpty();
        }

        [Test]
        public async Task MovieSearchUsesSiteCategoryAndIgnoresExpiredDiscount()
        {
            var client = new Client();
            client.Responses.Enqueue(Success(new[] { Item(8, "half", "2020-01-01T00:00:00Z") }));
            var result = await Create(client).ResultsForQuery(new TorznabQuery
            {
                QueryType = "movie",
                Categories = new[] { 2000 },
                SearchTerm = "Example"
            }, false);

            JObject.Parse(client.Requests.Single().RawBody).Value<int>("categoryId").Should().Be(4);
            result.Releases.Single().DownloadVolumeFactor.Should().Be(1);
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
