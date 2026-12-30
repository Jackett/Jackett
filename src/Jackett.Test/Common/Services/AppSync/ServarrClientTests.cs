using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Autofac;
using Jackett.Common.Exceptions;
using Jackett.Common.Models.Config;
using Jackett.Common.Services.AppSync;
using Jackett.Common.Services.Interfaces;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

namespace Jackett.Test.Common.Services.AppSync
{
    [TestFixture]
    public class ServarrClientTests
    {
        private const string AppKey = "app-key";
        private const string JackettKey = "jackett-key";
        private const string OldUrl = "http://old:9117/api/v2.0/indexers/foo/results/torznab/";
        private const string NewUrl = "http://jackett:9117/api/v2.0/indexers/foo/results/torznab/";

        private FakeHandler _handler;
        private IAppSyncClient _client;

        [SetUp]
        public void SetUp()
        {
            _handler = new FakeHandler();
            _client = Client(AppSyncAppType.Sonarr);
        }

        [TestCase(AppSyncAppType.Sonarr, "http://app:8989", "http://app:8989/api/v3/system/status")]
        [TestCase(AppSyncAppType.Radarr, "http://app:7878/", "http://app:7878/api/v3/system/status")]
        [TestCase(AppSyncAppType.Lidarr, "http://app:8686", "http://app:8686/api/v1/system/status")]
        [TestCase(AppSyncAppType.Sonarr, "https://example.com/sonarr/", "https://example.com/sonarr/api/v3/system/status")]
        public async Task TestConnectionUsesTheApiOfTheAppAsync(AppSyncAppType type, string url, string expected)
        {
            _handler.Reply(HttpStatusCode.OK, $"{{\"appName\":\"{type}\"}}");

            await Client(type).TestConnectionAsync(Connection(url));

            var request = _handler.Requests.Single();
            Assert.AreEqual("GET " + expected, request.Line);
            Assert.AreEqual(AppKey, request.ApiKey);
        }

        [TestCase("{\"current\":\"v3\",\"deprecated\":[]}")]
        [TestCase("{\"current\":\"v5\",\"deprecated\":[\"v3\"]}")]
        [TestCase("{}")]
        [TestCase("<html></html>")]
        [TestCase(null)]
        public async Task ChoosesTheApiVersionOnceAsync(string info)
        {
            _handler.ApiInfo = info;
            _handler.Reply(HttpStatusCode.OK, "[]");
            _handler.Reply(HttpStatusCode.OK, "[]");
            var connection = Connection();

            await _client.GetIndexersAsync(connection);
            await _client.GetIndexersAsync(connection);

            Assert.AreEqual("v3", connection.ApiVersion);
            Assert.AreEqual(1, _handler.ApiInfoRequests);
            Assert.IsTrue(_handler.Requests.All(r => r.Line == "GET http://sonarr:8989/api/v3/indexer"));
        }

        [Test]
        public void RejectsUnknownApiVersion()
        {
            _handler.ApiInfo = "{\"current\":\"v6\",\"deprecated\":[\"v5\"]}";

            AssertError("Expected Sonarr with API v3, but the app has API v6. Check the app type and version",
                        () => _client.GetIndexersAsync(Connection()));
            Assert.IsEmpty(_handler.Requests);
        }

        [Test]
        public void TestConnectionRejectsAnotherApp()
        {
            _handler.Reply(HttpStatusCode.OK, "{\"appName\":\"Radarr\"}");

            AssertError("Expected Sonarr, but the app identifies itself as Radarr",
                        () => _client.TestConnectionAsync(Connection()));
        }

        [TestCase(null)]
        [TestCase("sonarr:8989")]
        [TestCase("ftp://sonarr")]
        [TestCase("file:///etc/passwd")]
        public void RejectsInvalidUrl(string url)
        {
            AssertError("The Sonarr URL must start with http:// or https://",
                        () => _client.TestConnectionAsync(Connection(url)));
            Assert.IsEmpty(_handler.Requests);
        }

