using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Jackett.Common.Indexers.Definitions;
using Jackett.Common.Models;
using Jackett.Common.Models.IndexerConfig.Bespoke;
using Jackett.Common.Utils.Clients;
using Jackett.Test.TestHelpers;
using Newtonsoft.Json;
using NLog;
using NUnit.Framework;
using WebRequest = Jackett.Common.Utils.Clients.WebRequest;

namespace Jackett.Test.Common.Indexers
{
    [TestFixture]
    public class AnilibriaTests
    {
        private const string ApiBase = "https://aniliberty.top/api/v1/";

        private sealed class FakeWebClient : TestWebClient
        {
            private readonly Dictionary<string, string> _responses = new Dictionary<string, string>();
            public List<string> RequestedUrls { get; } = new List<string>();

            public void Register(string url, string content) => _responses[url] = content;

            public override Task<WebResult> GetResultAsync(WebRequest request)
            {
                RequestedUrls.Add(request.Url);
                if (!_responses.TryGetValue(request.Url, out var content))
                    throw new Exception($"Unexpected URL: {request.Url}");
                return Task.FromResult(new WebResult
                {
                    Request = request,
                    Status = HttpStatusCode.OK,
                    ContentString = content,
                    ContentBytes = Encoding.UTF8.GetBytes(content)
                });
            }
        }

        private sealed class TestAnilibria : Anilibria
        {
            public TestAnilibria(FakeWebClient client)
                : base(null, client, LogManager.GetCurrentClassLogger(), null, new TestCacheService()) { }

            public override void SaveConfig() { }

            public void Configure(bool addRussianToTitle = false, bool addSeasonToTitle = false, bool englishTitleOnly = false)
            {
                var config = (ConfigurationDataAnilibria)configData;
                config.AddRussianToTitle.Value = addRussianToTitle;
                config.AddSeasonToTitle.Value = addSeasonToTitle;
                config.EnglishTitleOnly.Value = englishTitleOnly;
                IsConfigured = true;
            }
        }

        private static string SearchUrl(string query) => $"{ApiBase}app/search/releases?query={Uri.EscapeDataString(query)}";

        private static string ReleaseListUrl(params long[] ids) =>
            $"{ApiBase}anime/releases/list?ids={string.Join(",", ids)}&include=torrents&limit=50";

        private static string SearchResults(params (long id, string main, string english, string alias)[] releases) =>
            JsonConvert.SerializeObject(releases.Select(r => new
            {
                id = r.id,
                name = new { main = r.main, english = r.english, alternative = (string)null },
                alias = r.alias
            }));

        private static string SearchResults(params (long id, string main, string english, string alias, string type)[] releases) =>
            JsonConvert.SerializeObject(releases.Select(r => new
            {
                id = r.id,
                type = r.type == null ? null : new { value = r.type },
                name = new { main = r.main, english = r.english, alternative = (string)null },
                alias = r.alias
            }));

        private static string Torrent(
            string label,
            string type,
            string main,
            string english,
            string alias,
            string hash,
            string poster = "/storage/poster.jpg",
            long size = 123456,
            long seeders = 10,
            long leechers = 2,
            long grabs = 3,
            int year = 2026,
            string updatedAt = "2026-03-31T10:38:46+00:00",
            string createdAt = "2026-01-01T00:00:00+00:00")
        {
            var torrent = new
            {
                hash,
                label,
                size,
                seeders,
                leechers,
                completed_times = grabs,
                updated_at = updatedAt,
                created_at = createdAt,
                release = new
                {
                    type = type == null ? (object)null : new { value = type },
                    year,
                    name = new { main, english, alternative = (string)null },
                    alias,
                    poster = poster == null ? (object)null : new { src = poster }
                }
            };
            return JsonConvert.SerializeObject(torrent);
        }

        private static string Torrents(params string[] torrents) => "[" + string.Join(",", torrents) + "]";

        private static string ReleaseListResponse(params (long id, string torrents)[] releases) =>
            "{\"data\":[" + string.Join(",", releases.Select(r => $"{{\"id\":{r.id},\"torrents\":{r.torrents}}}")) + "]}";

        private static string BulkTorrents(params string[] torrents) => "{\"data\":[" + string.Join(",", torrents) + "]}";

