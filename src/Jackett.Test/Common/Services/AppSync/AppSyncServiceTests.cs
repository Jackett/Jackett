using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Autofac;
using Jackett.Common.Exceptions;
using Jackett.Common.Indexers;
using Jackett.Common.Models;
using Jackett.Common.Models.Config;
using Jackett.Common.Models.DTO;
using Jackett.Common.Plumbing;
using Jackett.Common.Services;
using Jackett.Common.Services.AppSync;
using Jackett.Common.Services.Interfaces;
using Jackett.Test.TestHelpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;
using NLog.Config;
using NLog.Targets;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;
using ServerConfig = Jackett.Common.Models.Config.ServerConfig;

namespace Jackett.Test.Common.Services.AppSync
{
    [TestFixture]
    public class AppSyncServiceTests
    {
        private const string AppKey = "app-secret";
        private const string JackettKey = "jackett-secret";
        private static readonly TimeSpan _Never = TimeSpan.FromDays(1);

        private FakeArrClient _arr;
        private FakeIndexerManager _indexers;
        private FakeConfigurationService _configuration;
        private ServerConfig _serverConfig;
        private MemoryTarget _log;
        private LogFactory _logFactory;
        private AppSyncService _service;

        [SetUp]
        public void SetUp()
        {
            _arr = new FakeArrClient(new SonarrClient());
            _indexers = new FakeIndexerManager();
            _configuration = new FakeConfigurationService();
            _serverConfig = new ServerConfig(new RuntimeSettings()) { APIKey = JackettKey };

            _log = new MemoryTarget { Layout = "${message} ${exception:format=tostring}" };
            var logConfig = new LoggingConfiguration();
            logConfig.AddRuleForAllLevels(_log);
            _logFactory = new LogFactory { Configuration = logConfig };

            _service = CreateService(_Never);
        }

        [TearDown]
        public void TearDown()
        {
            _service.Dispose();

            // no test may leak a key
            var everything = string.Join("\n", _log.Logs) + _configuration.Json + JsonConvert.SerializeObject(_service.GetApps());
            StringAssert.DoesNotContain(AppKey, everything);
            StringAssert.DoesNotContain(JackettKey, everything);
            _logFactory.Dispose();
        }

        [Test]
        public async Task SavesAndRestoresAppsAsync()
        {
            var request = Request();
            request.Url = " http://sonarr:8989/ ";
            request.ExcludedIndexers = new List<string> { "foo", " FOO ", "" };
            var added = await _service.AddAppAsync(request);

            var app = CreateService(_Never).GetApps().Single();

            Assert.AreEqual(added.Id, app.Id);
            Assert.AreEqual("Sonarr", app.Name);
            Assert.AreEqual("http://sonarr:8989", app.Url);
            Assert.AreEqual(new[] { "foo" }, app.ExcludedIndexers);
            Assert.IsTrue(app.HasApiKey);
            Assert.IsNull(app.LastResult);
            Assert.IsFalse(app.Enabled);
        }

        [Test]
        public void RejectsInvalidSettings()
        {
            AssertInvalid(r => r.Name = " ");
            AssertInvalid(r => r.ApiKey = "");
            AssertInvalid(r => r.Url = "http://user:pass@sonarr:8989");
            AssertInvalid(r => r.JackettUrl = "http://user:pass@jackett:9117");
            AssertInvalid(r => r.Url = null);
            AssertInvalid(r => r.Url = "ftp://sonarr");
            AssertInvalid(r => r.JackettUrl = "jackett:9117");
            AssertInvalid(r => r.JackettUrl = "http://jackett:9117/?a=b");
            AssertInvalid(r => r.Type = (AppSyncAppType)9);
            Assert.IsEmpty(_service.GetApps());
        }

        [Test]
        public void AppIsNotAddedIfTheConnectionFails()
        {
            _arr.OnTest = _ => throw new ArrException("Sonarr rejected the API key");

            var error = Assert.ThrowsAsync<ArrException>(() => _service.AddAppAsync(Request()));

            Assert.AreEqual("Sonarr rejected the API key", error.Message);
            Assert.IsEmpty(_service.GetApps());
        }

        [Test]
        public async Task UsesTheBaseUrlOfJackettByDefaultAsync()
        {
            _indexers.Add("foo", 5000);
            var request = Request();
            request.JackettUrl = "";
            Assert.ThrowsAsync<ArgumentException>(() => _service.AddAppAsync(request));

            _serverConfig.BaseUrlOverride = "http://base:9117";
            var id = await AddEnabledAppAsync(request);
            await _service.SyncAsync(id);
            Assert.IsNull(_service.GetApps().Single().JackettUrl);
            Assert.AreEqual("http://base:9117/api/v2.0/indexers/foo/results/torznab/", _arr.Remotes.Single().BaseUrl);

            _serverConfig.BaseUrlOverride = "https://example.com/";
            _serverConfig.BasePathOverride = "/jackett";
            await _service.SyncAsync(id);
            Assert.AreEqual("https://example.com/jackett/api/v2.0/indexers/foo/results/torznab/", _arr.Remotes.Single().BaseUrl);

            _serverConfig.BaseUrlOverride = null;
            await _service.SyncAsync(id);
            StringAssert.StartsWith("The Jackett URL is required", LastResult().Error);
            Assert.AreEqual(1, _arr.Remotes.Count);
        }