        [Test]
        public async Task GetIndexersReadsTheFieldsAsync()
        {
            var other = JObject.Parse(
                "{\"id\":8,\"name\":\"Other\",\"fields\":[{\"name\":\"baseUrl\"},{\"name\":\"categories\",\"value\":null}]}");
            _handler.Reply(HttpStatusCode.OK, new JArray(Indexer(7, OldUrl, 5000, 5070), other));

            var indexers = await _client.GetIndexersAsync(Connection());

            Assert.AreEqual("GET http://sonarr:8989/api/v3/indexer", _handler.Requests.Single().Line);
            Assert.AreEqual(2, indexers.Count);
            Assert.AreEqual("7", indexers[0].Id);
            Assert.AreEqual("Foo (Jackett)", indexers[0].Name);
            Assert.AreEqual(OldUrl, indexers[0].BaseUrl);
            Assert.AreEqual(new[] { 5000, 5070 }, indexers[0].Categories);
            Assert.AreEqual(new[] { 5070 }, indexers[0].AnimeCategories);
            Assert.AreEqual(3, indexers[0].Settings.MinimumSeeders);
            Assert.IsNull(indexers[0].Settings.SeedRatio);
            Assert.IsNull(indexers[1].BaseUrl);
            Assert.IsNull(indexers[1].Settings.MinimumSeeders);
            Assert.IsEmpty(indexers[1].Categories);
        }

        [Test]
        public async Task CreatesIndexerFromTemplateAsync()
        {
            var schema = Indexer(0, "", 5030);
            schema["presets"] = new JArray(new JObject());
            _handler.Reply(HttpStatusCode.OK, new JArray(new JObject { ["implementation"] = "Newznab" }, schema));
            _handler.Reply(HttpStatusCode.Created, new JObject { ["id"] = 12 });

            var id = await _client.CreateIndexerAsync(Connection(), Action(null), JackettKey);

            Assert.AreEqual("12", id);
            Assert.AreEqual("GET http://sonarr:8989/api/v3/indexer/schema", _handler.Requests[0].Line);
            Assert.AreEqual("POST http://sonarr:8989/api/v3/indexer?forceSave=true", _handler.Requests[1].Line);

            var body = JObject.Parse(_handler.Requests[1].Body);
            Assert.IsNull(body["presets"]);
            Assert.AreEqual("Wanted (Jackett)", (string)body["name"]);
            Assert.IsTrue((bool)body["enableRss"]);
            Assert.IsTrue((bool)body["enableAutomaticSearch"]);
            Assert.IsTrue((bool)body["enableInteractiveSearch"]);
            AssertWantedFields(body);
        }

        [Test]
        public async Task RequestsTheTemplateOncePerConnectionAsync()
        {
            _handler.Reply(HttpStatusCode.OK, new JArray(Indexer(0, "")));
            _handler.Reply(HttpStatusCode.Created, new JObject { ["id"] = 12 });
            _handler.Reply(HttpStatusCode.Created, new JObject { ["id"] = 13 });
            var connection = Connection();
            var second = Action(null);
            second.Name = "Second (Jackett)";

            await _client.CreateIndexerAsync(connection, Action(null), JackettKey);
            var template = connection.IndexerTemplate.DeepClone();
            await _client.CreateIndexerAsync(connection, second, JackettKey);

            Assert.AreEqual(1, _handler.Requests.Count(r => r.Line.StartsWith("GET ")));
            Assert.AreEqual("Second (Jackett)", (string)JObject.Parse(_handler.Requests[2].Body)["name"]);
            Assert.IsTrue(JToken.DeepEquals(template, connection.IndexerTemplate), "the template must be reusable");
        }

