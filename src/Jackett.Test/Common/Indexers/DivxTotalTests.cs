using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Jackett.Common.Indexers.Definitions;
using Jackett.Common.Models;
using Jackett.Test.TestHelpers;
using NLog;
using NUnit.Framework;

namespace Jackett.Test.Common.Indexers
{
    [TestFixture]
    public class DivxTotalTests
    {
        private const string SiteLink = "https://divxtotal.foo/";

        private TestWebClient _webClient;
        private DivxTotal _indexer;

        [SetUp]
        public void SetUp()
        {
            _webClient = new TestWebClient();
            _webClient.RegisterRequestCallback(SiteLink + "series/me-llamo-earl/", "DivxTotal/series-earl.html");
            _webClient.RegisterRequestCallback(SiteLink + "series/frisco-king/", "DivxTotal/series-old-layout.html");
            _indexer = new DivxTotal(null, _webClient, LogManager.GetCurrentClassLogger(), null, new TestCacheService());
        }

        [Test]
        public async Task TestSearchReturnsTheEpisodesOfASeriesAsync()
        {
            _webClient.RegisterRequestCallback(SiteLink + "page/1/?s=Earl", "DivxTotal/search-earl.html");

            var result = await _indexer.ResultsForQuery(new TorznabQuery { QueryType = "search", SearchTerm = "Earl" }, false);
            var releases = result.Releases.ToList();

            // the episode without a download link is skipped, and the rest of the series is kept
            releases.Select(r => r.Title).Should().BeEquivalentTo(
                "Me Llamo Earl S03E03 SPANISH SDTV XviD",
                "Me Llamo Earl S03E01 SPANISH SDTV XviD",
                "Me Llamo Earl S02E23 SPANISH SDTV XviD");

            var release = releases.Single(r => r.Title.Contains("S03E03"));
            release.Link.Should().Be(SiteLink + "download_tt.php?u=Me-Llamo-Earl-3x03");
            release.Details.Should().Be(SiteLink + "series/me-llamo-earl/");
            release.Category.Should().Contain(TorznabCatType.TVSD.ID);
            release.PublishDate.Date.Should().Be(new DateTime(2016, 10, 29));
        }

        [Test]
        public async Task TestLatestSeriesAreReadFromTheSeriesSectionAsync()
        {
            _webClient.RegisterRequestCallback(SiteLink + "series/", "DivxTotal/latest-series.html");

            var query = new TorznabQuery
            {
                QueryType = "tvsearch",
                Categories = new[] { TorznabCatType.TV.ID, TorznabCatType.TVSD.ID, TorznabCatType.TVHD.ID }
            };
            var result = await _indexer.ResultsForQuery(query, false);
            var releases = result.Releases.ToList();

            releases.Should().HaveCount(5);
            releases.Select(r => r.Title).Should().Contain("Frisco King S01E02 SPANISH SDTV XviD");
            releases.Single(r => r.Title.StartsWith("Frisco King S01E02")).PublishDate.Date.Should().Be(new DateTime(2026, 12, 21));
        }

        [Test]
        public async Task TestLatestSeriesAreReturnedWithOtherCategoriesAsync()
        {
            _webClient.RegisterRequestCallback(SiteLink + "series/", "DivxTotal/latest-series.html");
            _webClient.RegisterRequestCallback(SiteLink + "page/1/?s=", "DivxTotal/search-earl.html");

            // Sonarr can request Other together with the TV categories
            var query = new TorznabQuery
            {
                QueryType = "tvsearch",
                Categories = new[] { TorznabCatType.TV.ID, TorznabCatType.TVSD.ID, TorznabCatType.Other.ID }
            };
            var result = await _indexer.ResultsForQuery(query, false);

            result.Releases.Should().HaveCount(5);
            result.Releases.Select(r => r.Title).Should().Contain("Frisco King S01E02 SPANISH SDTV XviD");
        }
    }
}