        [Test]
        public void RejectsUnknownApp()
        {
            Assert.Throws<KeyNotFoundException>(() => _service.UpdateApp("x", Request()));
            Assert.Throws<KeyNotFoundException>(() => _service.DeleteApp("x"));
            Assert.ThrowsAsync<KeyNotFoundException>(() => _service.SyncAsync("x"));
            Assert.ThrowsAsync<KeyNotFoundException>(() => _service.PreviewAsync("x"));
        }

        [Test]
        public async Task SavesTheCategoriesAsync()
        {
            var request = Request();
            request.SyncCategories = new List<int> { 8000, 5000, 5000 };
            request.SyncAnimeCategories = new List<int> { 5070 };
            var id = (await _service.AddAppAsync(request)).Id;

            Assert.AreEqual(new[] { 5000, 8000 }, SavedApp().SyncCategories);
            Assert.AreEqual(new[] { 5070 }, _service.GetApps().Single().SyncAnimeCategories);

            request.SyncCategories = null;
            request.SyncAnimeCategories = new List<int>();
            _service.UpdateApp(id, request);

            Assert.IsNull(SavedApp().SyncCategories);
            Assert.IsEmpty(SavedApp().SyncAnimeCategories);
        }

        [TestCase(AppSyncAppType.Sonarr, 2040, true)]
        [TestCase(AppSyncAppType.Sonarr, 3000, false)]
        [TestCase(AppSyncAppType.Radarr, 5040, true)]
        [TestCase(AppSyncAppType.Radarr, 7000, false)]
        [TestCase(AppSyncAppType.Lidarr, 8010, true)]
        [TestCase(AppSyncAppType.Lidarr, 5000, false)]
        [TestCase(AppSyncAppType.Lidarr, null, false)]
        public void AcceptsOnlyTheCategoriesAvailableInTheApp(AppSyncAppType type, int? category, bool isValid)
        {
            var request = Request();
            request.Type = type;
            request.SyncCategories = category == null ? new List<int>() : new List<int> { category.Value };

            if (isValid)
                Assert.DoesNotThrowAsync(() => _service.AddAppAsync(request));
            else
                Assert.ThrowsAsync<ArgumentException>(() => _service.AddAppAsync(request));
        }

        [Test]
        public async Task EmptyApiKeyKeepsTheCurrentOneAsync()
        {
            var id = await AddEnabledAppAsync(Request());
            var request = Request();
            request.ApiKey = "";

            _service.UpdateApp(id, request);
            await _service.TestConnectionAsync(request, id);
            Assert.AreEqual(AppKey, _arr.LastConnection.ApiKey);

            Assert.ThrowsAsync<ArgumentException>(() => _service.TestConnectionAsync(request));
        }

        [Test]
        public async Task SyncsAndDoesNothingTheSecondTimeAsync()
        {
            _indexers.Add("tv", 5000);
            _indexers.Add("movies", 2000);
            _arr.AddRemote("Mine", "http://other/api/v2.0/indexers/x/results/torznab/");
            var id = await AddEnabledAppAsync(Request());

            await _service.SyncAsync(id);

            var result = LastResult();
            Assert.IsNull(result.Error);
            Assert.AreEqual(AppSyncActionType.NoMatchingCategories, result.Indexers.Single(i => i.IndexerId != "tv").Action);
            Assert.AreEqual(AppSyncActionType.Create, result.Indexers.Single(i => i.IndexerId == "tv").Action);
            Assert.AreEqual(new[] { "Mine", "tv (Jackett)" }, _arr.Remotes.Select(r => r.Name));
            Assert.AreEqual(JackettKey, _arr.LastJackettKey);

            _service = CreateService(_Never);
            await _service.SyncAsync(id);
            Assert.AreEqual(AppSyncActionType.UpToDate, LastResult().Indexers.Single(i => i.IndexerId == "tv").Action);
            Assert.AreEqual(1, _arr.Writes);
        }

        [Test]
        public async Task DeletesOnlyOwnedIndexersAsync()
        {
            _indexers.Add("foo", 5000);
            _indexers.Add("bar", 5000);
            _arr.AddRemote("Mine", "http://jackett:9117/api/v2.0/indexers/bar/results/torznab/");
            var id = await AddEnabledAppAsync(Request());
            await _service.SyncAsync(id);

            _indexers.Unconfigure("foo");
            _indexers.Unconfigure("bar");
            await _service.SyncAsync(id);

            Assert.AreEqual("Mine", _arr.Remotes.Single().Name);
            Assert.IsEmpty(SavedApp().OwnedIndexers);
        }

