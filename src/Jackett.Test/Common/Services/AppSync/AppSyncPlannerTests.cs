using System;
using System.Collections.Generic;
using System.Linq;
using Jackett.Common.Models.Config;
using Jackett.Common.Models.DTO;
using Jackett.Common.Services.AppSync;
using Jackett.Common.Services.Interfaces;
using Newtonsoft.Json;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

namespace Jackett.Test.Common.Services.AppSync
{
    [TestFixture]
    public class AppSyncPlannerTests
    {
        private const string JackettUrl = "http://jackett:9117";
        private const string KeyHash = "hash";

        [TestCase(AppSyncAppType.Sonarr, new[] { 5000, 5060, 8000 })]
        [TestCase(AppSyncAppType.Radarr, new[] { 2000, 2040, 8000 })]
        [TestCase(AppSyncAppType.Lidarr, new[] { 3000, 3010, 3040, 8000 })]
        public void GetAppCategoriesReturnsOnlyTheOnesOfTheApp(AppSyncAppType type, int[] expected)
        {
            var categories = new[]
            {
                100044, 8010, 8000, 6000, 5070, 5060, 5000, 5000, 4000, 3040, 3030, 3020, 3010, 3000, 2040, 2000, 1000
            };

            Assert.AreEqual(expected, AppSyncPlanner.GetAppCategories(App(type), Defaults(type), categories));
        }

        [Test]
        public void UsesTheCategoriesOfTheApp()
        {
            var app = App();
            app.SyncCategories = new List<int> { 5040, 8010 };
            app.SyncAnimeCategories = new List<int> { 5070, 8000 };

            var action = Build(app, new[] { Local("foo", 5000, 5040, 5070, 8000, 8010) }).Actions.Single();

            Assert.AreEqual(new[] { 5040, 8010 }, action.Categories);
            Assert.AreEqual(new[] { 5070, 8000 }, action.AnimeCategories);
        }

        [Test]
        public void OtherIsNotEnoughUnlessItIsTheOnlyOneWanted()
        {
            var locals = new[] { Local("foo", 2000, 8000) };
            var app = App();
            AssertAll(AppSyncActionType.NoMatchingCategories, Build(app, locals));

            app.SyncCategories = new List<int> { 8000 };
            Assert.AreEqual(new[] { 8000 }, Build(app, locals).Actions.Single().Categories);
        }

        [Test]
        public void CreatesMissingIndexer()
        {
            var plan = Build(App(), new[] { Local("Foo", 5000, 5040, 2000) });

            var action = plan.Actions.Single();
            Assert.AreEqual(AppSyncActionType.Create, action.Type);
            Assert.AreEqual("Foo", action.IndexerId);
            Assert.AreEqual("Foo name (Jackett)", action.Name);
            Assert.IsNull(action.RemoteId);
            Assert.AreEqual("http://jackett:9117/api/v2.0/indexers/Foo/results/torznab/", action.BaseUrl);
            Assert.AreEqual(new[] { 5000, 5040 }, action.Categories);
        }

        [Test]
        public void KeepsBasePathOfJackettUrl()
        {
            var app = App();
            app.JackettUrl = "https://example.com/jackett/";

            var action = Build(app, new[] { Local("foo", 5000) }).Actions.Single();

            Assert.AreEqual("https://example.com/jackett/api/v2.0/indexers/foo/results/torznab/", action.BaseUrl);
        }

        [Test]
        public void SkipsIndexerWithoutCategoriesForTheApp()
        {
            AssertAll(AppSyncActionType.NoMatchingCategories, Build(App(), new[] { Local("foo", 2000, 100044) }));
            AssertAll(AppSyncActionType.NoMatchingCategories, Build(App(AppSyncAppType.Lidarr), new[] { Local("foo", 3020, 3030) }));
        }

        [Test]
        public void SkipsIndexerNotConfigured()
        {
            var local = Local("foo", 5000);
            local.IsConfigured = false;

            Assert.IsEmpty(Build(App(), new[] { local }).Actions);
        }

        [Test]
        public void SetsAnimeCategoriesOnlyInSonarr()
        {
            var withAnime = new[] { Local("foo", 5000, 5070) };
            var withoutAnime = new[] { Local("foo", 5000) };
            var movies = new[] { Local("foo", 2000) };

            Assert.AreEqual(new[] { 5070 }, Build(App(), withAnime).Actions.Single().AnimeCategories);
            Assert.IsEmpty(Build(App(), withoutAnime).Actions.Single().AnimeCategories);
            Assert.IsNull(Build(App(AppSyncAppType.Radarr), movies).Actions.Single().AnimeCategories);
        }