        [Test]
        public void TemplateRequiresTorznab()
        {
            _handler.Reply(HttpStatusCode.OK, "[{\"implementation\":\"Newznab\"}]");

            AssertError("Sonarr does not support Torznab indexers",
                        () => _client.CreateIndexerAsync(Connection(), Action(null), JackettKey));
        }

        [Test]
        public void DoesNotSendIndexerWithMissingFields()
        {
            _handler.Reply(HttpStatusCode.OK, "[{\"implementation\":\"Torznab\",\"fields\":[{\"name\":\"baseUrl\"}]}]");

            AssertError("This version of Sonarr is not supported: field apiPath is missing",
                        () => _client.CreateIndexerAsync(Connection(), Action(null), JackettKey));
            Assert.IsTrue(_handler.Requests.All(r => r.Line.StartsWith("GET ")));
        }

        [Test]
        public async Task UpdateChangesOnlyTheRequiredFieldsAsync()
        {
            var current = Indexer(7, OldUrl, 5030);
            _handler.Reply(HttpStatusCode.OK, current);
            _handler.Reply(HttpStatusCode.Accepted, "");

            Assert.AreEqual("7", await _client.UpdateIndexerAsync(Connection(), Action("7"), JackettKey));

            Assert.AreEqual("GET http://sonarr:8989/api/v3/indexer/7", _handler.Requests[0].Line);
            Assert.AreEqual("PUT http://sonarr:8989/api/v3/indexer/7?forceSave=true", _handler.Requests[1].Line);
            StringAssert.Contains("\"added\":\"2026-01-02T03:04:05Z\"", _handler.Requests[1].Body);

            var body = JObject.Parse(_handler.Requests[1].Body);
            AssertWantedFields(body);
            Assert.AreEqual("Foo (Jackett)", (string)body["name"]);
            Assert.AreEqual(30, (int)body["priority"]);
            Assert.AreEqual(4, (int)body["downloadClientId"]);
            Assert.IsFalse((bool)body["enableRss"]);
            Assert.AreEqual(3, (int)Field(body, "minimumSeeders"));
        }

        [TestCase(AppSyncAppType.Radarr, "v3")]
        [TestCase(AppSyncAppType.Lidarr, "v1")]
        public async Task OnlySonarrHasAnimeCategoriesAsync(AppSyncAppType type, string version)
        {
            _handler.ApiInfo = $"{{\"current\":\"{version}\",\"deprecated\":[]}}";
            var current = Indexer(7, OldUrl, 2000);
            ((JArray)current["fields"]).Single(f => (string)f["name"] == "animeCategories").Remove();
            _handler.Reply(HttpStatusCode.OK, current);
            _handler.Reply(HttpStatusCode.Accepted, "");
            var action = Action("7");
            action.AnimeCategories = null;

            await Client(type).UpdateIndexerAsync(Connection("http://app"), action, JackettKey);

            Assert.AreEqual($"PUT http://app/api/{version}/indexer/7?forceSave=true", _handler.Requests[1].Line);
            var body = JObject.Parse(_handler.Requests[1].Body);
            Assert.AreEqual(NewUrl, (string)Field(body, "baseUrl"));
            Assert.AreEqual(4, (int)body["downloadClientId"]);
            Assert.IsFalse(body["fields"].Any(f => (string)f["name"] == "animeCategories"));
        }

        [Test]
        public async Task SendsTheManagedSettingsAsync()
        {
            _handler.Reply(HttpStatusCode.OK, Indexer(7, OldUrl, 5030));
            _handler.Reply(HttpStatusCode.Accepted, "");
            var action = Action("7");
            action.Settings = new AppSyncIndexerSettings { MinimumSeeders = 0, SeedRatio = 1.5 };

            await _client.UpdateIndexerAsync(Connection(), action, JackettKey);

            var body = JObject.Parse(_handler.Requests[1].Body);
            Assert.AreEqual(30, (int)body["priority"]);
            Assert.AreEqual(0, (int)Field(body, "minimumSeeders"));
            Assert.AreEqual(1.5, (double)Field(body, "seedCriteria.seedRatio"));
        }