        [Test]
        public async Task FailedEditDoesNotDeleteTheIndexerAsync()
        {
            _indexers.Add("foo", 5000);
            var id = await AddEnabledAppAsync(Request());
            await _service.SyncAsync(id);

            _indexers.Unconfigure("foo");
            _indexers.BrokenId = "foo";
            await _service.SyncAsync(id);
            Assert.AreEqual(1, _arr.Remotes.Count);

            _indexers.BrokenId = null;
            await _service.SyncAsync(id);
            Assert.IsEmpty(_arr.Remotes);
        }

        [Test]
        public async Task NewJackettKeyIsSentAsync()
        {
            _indexers.Add("foo", 5000);
            var id = await AddEnabledAppAsync(Request());
            await _service.SyncAsync(id);

            _serverConfig.APIKey = "second-key";
            await _service.SyncAsync(id);

            Assert.AreEqual(AppSyncActionType.Update, LastResult().Indexers.Single().Action);
            Assert.AreEqual("second-key", _arr.LastJackettKey);
            StringAssert.DoesNotContain("second-key", _configuration.Json);
        }

        [Test]
        public async Task OneFailureDoesNotStopTheRestAsync()
        {
            foreach (var indexer in new[] { "a", "b", "c" })
                _indexers.Add(indexer, 5000);
            _arr.OnWrite = action => action.IndexerId == "b"
                ? throw new ArrException($"Unable to connect: http://jackett:9117/api?apikey={JackettKey}: 500 {AppKey}")
                : Task.CompletedTask;
            var id = await AddEnabledAppAsync(Request());

            await _service.SyncAsync(id);

            var results = LastResult().Indexers;
            Assert.AreEqual(new[] { "a", "b", "c" }, results.Select(r => r.IndexerId));
            Assert.IsNull(results[0].Error);
            Assert.IsNull(results[2].Error);
            StringAssert.StartsWith("Unable to connect", results[1].Error);
            StringAssert.DoesNotContain(JackettKey, results[1].Error);
            StringAssert.DoesNotContain(AppKey, results[1].Error);

            _arr.OnWrite = null;
            await _service.SyncAsync(id);
            Assert.AreEqual("b", LastResult().Indexers.Single(i => i.Action == AppSyncActionType.Create).IndexerId);
            Assert.AreEqual(3, _arr.Remotes.Count);
        }

        [Test]
        public async Task RecognizesIndexerCreatedAfterTheTimeoutAsync()
        {
            _indexers.Add("foo", 5000);
            var id = await AddEnabledAppAsync(Request());
            _arr.OnWrite = _ => throw new ArrException("Timeout") { MayHaveSucceeded = true };
            await _service.SyncAsync(id);
            Assert.AreEqual(1, SavedApp().PendingIndexers.Count);

            // rejected because the first attempt is still running
            _arr.OnWrite = _ => throw new ArrException("Should be unique");
            await _service.SyncAsync(id);
            Assert.AreEqual(1, SavedApp().PendingIndexers.Count);

            _arr.OnWrite = null;
            _service = CreateService(_Never);
            var remote = _arr.AddRemote("foo (Jackett)", "http://jackett:9117/api/v2.0/indexers/foo/results/torznab/");
            remote.Categories = new[] { 5000 };
            await _service.SyncAsync(id);

            Assert.AreEqual(AppSyncActionType.UpToDate, LastResult().Indexers.Single().Action);
            Assert.IsEmpty(SavedApp().PendingIndexers);
            Assert.AreEqual(remote.Id, SavedApp().OwnedIndexers.Single().RemoteId);

            _indexers.Unconfigure("foo");
            await _service.SyncAsync(id);
            Assert.IsEmpty(_arr.Remotes);
        }

        [Test]
        public async Task DoesNotTakeAnotherIndexerAfterAFailedCreationAsync()
        {
            _indexers.Add("foo", 5000);
            var id = await AddEnabledAppAsync(Request());
            const string url = "http://jackett:9117/api/v2.0/indexers/foo/results/torznab/";

            // the app rejected it, so the one that appears later is of the user
            _arr.OnWrite = _ => throw new ArrException("No results");
            await _service.SyncAsync(id);
            Assert.IsEmpty(SavedApp().PendingIndexers);
            _arr.AddRemote("foo (Jackett)", url);
            await _service.SyncAsync(id);
            Assert.AreEqual(AppSyncActionType.AlreadyExists, LastResult().Indexers.Single().Action);

            // the name is not the one that was sent
            _arr.Remotes.Clear();
            _arr.OnWrite = _ => throw new ArrException("Timeout") { MayHaveSucceeded = true };
            await _service.SyncAsync(id);
            _arr.AddRemote("Mine", url);
            await _service.SyncAsync(id);
            Assert.AreEqual(AppSyncActionType.AlreadyExists, LastResult().Indexers.Single().Action);
            Assert.IsEmpty(SavedApp().OwnedIndexers);
        }