        [TestCase("My foo", JackettUrl)]
        // same name as ours, but it belongs to other Jackett instances
        [TestCase("foo name (Jackett)", "http://other:9117")]
        [TestCase("foo name (Jackett)", JackettUrl)]
        [TestCase("foo name (Jackett)", "http://jackett:91170")]
        [TestCase("foo name (Jackett)", "http://jackett:9117/second")]
        public void NeverTouchesIndexerCreatedByUser(string name, string url)
        {
            var remote = Remote(7, "FOO", 5030);
            remote.Name = name;
            remote.BaseUrl = $"{url}/API/v2.0/indexers/FOO/results/torznab/";

            var action = Build(App(), new[] { Local("foo", 5000) }, remote).Actions.Single();
            Assert.AreEqual(AppSyncActionType.AlreadyExists, action.Type);
            Assert.AreEqual("7", action.RemoteId);

            var app = App();
            app.ExcludedIndexers.Add("foo");
            Assert.AreEqual(AppSyncActionType.Excluded, Build(app, new[] { Local("foo", 5000) }, remote).Actions.Single().Type);

            AssertAll(AppSyncActionType.NoMatchingCategories, Build(App(), new[] { Local("bar", 2000) }, remote));
        }

        [Test]
        public void IgnoresIndexersThatAreNotFromJackett()
        {
            var remote = Remote(7, "foo", 5000);
            remote.BaseUrl = null;
            var other = Remote(8, "foo", 5000);
            other.BaseUrl = "https://api.example.com/";

            var action = Build(App(), new[] { Local("foo", 5000) }, remote, other).Actions.Single();

            Assert.AreEqual(AppSyncActionType.Create, action.Type);
        }

        [Test]
        public void SecondSyncDoesNothing()
        {
            var plan = Build(App(Owned("foo", 7)), new[] { Local("foo", 5070, 5000) }, Remote(7, "foo", 5000, 5070));

            AssertAll(AppSyncActionType.UpToDate, plan);
            Assert.IsEmpty(plan.StaleRecords);
        }

        [Test]
        public void UpdatesWhenJackettUrlChanges()
        {
            var app = App(Owned("foo", 7));
            app.JackettUrl = "http://new:9117";

            var action = Build(app, new[] { Local("foo", 5000) }, Remote(7, "foo", 5000)).Actions.Single();

            AssertAction(action, AppSyncActionType.Update, "foo", 7);
            Assert.AreEqual("http://new:9117/api/v2.0/indexers/foo/results/torznab/", action.BaseUrl);
            Assert.AreEqual("http://jackett:9117/api/v2.0/indexers/foo/results/torznab/", action.RemoteBaseUrl);
        }

        [Test]
        public void UpdatesWhenCategoriesChange()
        {
            var action = Build(App(Owned("foo", 7)), new[] { Local("foo", 5000, 5040) }, Remote(7, "foo", 5000))
                         .Actions.Single();

            AssertAction(action, AppSyncActionType.Update, "foo", 7);
            Assert.AreEqual(new[] { 5000, 5040 }, action.Categories);
        }

        [Test]
        public void UpdatesWhenAnimeCategoriesChange()
        {
            var remote = Remote(7, "foo", 5000, 5070);
            remote.AnimeCategories = null;

            var action = Build(App(Owned("foo", 7)), new[] { Local("foo", 5000, 5070) }, remote).Actions.Single();

            AssertAction(action, AppSyncActionType.Update, "foo", 7);
        }

        [Test]
        public void UpdatesWhenApiKeyChanges()
        {
            var record = Owned("foo", 7);
            record.ApiKeyHash = "old";

            var action = Build(App(record), new[] { Local("foo", 5000) }, Remote(7, "foo", 5000)).Actions.Single();

            AssertAction(action, AppSyncActionType.Update, "foo", 7);
        }

        [Test]
        public void KeepsNameChosenByUserInOwnedIndexer()
        {
            var remote = Remote(7, "foo", 5030);
            remote.Name = "Renamed";

            var action = Build(App(Owned("foo", 7)), new[] { Local("foo", 5000) }, remote).Actions.Single();

            AssertAction(action, AppSyncActionType.Update, "foo", 7);
            Assert.AreEqual("Renamed", action.Name);
        }

