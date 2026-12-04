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
    public class MejorTorrentTests
    {
        private readonly Logger _logger = LogManager.GetCurrentClassLogger();
        private MejorTorrent _indexer;

        [SetUp]
        public void SetUp()
        {
            // no URL is registered: requesting the newest torrents (or anything else) would throw
            _indexer = new MejorTorrent(null, new TestWebClient(), _logger, null, new TestCacheService());
        }

        [TestCase("ネオランガ")]
        [TestCase("Доктор Кто")]
        [TestCase("ネオランガ S01E02")]
        public async Task TestSearchWithOnlyStrippedTermsReturnsNothingAsync(string searchTerm)
        {
            var result = await _indexer.ResultsForQuery(new TorznabQuery { QueryType = "search", SearchTerm = searchTerm }, false);

            result.Releases.Should().BeEmpty();
        }
    }
}