        [Test]
        public async Task AppFailureDoesNotStopOtherAppsAsync()
        {
            _indexers.Add("foo", 5000);
            await AddEnabledAppAsync(Request("http://down:8989"));
            await AddEnabledAppAsync(Request());
            _arr.OnRead = connection => connection.Url == "http://down:8989"
                ? throw new ArrException("Unable to connect to Sonarr")
                : Task.CompletedTask;

            await _service.SyncAllAsync();

            var apps = _service.GetApps();
            Assert.AreEqual("Unable to connect to Sonarr", apps[0].LastResult.Error);
            Assert.IsNull(apps[1].LastResult.Error);
            Assert.AreEqual(1, _arr.Remotes.Count);
        }

        [Test]
        public async Task ErrorsOfPreviewAndTestAreCleansedAsync()
        {
            var id = await AddEnabledAppAsync(Request());
            _indexers.Add("foo", 5000);
            _arr.OnRead = _ => throw new ArrException($"Failed {JackettKey} {AppKey}", new Exception(AppKey));
            _arr.OnTest = _arr.OnRead;

            var preview = Assert.ThrowsAsync<ArrException>(() => _service.PreviewAsync(id));
            var test = Assert.ThrowsAsync<ArrException>(() => _service.TestConnectionAsync(Request()));

            Assert.AreEqual("Failed (removed) (removed)", preview.Message);
            Assert.AreEqual("Failed (removed) (removed)", test.Message);
            Assert.IsNull(test.InnerException);
        }

        [Test]
        public async Task LongErrorsAreCutWithoutLeavingPartOfAKeyAsync()
        {
            var id = await AddEnabledAppAsync(Request());
            _indexers.Add("foo", 5000);
            _arr.OnRead = _ => throw new ArrException(new string('x', 1995) + AppKey + new string('y', 5000));

            var error = Assert.ThrowsAsync<ArrException>(() => _service.PreviewAsync(id));

            Assert.AreEqual(new string('x', 1995) + "(remo...", error.Message);
        }

        [Test]
        public async Task SavedApiKeyIsNotSentToAnotherServerAsync()
        {
            var id = await AddEnabledAppAsync(Request());
            var json = _configuration.Json;
            foreach (var url in new[] { "http://evil:8989", "http://sonarr:1234", "https://sonarr:8989" })
            {
                var request = Request(url);
                request.ApiKey = " ";
                Assert.ThrowsAsync<ArgumentException>(() => _service.TestConnectionAsync(request, id));
                Assert.Throws<ArgumentException>(() => _service.UpdateApp(id, request));
            }

            Assert.AreEqual("http://sonarr:8989", _arr.LastConnection.Url);
            Assert.AreEqual(json, _configuration.Json);

            // the same server, or a new key
            var allowed = Request("http://SONARR:8989/base");
            allowed.ApiKey = "";
            await _service.TestConnectionAsync(allowed, id);
            _service.UpdateApp(id, allowed);
            _service.UpdateApp(id, Request("http://other:8989"));
        }

        [Test]
        public async Task PreviewDoesNotChangeAnythingAsync()
        {
            _indexers.Add("foo", 5000);
            var id = (await _service.AddAppAsync(Request())).Id;
            var json = _configuration.Json;

            var preview = await _service.PreviewAsync(id);

            Assert.AreEqual(AppSyncActionType.Create, preview.Indexers.Single().Action);
            Assert.AreEqual(0, _arr.Writes);
            Assert.AreEqual(json, _configuration.Json);
        }

        [Test]
        public async Task DisabledAppIsNotSyncedAsync()
        {
            _indexers.Add("foo", 5000);
            var id = (await _service.AddAppAsync(Request())).Id;

            await _service.SyncAllAsync();

            Assert.ThrowsAsync<ArgumentException>(() => _service.SyncAsync(id));
            Assert.AreEqual(0, _arr.Reads);
        }

        [Test]
        public async Task NothingIsDeletedWhenNoIndexersAreLoadedAsync()
        {
            _indexers.Add("foo", 5000);
            var id = await AddEnabledAppAsync(Request());
            await _service.SyncAsync(id);

            _indexers.Clear();
            await _service.SyncAsync(id);

            Assert.AreEqual("No indexers are loaded in Jackett", LastResult().Error);
            Assert.AreEqual(1, _arr.Remotes.Count);
            Assert.AreEqual(1, SavedApp().OwnedIndexers.Count);
        }