        [Test]
        public void ChangingTheSuffixRenamesOnlyTheNamesSetByJackett()
        {
            var record = Owned("foo", 7);
            record.Name = "foo name (Jackett)";
            var app = App(record);
            app.NameSuffix = "[J]";
            var locals = new[] { Local("foo", 5000) };
            var remote = Remote(7, "foo", 5000);

            var action = Build(app, locals, remote).Actions.Single();
            AssertAction(action, AppSyncActionType.Update, "foo", 7);
            Assert.AreEqual("foo name [J]", action.NewName);
            Assert.AreEqual("foo name [J]", action.OwnedName);

            remote.Name = "Mine";
            AssertAll(AppSyncActionType.UpToDate, Build(app, locals, remote));

            remote.Name = record.Name = "foo name [J]";
            AssertAll(AppSyncActionType.UpToDate, Build(app, locals, remote));
            Assert.AreEqual("foo name [J]", Build(app, locals).Actions.Single().Name);
        }

        [Test]
        public void RecognizesRenamedIndexer()
        {
            var local = Local("new", 5000);
            local.Replaces = new[] { "old" };

            var owned = Build(App(Owned("old", 7)), new[] { local }, Remote(7, "old", 5000));
            AssertAction(owned.Actions.Single(), AppSyncActionType.Update, "new", 7);
            Assert.IsEmpty(owned.StaleRecords);

            var manual = Remote(8, "old", 5000);
            manual.Name = "Mine";
            AssertAction(Build(App(), new[] { local }, manual).Actions.Single(), AppSyncActionType.AlreadyExists, "new", 8);

            var app = App();
            app.ExcludedIndexers.Add("old");
            Assert.AreEqual(AppSyncActionType.Excluded, Build(app, new[] { local }).Actions.Single().Type);
        }

        [Test]
        public void DoesNotResolveOldIdThatIsStillInUse()
        {
            var local = Local("new", 5000);
            local.Replaces = new[] { "old" };

            var plan = Build(App(Owned("old", 7), Owned("new", 8)), new[] { local, Local("old", 5000) },
                             Remote(7, "old", 5000), Remote(8, "new", 5000));

            AssertAll(AppSyncActionType.UpToDate, plan);
        }

        [Test]
        public void DeletesOwnedIndexerNoLongerConfigured()
        {
            var local = Local("foo", 5000);
            local.IsConfigured = false;

            var action = Build(App(Owned("foo", 7)), new[] { local }, Remote(7, "foo", 5000)).Actions.Single();

            AssertAction(action, AppSyncActionType.Delete, "foo", 7);
        }

        [Test]
        public void KeepsOwnedIndexerThatCouldNotBeLoaded()
        {
            var local = Local("foo", 5000);
            local.IsConfigured = false;
            local.HasSavedConfig = true;

            Assert.IsEmpty(Build(App(Owned("foo", 7)), new[] { local }, Remote(7, "foo", 5000)).Actions);
            Assert.IsEmpty(Build(App(), new[] { local }).Actions);
        }

        [Test]
        public void DeletesOwnedIndexerWhenExcluded()
        {
            var app = App(Owned("foo", 7));
            app.ExcludedIndexers.Add("FOO");

            var action = Build(app, new[] { Local("foo", 5000) }, Remote(7, "foo", 5000)).Actions.Single();

            AssertAction(action, AppSyncActionType.Delete, "foo", 7);
            Assert.AreEqual("http://jackett:9117/api/v2.0/indexers/foo/results/torznab/", action.RemoteBaseUrl);
        }

        [Test]
        public void ReportsExcludedIndexersOnlyIfTheyAreConfigured()
        {
            var app = App();
            app.ExcludedIndexers.AddRange(new[] { "foo", "bar", "missing" });
            var unconfigured = Local("bar", 5000);
            unconfigured.IsConfigured = false;

            var actions = Build(app, new[] { Local("foo", 5000), unconfigured, Local("wanted", 5000) }).Actions;

            Assert.AreEqual(new[] { AppSyncActionType.Create, AppSyncActionType.Excluded }, actions.Select(a => a.Type));
            Assert.AreEqual("foo", actions[1].IndexerId);
            Assert.AreEqual("foo name", actions[1].Name);
            Assert.IsNull(actions[1].RemoteId);
        }

