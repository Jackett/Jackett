using FluentAssertions;
using Jackett.Common.Utils.Logging;
using NUnit.Framework;

namespace Jackett.Test.Utils.Logging
{
    [TestFixture]
    public class CleanseLogMessageFixture
    {
        [TestCase(@"WebClient(HttpWebClient2).GetResultAsync(Method: POST Url: https://some-site.org/takelogin.php PostData: {username=mySecret, password=mySecret} RawBody: )")]
        [TestCase(@"WebClient(HttpWebClient2).GetResultAsync(Method: GET Url: https://www.sharewood.tv/api/2b51db35e1910123321025a12b9933d2/last-torrents?)")]
        [TestCase(@"https://example.org/rss/torrents?rsskey=2b51db35e1910123321025a12b9933d2&search=")]
        [TestCase(@"{""apiKey"":""mySecret"",""name"":""foo""}")]
        [TestCase(@"{ ""APIKey"": ""mySecret"" }")]
        [TestCase(@"{""order"":2,""name"":""apiKey"",""label"":""API Key"",""value"":""mySecret""}")]
        [TestCase(@"GET /api/v3/indexer X-Api-Key: mySecret")]
        [TestCase(@"{""X-Api-Key"":""mySecret""}")]
        [TestCase(@"[GET] http://jackett:9117/api/v2.0/indexers/foo/results/torznab/api?t=caps&apikey=mySecret: 500.InternalServerError")]
        public void should_clean_message(string message)
        {
            var cleansedMessage = CleanseLogMessage.Cleanse(message);

            cleansedMessage.Should().NotContain("mySecret");
            cleansedMessage.Should().NotContain("123%@%_@!#^#@");
            cleansedMessage.Should().NotContain("01233210");
        }

        [TestCase(@"{""name"":""apiPath"",""value"":""/api""},{""name"":""apiKey""},{""name"":""minimumSeeders"",""value"":""1""}")]
        [TestCase(@"Sonarr rejected the API key")]
        public void ShouldKeepMessageWithoutSecrets(string message) =>
            CleanseLogMessage.Cleanse(message).Should().Be(message);
    }
}