        [Test]
        public async Task ReportsApiKeyThatCannotBeDecryptedAsync()
        {
            var id = await AddEnabledAppAsync(Request());
            _configuration.Json = _configuration.Json.Replace("protected:", "broken:");
            _service = CreateService(_Never);

            await _service.SyncAsync(id);

            Assert.AreEqual("The API key of Sonarr cannot be decrypted. Enter it again", LastResult().Error);
        }

        [Test]
        public async Task ChangingTheUrlDoesNotTakeIndexersOfAnotherInstanceAsync()
        {
            _indexers.Add("foo", 5000);
            var id = await AddEnabledAppAsync(Request());
            await _service.SyncAsync(id);

            // another instance, where the same remote ID is an indexer of the user
            _arr.Remotes[0].Name = "Mine";
            _service.UpdateApp(id, Request("http://second:8989"));
            _indexers.Unconfigure("foo");
            await _service.SyncAsync(id);

            Assert.AreEqual("Mine", _arr.Remotes.Single().Name);
        }

        [Test]
        public async Task ChangingBothUrlsKeepsTheOwnedIndexersAsync()
        {
            _indexers.Add("foo", 5000);
            var id = await AddEnabledAppAsync(Request());
            await _service.SyncAsync(id);

            var request = Request("http://192.168.1.2:8989");
            request.JackettUrl = "http://192.168.1.3:9117";
            _service.UpdateApp(id, request);
            await _service.SyncAsync(id);

            Assert.AreEqual(AppSyncActionType.Update, LastResult().Indexers.Single().Action);
            StringAssert.StartsWith("http://192.168.1.3:9117/", _arr.Remotes.Single().BaseUrl);
            Assert.IsFalse(SavedApp().OwnedIndexers.Single().NeedsConfirmation);
        }

        [Test]
        public async Task DeletingTheAppStopsItsSyncAndKeepsItsIndexersAsync()
        {
            _indexers.Add("a", 5000);
            _indexers.Add("b", 5000);
            var id = await AddEnabledAppAsync(Request());
            _arr.OnWrite = _ =>
            {
                _service.DeleteApp(id);
                return Task.CompletedTask;
            };

            await _service.SyncAsync(id);

            Assert.AreEqual("a (Jackett)", _arr.Remotes.Single().Name);
            Assert.IsEmpty(_service.GetApps());
        }

        [Test]
        public async Task RemovesOnlyTheIndexersManagedByJackettAsync()
        {
            _indexers.Add("a", 5000);
            _indexers.Add("b", 5000);
            var mine = _arr.AddRemote("Mine", "http://other:9117/api/v2.0/indexers/a/results/torznab/");
            mine.Id = 50;
            var id = await AddEnabledAppAsync(Request());
            await _service.SyncAsync(id);
            Assert.AreEqual(2, _arr.Remotes.Count);

            // the indexer that fails is still managed, so it can be tried again
            _arr.OnWrite = _ => throw new ArrException("Failed " + AppKey);
            var error = Assert.ThrowsAsync<ArrException>(() => _service.RemoveIndexersAsync(id));
            StringAssert.StartsWith("b (Jackett): Failed", error.Message);
            StringAssert.DoesNotContain(AppKey, error.Message);
            Assert.IsFalse(_service.GetApps().Single().Enabled);
            Assert.AreEqual(1, SavedApp().OwnedIndexers.Count);

            _arr.OnWrite = null;
            await _service.RemoveIndexersAsync(id);
            Assert.AreSame(mine, _arr.Remotes.Single());
            Assert.IsEmpty(SavedApp().OwnedIndexers);
        }

        [Test]
        public async Task DoesNotRemoveIndexersDuringTheSyncOfTheAppAsync()
        {
            _indexers.Add("a", 5000);
            var id = await AddEnabledAppAsync(Request());
            _arr.OnWrite = _ =>
            {
                Assert.ThrowsAsync<ArgumentException>(() => _service.RemoveIndexersAsync(id));
                return Task.CompletedTask;
            };

            await _service.SyncAsync(id);

            Assert.IsNull(LastResult().Indexers.Single().Error);
            Assert.IsTrue(_service.GetApps().Single().Enabled);
        }

        [Test]
        public async Task RequestsDuringASyncShareOnlyOneMoreAsync()
        {
            _indexers.Add("foo", 5000);
            var started = new TaskCompletionSource<bool>();
            var release = new TaskCompletionSource<bool>();
            var running = 0;
            var overlapped = false;
            _arr.OnRead = async _ =>
            {
                overlapped |= Interlocked.Increment(ref running) > 1;
                started.TrySetResult(true);
                await release.Task;
                Interlocked.Decrement(ref running);
            };
            var id = await AddEnabledAppAsync(Request());

            var first = _service.SyncAsync(id);
            await started.Task;
            var others = Enumerable.Range(0, 5).Select(_ => _service.SyncAsync(id)).ToArray();
            Assert.IsTrue(_service.GetApps().Single().IsSyncing);
            Assert.AreEqual(1, _arr.Reads);

            release.SetResult(true);
            await first;
            await Task.WhenAll(others);

            Assert.AreEqual(2, _arr.Reads);
            Assert.IsFalse(overlapped);
            Assert.IsFalse(_service.GetApps().Single().IsSyncing);
        }