        [Test]
        public async Task UpdateRenamesOnlyIfRequestedAsync()
        {
            _handler.Reply(HttpStatusCode.OK, Indexer(7, OldUrl, 5030));
            _handler.Reply(HttpStatusCode.Accepted, "");
            var action = Action("7");
            action.NewName = "Foo [J]";

            await _client.UpdateIndexerAsync(Connection(), action, JackettKey);

            Assert.AreEqual("Foo [J]", (string)JObject.Parse(_handler.Requests[1].Body)["name"]);
        }

        [Test]
        public async Task DeletesIndexerAsync()
        {
            _handler.Reply(HttpStatusCode.OK, Indexer(7, OldUrl, 5000));
            _handler.Reply(HttpStatusCode.OK, "{}");

            await _client.DeleteIndexerAsync(Connection(), Action("7"));

            Assert.AreEqual("DELETE http://sonarr:8989/api/v3/indexer/7", _handler.Requests[1].Line);
        }

        [Test]
        public void DoesNotTouchIndexerModifiedAfterThePlan()
        {
            const string message = "The indexer was modified in Sonarr during the sync, so it was not changed";
            var modified = Indexer(7, "http://other/", 5000);
            _handler.Reply(HttpStatusCode.OK, modified);
            _handler.Reply(HttpStatusCode.OK, modified);

            AssertError(message, () => _client.UpdateIndexerAsync(Connection(), Action("7"), JackettKey));
            AssertError(message, () => _client.DeleteIndexerAsync(Connection(), Action("7")));
            Assert.IsTrue(_handler.Requests.All(r => r.Line.StartsWith("GET ")));
        }

        [Test]
        public async Task HandlesIndexerDeletedAfterThePlanAsync()
        {
            _handler.Reply(HttpStatusCode.NotFound, "{\"message\":\"NotFound\"}");
            _handler.Reply(HttpStatusCode.NotFound, "{\"message\":\"NotFound\"}");

            await _client.DeleteIndexerAsync(Connection(), Action("7"));
            AssertError("The indexer no longer exists in Sonarr",
                        () => _client.UpdateIndexerAsync(Connection(), Action("7"), JackettKey));
            Assert.IsTrue(_handler.Requests.All(r => r.Line.StartsWith("GET ")));
        }

        [Test]
        public void NotFoundFromAProxyDoesNotMeanDeleted()
        {
            _handler.Reply(HttpStatusCode.NotFound, "<html></html>");

            AssertError("The Sonarr API was not found (HTTP 404). Check the URL and the app type",
                        () => _client.DeleteIndexerAsync(Connection(), Action("7")));
        }

        [TestCase(400, "[{\"errorMessage\":\"First\"},{\"errorMessage\":\"Second\"},{}]", "First; Second")]
        [TestCase(500, "{\"message\":\"Database is locked\"}", "Database is locked")]
        [TestCase(502, "<html>secret</html>", "Sonarr returned HTTP 502")]
        [TestCase(400, "", "Sonarr returned HTTP 400")]
        [TestCase(401, "{\"error\":\"Unauthorized\"}", "Sonarr rejected the API key")]
        [TestCase(404, "{\"message\":\"NotFound\"}", "The Sonarr API was not found (HTTP 404). Check the URL and the app type")]
        [TestCase(307, "", "Sonarr returned a redirect (HTTP 307). Check the URL, including its base path")]
        [TestCase(200, "<html></html>", "Unexpected response from Sonarr. Check the URL")]
        [TestCase(200, "", "Unexpected response from Sonarr. Check the URL")]
        [TestCase(200, "{}", "Unexpected response from Sonarr. Check the URL")]
        public void ExplainsErrorResponses(int statusCode, string content, string expected)
        {
            _handler.Reply((HttpStatusCode)statusCode, content);

            AssertError(expected, () => _client.GetIndexersAsync(Connection()));
        }