        [Test]
        public void DeletesOnlyTheOwnedIndexerThatLosesItsCategories()
        {
            var manual = Remote(1, "foo", 5000);

            var plan = Build(App(Owned("foo", 7)), new[] { Local("foo", 2000) }, manual, Remote(7, "foo", 5000));

            AssertAction(plan.Actions.Single(), AppSyncActionType.Delete, "foo", 7);
        }

        [Test]
        public void AnimeCategoriesAreEnough()
        {
            var app = App();
            app.SyncCategories = new List<int> { 5030, 5040 };

            var action = Build(app, new[] { Local("foo", 5000, 5070, 8000) }).Actions.Single();

            Assert.AreEqual(AppSyncActionType.Create, action.Type);
            Assert.IsEmpty(action.Categories);
            Assert.AreEqual(new[] { 5070 }, action.AnimeCategories);

            app.SyncAnimeCategories = new List<int> { 5070, 8000 };
            AssertAll(AppSyncActionType.NoMatchingCategories, Build(app, new[] { Local("foo", 5000, 8000) }));
        }

        [TestCase(null, null, false)]
        [TestCase(1, 1.5, false)]
        [TestCase(5, null, true)]
        [TestCase(null, 2.0, true)]
        public void UpdatesWhenTheManagedSettingsChange(int? minimumSeeders, double? seedRatio, bool isUpdate)
        {
            var app = App(Owned("foo", 7));
            app.IndexerSettings = new AppSyncIndexerSettings
            {
                MinimumSeeders = minimumSeeders,
                SeedRatio = seedRatio
            };
            var remote = Remote(7, "foo", 5000);
            remote.Settings = new AppSyncIndexerSettings { MinimumSeeders = 1, SeedRatio = 1.5 };

            var action = Build(app, new[] { Local("foo", 5000) }, remote).Actions.Single();

            AssertAction(action, isUpdate ? AppSyncActionType.Update : AppSyncActionType.UpToDate, "foo", 7);
            Assert.AreSame(app.IndexerSettings, action.Settings);
        }

        [Test]
        public void ManagesTheOldestOfSeveralOwnedIndexers()
        {
            var plan = Build(App(Owned("foo", 10), Owned("foo", 9)), new[] { Local("foo", 5000) },
                             Remote(10, "foo", 5000), Remote(9, "foo", 5000));

            AssertAction(plan.Actions.Single(), AppSyncActionType.UpToDate, "foo", 9);
        }

        [Test]
        public void RecreatesOwnedIndexerDeletedInTheApp()
        {
            var record = Owned("foo", 7);

            var plan = Build(App(record), new[] { Local("foo", 5000) });

            Assert.AreEqual(AppSyncActionType.Create, plan.Actions.Single().Type);
            Assert.AreSame(record, plan.StaleRecords.Single());
        }

        [Test]
        public void ForgetsOwnedIndexerThatPointsToSomethingElse()
        {
            var record = Owned("foo", 7);
            var remote = Remote(7, "bar", 5000);
            remote.Name = "Edited by the user";

            var plan = Build(App(record), new[] { Local("other", 2000) }, remote);

            AssertAll(AppSyncActionType.NoMatchingCategories, plan);
            Assert.AreSame(record, plan.StaleRecords.Single());
        }

        [Test]
        public void ChecksTheNameWhenOwnershipNeedsConfirmation()
        {
            var record = Owned("foo", 7);
            record.NeedsConfirmation = true;
            var locals = new[] { Local("foo", 5000) };
            var remote = Remote(7, "foo", 5000);

            Assert.IsEmpty(Build(App(record), locals, remote).StaleRecords);

            remote.Name = "Mine";
            var plan = Build(App(record), locals, remote);
            AssertAction(plan.Actions.Single(), AppSyncActionType.AlreadyExists, "foo", 7);
            Assert.AreSame(record, plan.StaleRecords.Single());
        }

        [Test]
        public void DoesNotTakeIndexersOfAnotherJackettWhenOwnershipNeedsConfirmation()
        {
            var record = Owned("foo", 7);
            record.NeedsConfirmation = true;
            var locals = new[] { Local("foo", 5000) };
            var remote = Remote(7, "foo", 5000);
            remote.BaseUrl = "http://another:9117/api/v2.0/indexers/foo/results/torznab/";

            var plan = Build(App(record), locals, remote);
            AssertAction(plan.Actions.Single(), AppSyncActionType.AlreadyExists, "foo", 7);
            Assert.AreSame(record, plan.StaleRecords.Single());

            // the address of this Jackett before changing it
            record.BaseUrl = remote.BaseUrl;
            AssertAction(Build(App(record), locals, remote).Actions.Single(), AppSyncActionType.Update, "foo", 7);
        }