        [Test]
        public async Task SeveralNoticesProduceOneSyncAsync()
        {
            _service = CreateService(TimeSpan.FromMilliseconds(300));
            _indexers.Add("foo", 5000);
            await AddEnabledAppAsync(Request());
            for (var i = 0; i < 10; i++)
                _service.RequestSync();
            Assert.AreEqual(0, _arr.Reads);

            await Task.Delay(1500);

            Assert.AreEqual(1, _arr.Reads);
            Assert.AreEqual(1, _arr.Remotes.Count);
        }

        [Test]
        public async Task SyncingAnAppDoesNotSyncTheOthersAsync()
        {
            _indexers.Add("foo", 5000);
            await AddEnabledAppAsync(Request("http://other:8989"));
            var id = await AddEnabledAppAsync(Request());
            var urls = new List<string>();
            _arr.OnRead = connection =>
            {
                urls.Add(connection.Url);
                return Task.CompletedTask;
            };

            await _service.SyncAsync(id);

            Assert.AreEqual(new[] { "http://sonarr:8989" }, urls);
            Assert.AreEqual(1, _service.GetApps().Count(a => a.LastResult != null));
        }

        [Test]
        public async Task EditingAnAppSyncsOnlyThatAppAsync()
        {
            _service = CreateService(TimeSpan.FromMilliseconds(100));
            _indexers.Add("foo", 5000);
            await AddEnabledAppAsync(Request("http://other:8989"));
            var id = await AddEnabledAppAsync(Request());
            await Task.Delay(700);
            var urls = new List<string>();
            _arr.OnRead = connection =>
            {
                urls.Add(connection.Url);
                return Task.CompletedTask;
            };

            _service.UpdateApp(id, Request());
            await Task.Delay(700);
            Assert.AreEqual(new[] { "http://sonarr:8989" }, urls);

            // the apps with their own Jackett URL are not affected by the global one
            _service.RequestSyncAfterBaseUrlChange();
            await Task.Delay(700);
            Assert.AreEqual(1, urls.Count);
        }

        [Test]
        public async Task ProgressCountsOnlyTheChangesAsync()
        {
            _indexers.Add("added", 5000);
            _indexers.Add("a-manual", 5000);
            _indexers.Add("excluded", 5000);
            _arr.AddRemote("Mine", "http://jackett:9117/api/v2.0/indexers/a-manual/results/torznab/");
            var request = Request();
            request.ExcludedIndexers = new List<string> { "excluded" };
            var id = await AddEnabledAppAsync(request);
            AppSyncProgress progress = null;
            _arr.OnWrite = _ =>
            {
                progress = _service.GetApps().Single().Progress;
                return Task.CompletedTask;
            };

            await _service.SyncAsync(id);

            Assert.AreEqual("added (Jackett)", progress.Name);
            Assert.AreEqual(1, progress.Current);
            Assert.AreEqual(1, progress.Total);
            Assert.AreEqual(3, LastResult().Indexers.Count);
        }

        [Test]
        public async Task EditingAnAppCancelsItsRunningSyncAsync()
        {
            _indexers.Add("foo", 5000);
            _indexers.Add("bar", 5000);
            var id = await AddEnabledAppAsync(Request());
            _arr.HangWrites = true;
            var sync = _service.SyncAsync(id);
            for (var i = 0; i < 100 && _arr.Writes == 0; i++)
                await Task.Delay(50);

            var app = _service.GetApps().Single();
            Assert.IsTrue(app.IsSyncing);
            Assert.AreEqual("bar (Jackett)", app.Progress.Name);
            Assert.AreEqual(1, app.Progress.Current);
            Assert.AreEqual(2, app.Progress.Total);

            _service.UpdateApp(id, Request());
            Assert.AreSame(sync, await Task.WhenAny(sync, Task.Delay(5000)));
            Assert.AreEqual(1, _arr.Writes);
            app = _service.GetApps().Single();
            Assert.IsFalse(app.IsSyncing);
            Assert.IsNull(app.Progress);
            Assert.IsNull(app.LastResult);

            _arr.HangWrites = false;
            await _service.SyncAsync(id);
            Assert.AreEqual(2, _arr.Remotes.Count);
        }