        [Test]
        public void ExplainsUnreachableApp()
        {
            _handler.Reply(_ => throw new HttpRequestException(
                               "Error sending the request", new SocketException((int)SocketError.ConnectionRefused)));

            var error = Assert.ThrowsAsync<AppSyncException>(() => _client.GetIndexersAsync(Connection()));

            StringAssert.StartsWith("Unable to connect to Sonarr: ", error.Message);
            StringAssert.DoesNotContain("Error sending the request", error.Message);
        }

        [Test]
        public void ExplainsTimeout()
        {
            _client = new SonarrClient(_handler, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
            _handler.ReplyNever();

            var error = Assert.ThrowsAsync<AppSyncException>(() => _client.GetIndexersAsync(Connection()));
            Assert.AreEqual("Sonarr did not respond within 1 seconds", error.Message);
            Assert.IsFalse(error.MayHaveSucceeded);

            _handler.Reply(HttpStatusCode.OK, new JArray(Indexer(0, "")));
            _handler.ReplyNever();
            error = Assert.ThrowsAsync<AppSyncException>(
                () => _client.CreateIndexerAsync(Connection(), Action(null), JackettKey));
            Assert.AreEqual("Sonarr did not respond within 2 seconds. Check that it can reach the Jackett URL. " +
                            "The tracker may also be too slow", error.Message);
            Assert.IsTrue(error.MayHaveSucceeded);
        }

        [Test]
        public void RejectsHugeResponses()
        {
            // a stream, because the limit does not apply to what is already in memory
            var content = new StreamContent(new MemoryStream(new byte[11 * 1024 * 1024]));
            _handler.Reply(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }));

            var error = Assert.ThrowsAsync<AppSyncException>(() => _client.GetIndexersAsync(Connection()));
            StringAssert.StartsWith("Unable to connect to Sonarr", error.Message);
        }

        [Test]
        public void CancellationIsNotReportedAsTimeout()
        {
            var source = new CancellationTokenSource();
            source.Cancel();
            _handler.ReplyNever();

            Assert.CatchAsync<OperationCanceledException>(() => _client.GetIndexersAsync(Connection(), source.Token));
        }

        [Test]
        public void CanBeCreatedByTheContainer()
        {
            var builder = new ContainerBuilder();
            builder.RegisterInstance(new RuntimeSettings());
            builder.RegisterAssemblyTypes(typeof(ServarrClientBase).Assembly).AssignableTo<IAppSyncClient>()
                   .AsImplementedInterfaces().SingleInstance();
            using (var container = builder.Build())
                Assert.That(container.Resolve<IEnumerable<IAppSyncClient>>().Select(c => c.Type),
                            Is.EquivalentTo(Enum.GetValues(typeof(AppSyncAppType))));
        }

        private static void AssertError(string expected, Func<Task> action) =>
            Assert.AreEqual(expected, Assert.ThrowsAsync<AppSyncException>(() => action()).Message);

        private static void AssertWantedFields(JObject indexer)
        {
            Assert.AreEqual(NewUrl, (string)Field(indexer, "baseUrl"));
            Assert.AreEqual("/api", (string)Field(indexer, "apiPath"));
            Assert.AreEqual(JackettKey, (string)Field(indexer, "apiKey"));
            Assert.AreEqual(new[] { 5000, 5070 }, Field(indexer, "categories").Select(c => (int)c));
            Assert.AreEqual(new[] { 5070 }, Field(indexer, "animeCategories").Select(c => (int)c));
        }

        private static JToken Field(JObject indexer, string name) =>
            indexer["fields"].Single(f => (string)f["name"] == name)["value"];