        [Test]
        public void ManagesRecordedIndexerWhenThereAreDuplicates()
        {
            var manual = Remote(1, "foo", 5000);
            manual.Name = "Mine";
            var remotes = new[] { manual, Remote(2, "foo", 5000), Remote(7, "foo", 5000) };

            AssertAll(AppSyncActionType.UpToDate, Build(App(Owned("foo", 7)), new[] { Local("foo", 5000) }, remotes));
        }

        [Test]
        public void DoesNothingWhenNoIndexersAreLoaded()
        {
            var plan = Build(App(Owned("foo", 7)), Array.Empty<AppSyncLocalIndexer>(), Remote(7, "foo", 5000));

            Assert.IsEmpty(plan.Actions);
            Assert.IsEmpty(plan.StaleRecords);
        }

        [Test]
        public void ConfigSurvivesSerialization()
        {
            var config = new AppSyncConfig { Apps = { App(Owned("foo", 7)) } };
            config.Apps[0].ExcludedIndexers.Add("bar");

            var json = JsonConvert.SerializeObject(config);
            var app = JsonConvert.DeserializeObject<AppSyncConfig>(json).Apps.Single();

            StringAssert.Contains("\"Sonarr\"", json);
            Assert.AreEqual(AppSyncAppType.Sonarr, app.Type);
            Assert.AreEqual(new[] { "bar" }, app.ExcludedIndexers);
            Assert.AreEqual("7", app.OwnedIndexers.Single().RemoteId);
        }

        private static void AssertAction(AppSyncAction action, AppSyncActionType type, string indexerId, int remoteId)
        {
            Assert.AreEqual(type, action.Type);
            Assert.AreEqual(indexerId, action.IndexerId);
            Assert.AreEqual(remoteId.ToString(), action.RemoteId);
        }

        private static void AssertAll(AppSyncActionType type, AppSyncPlan plan)
        {
            Assert.IsNotEmpty(plan.Actions);
            Assert.IsTrue(plan.Actions.All(a => a.Type == type));
        }

        private static AppSyncPlan Build(AppSyncApp app, IReadOnlyCollection<AppSyncLocalIndexer> loaded,
                                         params AppSyncRemoteIndexer[] remotes) =>
            AppSyncPlanner.BuildPlan(app, Defaults(app.Type), loaded, remotes, KeyHash);

        private static AppSyncCategories Defaults(AppSyncAppType type) =>
            new IAppSyncClient[]
                { new SonarrClient(new RuntimeSettings()), new RadarrClient(new RuntimeSettings()), new LidarrClient(new RuntimeSettings()) }
                .Single(c => c.Type == type).Categories;

        private static AppSyncApp App(params AppSyncOwnedIndexer[] owned) => App(AppSyncAppType.Sonarr, owned);

        private static AppSyncApp App(AppSyncAppType type, params AppSyncOwnedIndexer[] owned) =>
            new AppSyncApp
            {
                Type = type,
                JackettUrl = JackettUrl,
                OwnedIndexers = owned.ToList()
            };

        private static AppSyncOwnedIndexer Owned(string indexerId, int remoteId) =>
            new AppSyncOwnedIndexer
            {
                IndexerId = indexerId,
                RemoteId = remoteId.ToString(),
                Name = Remote(remoteId, indexerId).Name,
                ApiKeyHash = KeyHash
            };

        private static AppSyncLocalIndexer Local(string id, params int[] categories) =>
            new AppSyncLocalIndexer
            {
                Id = id,
                Name = id + " name",
                IsConfigured = true,
                Categories = categories
            };

        private static AppSyncRemoteIndexer Remote(int remoteId, string indexerId, params int[] categories) =>
            new AppSyncRemoteIndexer
            {
                Id = remoteId.ToString(),
                Name = indexerId + " name (Jackett)",
                BaseUrl = $"{JackettUrl}/api/v2.0/indexers/{indexerId}/results/torznab/",
                Categories = categories.Where(c => c != 5070).ToList(),
                AnimeCategories = categories.Where(c => c == 5070).ToList()
            };
    }
}