        [Test]
        public async Task SuffixCanBeChangedAsync()
        {
            _indexers.Add("foo", 5000);
            var id = await AddEnabledAppAsync(Request());
            await _service.SyncAsync(id);

            var request = Request();
            request.NameSuffix = " [J] ";
            _service.UpdateApp(id, request);
            await _service.SyncAsync(id);
            Assert.AreEqual("foo [J]", _arr.Remotes.Single().Name);
            Assert.AreEqual("[J]", _service.GetApps().Single().NameSuffix);

            await _service.SyncAsync(id);
            Assert.AreEqual(AppSyncActionType.UpToDate, LastResult().Indexers.Single().Action);

            // still owned after changing the address of the app
            request.Url = "http://second:8989";
            _service.UpdateApp(id, request);
            _indexers.Unconfigure("foo");
            await _service.SyncAsync(id);
            Assert.IsEmpty(_arr.Remotes);
        }

        [Test]
        public void NoticesAreIgnoredAfterDispose()
        {
            _service.Dispose();

            Assert.DoesNotThrow(() => _service.RequestSync());
            Assert.DoesNotThrow(() => _service.Start());
        }

        [Test]
        public void CanBeCreatedByTheContainer()
        {
            var builder = new ContainerBuilder();
            builder.RegisterModule(new JackettModule(new RuntimeSettings()));
            builder.RegisterInstance(_configuration).As<IConfigurationService>();
            builder.RegisterInstance(_indexers).As<IIndexerManagerService>();
            builder.RegisterInstance(new FakeProtectionService()).As<IProtectionService>();
            builder.RegisterInstance(_serverConfig).As<ServerConfig>();
            builder.RegisterInstance(_logFactory.GetLogger("test"));
            using (var container = builder.Build())
                Assert.AreSame(container.Resolve<IAppSyncService>(), container.Resolve<IAppSyncService>());
        }

        private async Task<string> AddEnabledAppAsync(AppSyncAppRequest request)
        {
            var id = (await _service.AddAppAsync(request)).Id;
            _service.UpdateApp(id, request);
            return id;
        }

        private AppSyncService CreateService(TimeSpan delay) =>
            new AppSyncService(new[] { _arr, new FakeArrClient(new RadarrClient()), new FakeArrClient(new LidarrClient()) },
                               _indexers, _indexers, _configuration, new FakeProtectionService(), _serverConfig,
                               _logFactory.GetLogger("test"), delay);

        private void AssertInvalid(Action<AppSyncAppRequest> change)
        {
            var request = Request();
            change(request);
            Assert.ThrowsAsync<ArgumentException>(() => _service.AddAppAsync(request));
        }

        private AppSyncRunResult LastResult() => _service.GetApps().Single().LastResult;

        private AppSyncApp SavedApp() => _configuration.GetConfig<AppSyncConfig>().Apps.Single();

        private static AppSyncAppRequest Request(string url = "http://sonarr:8989") =>
            new AppSyncAppRequest
            {
                Name = "Sonarr",
                Type = AppSyncAppType.Sonarr,
                Url = url,
                ApiKey = AppKey,
                JackettUrl = "http://jackett:9117",
                Enabled = true
            };

        private class FakeArrClient : IArrClient
        {
            public FakeArrClient(IArrClient realClient)
            {
                Type = realClient.Type;
                Categories = realClient.Categories;
            }

            public AppSyncAppType Type { get; }
            public AppSyncCategories Categories { get; }
            public List<AppSyncRemoteIndexer> Remotes { get; } = new List<AppSyncRemoteIndexer>();
            public Func<ArrConnection, Task> OnTest { get; set; }
            public Func<ArrConnection, Task> OnRead { get; set; }
            public Func<AppSyncAction, Task> OnWrite { get; set; }
            public bool HangWrites { get; set; }
            public int Reads { get; private set; }
            public int Writes { get; private set; }
            public ArrConnection LastConnection { get; private set; }
            public string LastJackettKey { get; private set; }

            public AppSyncRemoteIndexer AddRemote(string name, string baseUrl)
            {
                var remote = new AppSyncRemoteIndexer
                {
                    Id = Remotes.Count + 1,
                    Name = name,
                    BaseUrl = baseUrl
                };
                Remotes.Add(remote);
                return remote;
            }

            public Task TestConnectionAsync(ArrConnection connection, CancellationToken cancellationToken = default)
            {
                LastConnection = connection;
                return OnTest?.Invoke(connection) ?? Task.CompletedTask;
            }

            public async Task<List<AppSyncRemoteIndexer>> GetIndexersAsync(ArrConnection connection,
                                                                           CancellationToken cancellationToken = default)
            {
                await ReadAsync(connection);
                return Remotes.ToList();
            }

            public Task<JObject> GetTemplateAsync(ArrConnection connection, CancellationToken cancellationToken = default) =>
                Task.FromResult(new JObject());

            public async Task<int> CreateIndexerAsync(ArrConnection connection, JObject template, AppSyncAction action,
                                                      string jackettApiKey, CancellationToken cancellationToken = default)
            {
                await WriteAsync(action, jackettApiKey, cancellationToken);
                return Apply(AddRemote(action.Name, null), action).Id;
            }

