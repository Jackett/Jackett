using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentAssertions;
using Jackett.Common.Indexers.Definitions;
using Jackett.Common.Models;
using Jackett.Common.Models.Config;
using Jackett.Common.Utils.Clients;
using Jackett.Test.TestHelpers;
using Newtonsoft.Json.Linq;
using NLog;
using NUnit.Framework;
using WebClient = Jackett.Common.Utils.Clients.WebClient;
using WebRequest = Jackett.Common.Utils.Clients.WebRequest;

namespace Jackett.Test.Common.Indexers
{
    [TestFixture]
    public class LostFilmTests
    {
        private const string Site = "https://www.lostfilm.tv/";

        // Serves saved public season pages; tracker hops (v_search.php -> redirect -> tracker page) are faked per season/episode.
        private class LostFilmWebClient : WebClient
        {
            private readonly Regex _vSearchRegex = new Regex(@"v_search\.php\?c=(?<c>\d+)&s=(?<s>\d+)&e=(?<e>\d+)");
            private readonly Regex _trackerRegex = new Regex(@"/fake-tracker/(?<c>\d+)-(?<s>\d+)-(?<e>\d+)$");
            private readonly Dictionary<string, string> _pages = new Dictionary<string, string>();
            public readonly List<string> Requests = new List<string>();

            public LostFilmWebClient() : base(null, null, null, new ServerConfig(null))
            {
            }

            public void Add(string url, string content) => _pages[url] = content;

            public override Task<WebResult> GetResultAsync(WebRequest request)
            {
                Requests.Add(request.Url);
                string content;
                Match m;
                if (_pages.ContainsKey(request.Url))
                    content = _pages[request.Url];
                else if ((m = _vSearchRegex.Match(request.Url)).Success)
                    content = $"<html><head><meta http-equiv=\"refresh\" content=\"0; url=/fake-tracker/{m.Groups["c"]}-{m.Groups["s"]}-{m.Groups["e"]}\"></head></html>";
                else if ((m = _trackerRegex.Match(request.Url)).Success)
                    content = "<html><body><div class=\"inner-box--subtitle\">Series, season</div>"
                              + "<div class=\"inner-box--text\">Episode (Name)</div>"
                              + "<div class=\"inner-box--item\"><div class=\"inner-box--desc\">Видео: 1080p WEB-DLRip. Размер: 1.50 ГБ. Перевод: LostFilm</div>"
                              + $"<div class=\"inner-box--link\"><a href=\"https://tracker.test/{m.Groups["c"]}-{m.Groups["s"]}-{m.Groups["e"]}.torrent\">1080</a></div></div>"
                              + "</body></html>";
                else
                    throw new Exception($"Unexpected request {request.Url}");

                return Task.FromResult(new WebResult { ContentBytes = Encoding.UTF8.GetBytes(content), Status = HttpStatusCode.OK, Request = request });
            }
        }

        private static (LostFilm, LostFilmWebClient) Create(string link, string seasonPath, string page, bool episodesWithSeasonPack = false)
        {
            var wc = new LostFilmWebClient();
            wc.Add(Site + "ajaxik.php", "{\"data\":{\"series\":[{\"title_orig\":\"" + link.Replace('_', ' ') + "\",\"link\":\"/series/" + link + "\"}]},\"result\":\"ok\"}");
            wc.Add(Site + "series/" + link + "/" + seasonPath, TestUtil.LoadTestFile("LostFilm/" + page));
            var indexer = new LostFilm(null, wc, LogManager.GetCurrentClassLogger(), null, new TestCacheService());
            // Same path as a saved indexer config: the item id is its label without spaces, lower case
            indexer.LoadValuesFromJson(new JArray(new JObject { ["id"] = "alsoreturnseparateepisodeswhenaseasonpackisavailable", ["value"] = episodesWithSeasonPack }));
            return (indexer, wc);
        }

        private static List<string> TrackerCalls(LostFilmWebClient wc) =>
            wc.Requests.Where(u => u.Contains("v_search.php")).Select(u => u.Substring(u.IndexOf('?'))).ToList();

        [Test]
        public async Task SeasonSearchWithoutPackReturnsEpisodesAsync()
        {
            // Black Snow S1: finished season (6 of 6), season pack button is "inactive"
            var (indexer, wc) = Create("Black_Snow", "season_1", "Black_Snow_season_1.html");
            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "tvsearch", SearchTerm = "Black Snow", Season = 1 }, false);

            TrackerCalls(wc).Should().BeEquivalentTo(Enumerable.Range(1, 6).Select(e => $"?c=1199&s=1&e={e}"));
            result.Releases.Select(r => r.Title).Should().BeEquivalentTo(Enumerable.Range(1, 6).Select(e => $"Series - S1E{e} - Name - rus 1080p WEBDL (LostFilm)"));
        }

        [Test]
        public async Task SeasonSearchWithPackReturnsOnlyPackByDefaultAsync()
        {
            var (indexer, wc) = Create("Slow_Horses", "season_5", "Slow_Horses_season_5.html");
            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "tvsearch", SearchTerm = "Slow Horses", Season = 5 }, false);

            TrackerCalls(wc).Should().BeEquivalentTo(new[] { "?c=656&s=5&e=999" });
            result.Releases.Select(r => r.Title).Should().BeEquivalentTo(new[] { "Series - S5 - Name - rus 1080p WEBDL (LostFilm)" });
        }

        [Test]
        public async Task SeasonSearchWithPackReturnsPackAndEpisodesWhenEnabledAsync()
        {
            var (indexer, wc) = Create("Slow_Horses", "season_5", "Slow_Horses_season_5.html", episodesWithSeasonPack: true);
            var result = await indexer.ResultsForQuery(new TorznabQuery { QueryType = "tvsearch", SearchTerm = "Slow Horses", Season = 5 }, false);

            TrackerCalls(wc).Should().BeEquivalentTo(new[] { "?c=656&s=5&e=999" }.Concat(Enumerable.Range(1, 6).Select(e => $"?c=656&s=5&e={e}")));
            result.Releases.Should().HaveCount(7);
            result.Releases.Select(r => r.Title).Should().Contain("Series - S5 - Name - rus 1080p WEBDL (LostFilm)");
        }
    }
}