        [TestCase(null, "S01", "")]
        [TestCase("Sousou no Frieren 2nd Season - AniLiberty.TOP [WEB-DL 1080p][AVC][1-10]", "S02", "E01-E10")]
        [TestCase("JUJUTSU KAISEN Season 2 - AniLiberty.TOP [WEBRip 1080p][AVC][1-23]", "S02", "E01-E23")]
        [TestCase("Quanzhi Gaoshou 3 - AniLiberty.TOP [WEBRip 1080p][AVC][1-17]", "S03", "E01-E17")]
        [TestCase("Overlord IV - AniLiberty.TOP [WEBRip 1080p][AVC][1-13]", "S04", "E01-E13")]
        [TestCase("Mob Psycho 100 III - AniLiberty.TOP [WEBRip 1080p][AVC][1-12]", "S03", "E01-E12")]
        [TestCase("Mob Psycho 100 2 - AniLiberty.TOP [WEBRip 720p][AVC][1-13]", "S02", "E01-E13")]
        [TestCase("Mob Psycho 100 - AniLiberty.TOP [HDTVRip 720p][AVC][1-12]", "S01", "E01-E12")]
        [TestCase("86 - AniLiberty.TOP [WEBRip 1080p][AVC][1-12]", "S01", "E01-E12")]
        [TestCase("Diamond no Ace- Act II Second Season Part 2 - AniLiberty.TOP [WEB-DL 1080p][AVC][1-12]", "S02", "E01-E12")]
        [TestCase("Show Part 2 - AniLiberty.TOP [WEB-DL 1080p][AVC][1-12]", "S01", "E01-E12")]
        [TestCase("Show 2 - AniLiberty.TOP [WEB-DL 1080p][AVC][1-12]", "S02", "E01-E12")]
        [TestCase("One Punch Man 3nd Season - AniLiberty.TOP [WEB-DL 1080p][AVC][0-12]", "S03", "E00-E12")]
        [TestCase("One Punch Man 2nd Season. Episode Zero - AniLiberty.TOP [HDTVRip 1080p][AVC][0-0]", "S02", "E00")]
        [TestCase("Violet Evergarden Special - AniLiberty.TOP [BDRip 1080p][AVC][Спешл]", "S01", "")]
        [TestCase("Queen's Blade- Grimoire - AniLiberty.TOP [BDRip 720p][AVC][OVA 1-2]", "S01", "E01-E02")]
        [TestCase("Plunderer (SP) - AniLiberty.TOP [WEBRip 1080p][AVC][1-2]", "S01", "E01-E02")]
        [TestCase("Overlord - AniLiberty.TOP [HDTVRip 720p][AVC][SP1-5]", "S01", "E01-E05")]
        [TestCase("Musaigen no Phantom World Special - AniLiberty.TOP [BDRip 1080p][AVC][Спешл (14)]", "S01", "E14")]
        [TestCase("Re- Zero kara Hajimeru Break Time - AniLiberty.TOP [HDTVRip 720p][AVC][1‑5]", "S01", "E01-E05")]
        [TestCase("Some Show - AniLiberty.TOP [WEB-DL 1080p][HEVC]", "S01", "")]
        [TestCase("Kaguya-sama [TV] 2nd Season - AniLiberty.TOP [WEB-DL 1080p][AVC][1-12]", "S02", "E01-E12")]
        [TestCase("Фрирен 2 сезон - AniLiberty.TOP [WEBRip 1080p][AVC][1-10]", "S02", "E01-E10")]
        public void ParseSeasonEpisodesHandlesLabelVariants(string label, string expectedSeason, string expectedEpisodes)
        {
            var (season, episodes) = Anilibria.ParseSeasonEpisodes(label);

            season.Should().Be(expectedSeason);
            episodes.Should().Be(expectedEpisodes);
        }