            public async Task UpdateIndexerAsync(ArrConnection connection, AppSyncAction action, string jackettApiKey,
                                                 CancellationToken cancellationToken = default)
            {
                await WriteAsync(action, jackettApiKey, cancellationToken);
                Apply(Remotes.Single(r => r.Id == action.RemoteId), action);
            }

            public async Task DeleteIndexerAsync(ArrConnection connection, AppSyncAction action,
                                                 CancellationToken cancellationToken = default)
            {
                await WriteAsync(action, null, cancellationToken);
                Remotes.RemoveAll(r => r.Id == action.RemoteId);
            }

            private static AppSyncRemoteIndexer Apply(AppSyncRemoteIndexer remote, AppSyncAction action)
            {
                remote.Name = action.NewName ?? remote.Name;
                remote.BaseUrl = action.BaseUrl;
                remote.Categories = action.Categories;
                remote.AnimeCategories = action.AnimeCategories;
                return remote;
            }

            private Task ReadAsync(ArrConnection connection)
            {
                Reads++;
                LastConnection = connection;
                return OnRead?.Invoke(connection) ?? Task.CompletedTask;
            }

            private async Task WriteAsync(AppSyncAction action, string jackettApiKey, CancellationToken cancellationToken)
            {
                Writes++;
                LastJackettKey = jackettApiKey;
                if (HangWrites)
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                if (OnWrite != null)
                    await OnWrite(action);
            }
        }

        private class FakeIndexer : TestWebIndexer
        {
            public override string Id { get; protected set; }
            public override string Name => Id;

            public FakeIndexer(string id, int category)
                : base(LogManager.CreateNullLogger())
            {
                Id = id;
                IsConfigured = true;
                TorznabCaps.Categories.AddCategoryMapping(1, new TorznabCategory(category, "Test"));
            }

            public void SetUnconfigured() => IsConfigured = false;
        }

        private class FakeIndexerManager : IIndexerManagerService, IIndexerConfigurationService
        {
            private readonly List<FakeIndexer> _indexers = new List<FakeIndexer>();

            public void Add(string id, int category) => _indexers.Add(new FakeIndexer(id, category));
            public void Unconfigure(string id) => _indexers.Single(i => i.Id == id).SetUnconfigured();
            public void Clear() => _indexers.Clear();
            public List<IIndexer> GetAllIndexers() => _indexers.ToList<IIndexer>();

            // a file that always exists stands for the saved configuration
            public string BrokenId { get; set; }
            public string GetIndexerConfigFilePath(string indexerId) =>
                indexerId == BrokenId ? typeof(AppSyncServiceTests).Assembly.Location : "missing.json";

            public void Load(IIndexer indexer) => throw new NotImplementedException();
            public void Save(IIndexer indexer, JToken config) => throw new NotImplementedException();
            public void Delete(IIndexer indexer) => throw new NotImplementedException();
            public Task TestIndexer(string name) => throw new NotImplementedException();
            public void DeleteIndexer(string name) => throw new NotImplementedException();
            public IIndexer GetIndexer(string name) => throw new NotImplementedException();
            public IWebIndexer GetWebIndexer(string name) => throw new NotImplementedException();
            public void InitIndexers(List<string> path) => throw new NotImplementedException();
            public void InitMetaIndexers() => throw new NotImplementedException();
        }

        private class FakeConfigurationService : IConfigurationService
        {
            private readonly SerializeService _serializer = new SerializeService();

            public string Json { get; set; }

            public T GetConfig<T>() => Json == null ? default : _serializer.DeSerialise<T>(Json);
            public void SaveConfig<T>(T config) => Json = _serializer.Serialise(config);

            public string GetContentFolder() => throw new NotImplementedException();
            public string GetVersion() => throw new NotImplementedException();
            public string GetIndexerConfigDir() => throw new NotImplementedException();
            public string GetAppDataFolder() => throw new NotImplementedException();
            public string GetSonarrConfigFile() => throw new NotImplementedException();
            public string ApplicationFolder() => throw new NotImplementedException();
            public List<string> GetCardigannDefinitionsFolders() => throw new NotImplementedException();
            public void CreateOrMigrateSettings() => throw new NotImplementedException();
            public void PerformMigration(string oldDirectory) => throw new NotImplementedException();
            public ServerConfig BuildServerConfig(RuntimeSettings runtimeSettings) => throw new NotImplementedException();
        }

        private class FakeProtectionService : IProtectionService
        {
            private const string Prefix = "protected:";

            public string Protect(string plainText) => Prefix + new string(plainText.Reverse().ToArray());

            public string UnProtect(string plainText) =>
                plainText.StartsWith(Prefix)
                    ? new string(plainText.Substring(Prefix.Length).Reverse().ToArray())
                    : throw new CryptographicException("Invalid payload");
        }
    }
}