        private IAppSyncClient Client(AppSyncAppType type)
        {
            var timeout = TimeSpan.FromSeconds(30);
            switch (type)
            {
                case AppSyncAppType.Sonarr:
                    return new SonarrClient(_handler, timeout, timeout);
                case AppSyncAppType.Radarr:
                    return new RadarrClient(_handler, timeout, timeout);
                case AppSyncAppType.Lidarr:
                    return new LidarrClient(_handler, timeout, timeout);
                default:
                    throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }
        }

        private static AppSyncConnection Connection(string url = "http://sonarr:8989") =>
            new AppSyncConnection
            {
                Url = url,
                ApiKey = AppKey
            };

        private static AppSyncAction Action(string remoteId) =>
            new AppSyncAction
            {
                IndexerId = "foo",
                Name = "Wanted (Jackett)",
                RemoteId = remoteId,
                RemoteBaseUrl = remoteId == null ? null : OldUrl,
                BaseUrl = NewUrl,
                Categories = new[] { 5000, 5070 },
                AnimeCategories = new[] { 5070 }
            };

        private static JObject Indexer(int id, string baseUrl, params int[] categories) =>
            new JObject
            {
                ["id"] = id,
                ["name"] = "Foo (Jackett)",
                ["implementation"] = "Torznab",
                ["priority"] = 30,
                ["downloadClientId"] = 4,
                ["enableRss"] = false,
                ["added"] = "2026-01-02T03:04:05Z",
                ["fields"] = new JArray(
                    new JObject { ["name"] = "baseUrl", ["value"] = baseUrl },
                    new JObject { ["name"] = "apiPath", ["value"] = "/other" },
                    new JObject { ["name"] = "apiKey", ["value"] = "********" },
                    new JObject { ["name"] = "categories", ["value"] = new JArray(categories) },
                    // the apps omit the value when it is null
                    categories.Contains(5070)
                        ? new JObject { ["name"] = "animeCategories", ["value"] = new JArray(5070) }
                        : new JObject { ["name"] = "animeCategories" },
                    new JObject { ["name"] = "minimumSeeders", ["value"] = 3 },
                    new JObject { ["name"] = "seedCriteria.seedRatio" })
            };

        private class FakeRequest
        {
            public string Line { get; set; }
            public string ApiKey { get; set; }
            public string Body { get; set; }
        }

        private class FakeHandler : HttpMessageHandler
        {
            private readonly Queue<Func<CancellationToken, Task<HttpResponseMessage>>> _replies =
                new Queue<Func<CancellationToken, Task<HttpResponseMessage>>>();

            public List<FakeRequest> Requests { get; } = new List<FakeRequest>();
            public int ApiInfoRequests { get; private set; }

            // Null if the app is too old to have it
            public string ApiInfo { get; set; } = "{}";

            public void Reply(Func<CancellationToken, Task<HttpResponseMessage>> reply) => _replies.Enqueue(reply);

            public void Reply(HttpStatusCode statusCode, JToken content) => Reply(statusCode, content.ToString());

            public void Reply(HttpStatusCode statusCode, string content) =>
                Reply(_ => Task.FromResult(new HttpResponseMessage(statusCode) { Content = new StringContent(content) }));

            public void ReplyNever() =>
                Reply(async token =>
                {
                    await Task.Delay(Timeout.Infinite, token);
                    return null;
                });

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri.AbsolutePath.EndsWith("/api"))
                {
                    ApiInfoRequests++;
                    return new HttpResponseMessage(ApiInfo == null ? HttpStatusCode.NotFound : HttpStatusCode.OK)
                    {
                        Content = new StringContent(ApiInfo ?? "{\"message\":\"NotFound\"}")
                    };
                }

                Requests.Add(new FakeRequest
                {
                    Line = $"{request.Method} {request.RequestUri}",
                    ApiKey = request.Headers.GetValues("X-Api-Key").Single(),
                    Body = request.Content == null ? null : await request.Content.ReadAsStringAsync()
                });
                return await _replies.Dequeue()(cancellationToken);
            }
        }
    }
}