        [Test]
        public async Task SearchMapsTvAndMovieReleasesAndFiltersUnrelatedResults()
        {
            var client = new FakeWebClient();
            client.Register(SearchUrl("магическая битва"), SearchResults(
                (100, "Магическая битва 2", "JUJUTSU KAISEN Season 2", "jujutsu-kaisen-season-2"),
                (101, "Магическая ремесленница Далия не унывает!", "Madougushi Dahliya wa Utsumukanai", "madougushi-dahliya-wa-utsumukanai"),
                (102, "Магическая битва 0 Фильм", "Jujutsu Kaisen 0 Movie", "jujutsu-kaisen-0-movie")));
            client.Register(ReleaseListUrl(100, 102), ReleaseListResponse(
                (100, Torrents(
                    Torrent(
                        "JUJUTSU KAISEN Season 2 - AniLiberty.TOP [WEBRip 1080p][HEVC][1-23]",
                        "TV",
                        "Магическая битва 2",
                        "JUJUTSU KAISEN Season 2",
                        "jujutsu-kaisen-season-2",
                        "hash100"),
                    Torrent(
                        "JUJUTSU KAISEN Season 2 - AniLiberty.TOP [WEBRip 1080p][AVC][1-23]",
                        "TV",
                        "Магическая битва 2",
                        "JUJUTSU KAISEN Season 2",
                        "jujutsu-kaisen-season-2",
                        "hash100b"))),
                (102, Torrents(Torrent(
                    "Jujutsu Kaisen 0 Movie - AniLiberty.TOP [BDRip 1080p][AVC][Фильм]",
                    "MOVIE",
                    "Магическая битва 0 Фильм",
                    "Jujutsu Kaisen 0 Movie",
                    "jujutsu-kaisen-0-movie",
                    "hash102",
                    poster: "https://cdn.example.com/poster.jpg",
                    year: 2021)))));

            var indexer = new TestAnilibria(client);
            indexer.Configure(addSeasonToTitle: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search", SearchTerm = "магическая битва" }, false);
            var releases = result.Releases.ToList();

            releases.Should().HaveCount(3);
            client.RequestedUrls.Should().Equal(SearchUrl("магическая битва"), ReleaseListUrl(100, 102));

            var tv = releases.Single(r => r.InfoHash == "hash100");
            tv.Title.Should().Be("Магическая битва 2 / S02E01-E23 JUJUTSU KAISEN Season 2 - AniLiberty.TOP [WEBRip 1080p][HEVC][1-23]");
            tv.Category.Should().Contain(TorznabCatType.TVAnime.ID);
            tv.Category.Should().NotContain(TorznabCatType.Movies.ID);
            tv.Seeders.Should().Be(10);
            tv.Peers.Should().Be(12);
            tv.Guid.Should().Be(new Uri($"{ApiBase}anime/torrents/hash100"));
            tv.Link.Should().Be(new Uri($"{ApiBase}anime/torrents/hash100/file"));
            tv.Details.Should().Be(new Uri("https://aniliberty.top/anime/releases/release/jujutsu-kaisen-season-2"));
            tv.Poster.Should().Be(new Uri("https://aniliberty.top/storage/poster.jpg"));

            var tvAvc = releases.Single(r => r.InfoHash == "hash100b");
            tvAvc.Guid.Should().Be(new Uri($"{ApiBase}anime/torrents/hash100b"));
            tvAvc.Guid.Should().NotBe(tv.Guid);

            var movie = releases.Single(r => r.InfoHash == "hash102");
            movie.Title.Should().Be("Магическая битва 0 Фильм / Jujutsu Kaisen 0 Movie - AniLiberty.TOP [BDRip 1080p][AVC][Фильм]");
            movie.Category.Should().Contain(TorznabCatType.Movies.ID);
            movie.Category.Should().NotContain(TorznabCatType.TVAnime.ID);
            movie.Poster.Should().Be(new Uri("https://cdn.example.com/poster.jpg"));
        }

        [Test]
        public async Task SearchMatchesYoAndYeTokensAndFiltersUnrelatedResults()
        {
            var client = new FakeWebClient();
            client.Register(SearchUrl("О моем перерождении в меч"), SearchResults(
                (9276, "О моём перерождении в меч", "Tensei Shitara Ken Deshita", "tensei-shitara-ken-deshita"),
                (10297, "О моём перерождении в меч 2", "Tensei Shitara Ken Deshita 2nd Season", "tensei-shitara-ken-deshita-2nd-season"),
                (8950, "О моём перерождении в слизь. Дневник слизи-попаданца", "Tensei Slime", "tensei-slime")));
            client.Register(ReleaseListUrl(9276, 10297), ReleaseListResponse(
                (9276, Torrents(Torrent(
                    "Tensei Shitara Ken Deshita - AniLiberty.TOP [WEBRip 1080p][HEVC][1-12]",
                    "TV",
                    "О моём перерождении в меч",
                    "Tensei Shitara Ken Deshita",
                    "tensei-shitara-ken-deshita",
                    "hash9276"))),
                (10297, Torrents(Torrent(
                    "Tensei Shitara Ken Deshita 2nd Season - AniLiberty.TOP [WEB-DL 1080p][HEVC][1-12]",
                    "TV",
                    "О моём перерождении в меч 2",
                    "Tensei Shitara Ken Deshita 2nd Season",
                    "tensei-shitara-ken-deshita-2nd-season",
                    "hash10297")))));

            var indexer = new TestAnilibria(client);
            indexer.Configure(addSeasonToTitle: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search", SearchTerm = "О моем перерождении в меч" }, false);
            var releases = result.Releases.ToList();

            releases.Select(r => r.InfoHash).Should().BeEquivalentTo(new[] { "hash9276", "hash10297" });
            client.RequestedUrls.Should().Equal(SearchUrl("О моем перерождении в меч"), ReleaseListUrl(9276, 10297));
        }

        [TestCase(5070, "hash100")]
        [TestCase(2000, "hash102")]
        public async Task CategoryPreFilterSkipsIrrelevantReleasesBeforeFetchingTorrents(int categoryId, string expectedHash)
        {
            var client = new FakeWebClient();
            client.Register(SearchUrl("магическая битва"), SearchResults(
                (100, "Магическая битва 2", "JUJUTSU KAISEN Season 2", "jujutsu-kaisen-season-2", "TV"),
                (102, "Магическая битва 0 Фильм", "Jujutsu Kaisen 0 Movie", "jujutsu-kaisen-0-movie", "MOVIE")));
            client.Register(ReleaseListUrl(100), ReleaseListResponse((100, Torrents(Torrent(
                "JUJUTSU KAISEN Season 2 - AniLiberty.TOP [WEBRip 1080p][HEVC][1-23]",
                "TV",
                "Магическая битва 2",
                "JUJUTSU KAISEN Season 2",
                "jujutsu-kaisen-season-2",
                "hash100")))));
            client.Register(ReleaseListUrl(102), ReleaseListResponse((102, Torrents(Torrent(
                "Jujutsu Kaisen 0 Movie - AniLiberty.TOP [BDRip 1080p][AVC][Фильм]",
                "MOVIE",
                "Магическая битва 0 Фильм",
                "Jujutsu Kaisen 0 Movie",
                "jujutsu-kaisen-0-movie",
                "hash102")))));

            var indexer = new TestAnilibria(client);
            indexer.Configure(addSeasonToTitle: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery
            {
                QueryType = "search",
                SearchTerm = "магическая битва",
                Categories = new[] { categoryId }
            }, false);

            var release = result.Releases.Single();
            release.InfoHash.Should().Be(expectedHash);
            client.RequestedUrls.Should().Contain(ReleaseListUrl(expectedHash == "hash100" ? 100 : 102));
            client.RequestedUrls.Should().NotContain(ReleaseListUrl(expectedHash == "hash100" ? 102 : 100));
        }

        [Test]
        public async Task SearchIgnoresOneLetterStopwordsInTokenFilter()
        {
            var client = new FakeWebClient();
            client.Register(SearchUrl("о меч в другом"), SearchResults(
                (200, "Меч в другом мире", "Sword in Another World", "sword-in-another-world"),
                (201, "Меч в ином измерении", "Sword in Another Dimension", "sword-in-another-dimension")));
            client.Register(ReleaseListUrl(200), ReleaseListResponse((200, Torrents(Torrent(
                "Sword in Another World - AniLiberty.TOP [WEBRip 1080p][AVC][1-12]",
                "TV",
                "Меч в другом мире",
                "Sword in Another World",
                "sword-in-another-world",
                "hash200")))));

            var indexer = new TestAnilibria(client);
            indexer.Configure(addSeasonToTitle: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search", SearchTerm = "о меч в другом" }, false);

            result.Releases.Should().ContainSingle().Which.InfoHash.Should().Be("hash200");
            client.RequestedUrls.Should().Equal(SearchUrl("о меч в другом"), ReleaseListUrl(200));
        }

        [Test]
        public async Task SearchDecodesHtmlEntitiesAndEnglishTitleOnlyDoesNotDuplicateTitle()
        {
            var client = new FakeWebClient();
            client.Register(SearchUrl("queen"), SearchResults(
                (5, "Клинок королевы: Гримуар", "Queen&#039;s Blade: Grimoire", "queen-s-blade-grimoire")));
            client.Register(ReleaseListUrl(5), ReleaseListResponse((5, Torrents(Torrent(
                "Queen&#039;s Blade- Grimoire - AniLiberty.TOP [BDRip 720p][AVC][OVA 1-2]",
                "OVA",
                "Клинок королевы: Гримуар",
                "Queen&#039;s Blade: Grimoire",
                "queen-s-blade-grimoire",
                "hash5",
                poster: null)))));

            var indexer = new TestAnilibria(client);
            indexer.Configure(addRussianToTitle: true, addSeasonToTitle: true, englishTitleOnly: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search", SearchTerm = "queen" }, false);
            var release = result.Releases.Single();

            release.Title.Should().Be("S01E01-E02 Queen's Blade- Grimoire - AniLiberty.TOP [BDRip 720p][AVC][OVA 1-2] RUS");
            release.Poster.Should().BeNull();
        }

        [Test]
        public async Task SearchFallsBackToSanitizedQueryWhenOriginalReturnsNoResults()
        {
            var client = new FakeWebClient();
            client.Register(SearchUrl("Re:Zero"), "[]");
            client.Register(SearchUrl("ReZero"), SearchResults(
                (7, "Re: Перерыв с нуля", "Re: Zero kara Hajimeru Break Time", "re-zero-kara-hajimeru-break-time")));
            client.Register(ReleaseListUrl(7), ReleaseListResponse((7, Torrents(Torrent(
                "Re- Zero kara Hajimeru Break Time - AniLiberty.TOP [TVRip 720p][AVC][1-5]",
                "TV",
                "Re: Перерыв с нуля",
                "Re: Zero kara Hajimeru Break Time",
                "re-zero-kara-hajimeru-break-time",
                "hash7")))));

            var indexer = new TestAnilibria(client);
            indexer.Configure(addSeasonToTitle: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search", SearchTerm = "Re:Zero" }, false);

            result.Releases.Should().ContainSingle();
            client.RequestedUrls.Should().Contain(SearchUrl("Re:Zero"));
            client.RequestedUrls.Should().Contain(SearchUrl("ReZero"));
        }

        [TestCase(2, "10", "hash9542")]
        [TestCase(2, null, "hash9542")]
        [TestCase(2, "11", null)]
        [TestCase(1, "5", "hash8800")]
        [TestCase(null, "28", "hash8800")]
        public async Task TvSearchFiltersBySeasonEpisodeAndUsesSearchTermWithoutSuffix(int? season, string episode, string expectedHash)
        {
            var client = new FakeWebClient();
            client.Register(SearchUrl("фрирен"), SearchResults(
                (9542, "Провожающая в последний путь Фрирен 2", "Sousou no Frieren 2nd Season", "sousou-no-frieren-2nd-season"),
                (8800, "Провожающая в последний путь Фрирен", "Sousou no Frieren", "sousou-no-frieren")));
            client.Register(ReleaseListUrl(9542, 8800), ReleaseListResponse(
                (9542, Torrents(Torrent(
                    "Sousou no Frieren 2nd Season - AniLiberty.TOP [WEB-DL 1080p][AVC][1-10]",
                    "TV",
                    "Провожающая в последний путь Фрирен 2",
                    "Sousou no Frieren 2nd Season",
                    "sousou-no-frieren-2nd-season",
                    "hash9542"))),
                (8800, Torrents(Torrent(
                    "Sousou no Frieren - AniLiberty.TOP [WEBRip 1080p][HEVC][1-28]",
                    "TV",
                    "Провожающая в последний путь Фрирен",
                    "Sousou no Frieren",
                    "sousou-no-frieren",
                    "hash8800")))));

            var indexer = new TestAnilibria(client);
            indexer.Configure(addSeasonToTitle: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery
            {
                QueryType = "tvsearch",
                SearchTerm = "фрирен",
                Season = season,
                Episode = episode
            }, false);

            var releases = result.Releases.ToList();
            if (expectedHash == null)
                releases.Should().BeEmpty();
            else
                releases.Should().ContainSingle().Which.InfoHash.Should().Be(expectedHash);

            client.RequestedUrls.Should().Contain(SearchUrl("фрирен"));
            client.RequestedUrls.Should().NotContain(SearchUrl("фрирен S02E10"));
        }

        [Test]
        public async Task HandlesNullValuesAndFallsBackToCreatedAt()
        {
            const string releaseJson = "[" +
                                       "null," +
                                       "{\"hash\":\"null-release\",\"release\":null}," +
                                       "{\"hash\":\"null-name\",\"label\":null,\"release\":{\"name\":null}}," +
                                       "{\"hash\":\"hash5\",\"label\":null,\"size\":1,\"seeders\":null,\"leechers\":null," +
                                       "\"completed_times\":null,\"created_at\":\"2026-01-02T03:04:05Z\",\"updated_at\":null," +
                                       "\"release\":{\"type\":null,\"year\":null,\"name\":{\"main\":\"Название\",\"english\":null}," +
                                       "\"alias\":null,\"poster\":null}}" +
                                       "]";
            var client = new FakeWebClient();
            client.Register(SearchUrl("nulls"), "[null,{\"id\":5,\"name\":null,\"alias\":null}]");
            client.Register(ReleaseListUrl(5), ReleaseListResponse((5, releaseJson)));

            var indexer = new TestAnilibria(client);
            indexer.Configure(addSeasonToTitle: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search", SearchTerm = "nulls" }, false);
            var release = result.Releases.Single();

            release.Title.Should().Be("Название");
            release.InfoHash.Should().Be("hash5");
            release.Category.Should().Contain(TorznabCatType.TVAnime.ID);
            release.Poster.Should().BeNull();
            release.Seeders.Should().BeNull();
            release.Peers.Should().Be(0);
            release.Grabs.Should().BeNull();
            release.PublishDate.ToUniversalTime().Should().Be(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        }

        [Test]
        public async Task LatestReleasesUseSingleBulkRequestAndFallbackToTvCategory()
        {
            var client = new FakeWebClient();
            client.Register($"{ApiBase}anime/torrents?limit=15", BulkTorrents(
                Torrent(
                    "Sousou no Frieren 2nd Season - AniLiberty.TOP [WEB-DL 1080p][HEVC][1-10]",
                    "TV",
                    "Провожающая в последний путь Фрирен 2",
                    "Sousou no Frieren 2nd Season",
                    "sousou-no-frieren-2nd-season",
                    "hash1"),
                Torrent(
                    "Gundam- GQuuuuuuX - AniLiberty.TOP [WEBRip 1080p][AVC][1-12]",
                    null,
                    "Мобильный воин Гандам: GQuuuuuuX",
                    "Kidou Senshi Gundam: GQuuuuuuX",
                    "kidou-senshi-gundam-gquuuuuux",
                    "hash2"),
                Torrent(
                    "Some Recap - AniLiberty.TOP [WEBRip 1080p][AVC][1-12]",
                    "RECAP",
                    "Некий пересказ",
                    "Some Recap",
                    "some-recap",
                    "hash3"),
                Torrent(
                    "Broken Release - AniLiberty.TOP [WEBRip 1080p][AVC][1-1]",
                    "TV",
                    "Битый релиз",
                    "Broken Release",
                    "broken-release",
                    null)));

            var indexer = new TestAnilibria(client);
            indexer.Configure(addSeasonToTitle: true);

            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "search" }, false);
            var releases = result.Releases.ToList();

            releases.Should().HaveCount(3);
            client.RequestedUrls.Should().ContainSingle().Which.Should().Be($"{ApiBase}anime/torrents?limit=15");
            releases.Single(r => r.InfoHash == "hash1").Title
                .Should().Be("Провожающая в последний путь Фрирен 2 / S02E01-E10 Sousou no Frieren 2nd Season - AniLiberty.TOP [WEB-DL 1080p][HEVC][1-10]");
            releases.Single(r => r.InfoHash == "hash2").Category.Should().Contain(TorznabCatType.TVAnime.ID);
            releases.Single(r => r.InfoHash == "hash3").Category.Should().Contain(TorznabCatType.TVAnime.ID);
        }
    }
}
