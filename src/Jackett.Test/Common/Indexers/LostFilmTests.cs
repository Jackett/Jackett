using System.Linq;
using System.Threading.Tasks;
using Jackett.Common.Indexers.Definitions;
using Jackett.Common.Models;
using Jackett.Common.Utils.Clients;
using Jackett.Test.TestHelpers;
using Newtonsoft.Json.Linq;
using NLog;
using NUnit.Framework;

namespace Jackett.Test.Common.Indexers
{
    [TestFixture]
    public class LostFilmTests
    {
        private sealed class LoginClient : TestWebClient
        {
            public WebRequest Login { get; private set; }

            public override Task<WebResult> GetResultAsync(WebRequest request)
            {
                if (request.PostData.Any(pair => pair.Key == "type" && pair.Value == "login"))
                    Login = request;

                return Task.FromResult(new WebResult
                {
                    Request = request,
                    Status = System.Net.HttpStatusCode.OK,
                    ContentString = "{\"success\":true}",
                    Cookies = "session=test"
                });
            }
        }

        private sealed class TestLostFilm : LostFilm
        {
            public TestLostFilm(TestWebClient client)
                : base(null, client, LogManager.GetCurrentClassLogger(), null, new TestCacheService()) { }

            public override void SaveConfig() { }
        }

        [TestCase(null, "pass")]
        [TestCase("", "pass")]
        [TestCase(" ", "pass")]
        [TestCase("user@example.org", null)]
        [TestCase("user@example.org", "")]
        [TestCase("user@example.org", " ")]
        public void RejectsMissingCredentialsBeforeLogout(string username, string password)
        {
            // An unconfigured TestWebClient fails on any request, including logout.
            var indexer = new TestLostFilm(new TestWebClient());
            var config = JArray.FromObject(new[]
            {
                new { id = "username", value = username },
                new { id = "password", value = password }
            }.Where(field => field.value != null));

            Assert.ThrowsAsync<System.ArgumentException>(() => indexer.ApplyConfiguration(config));
        }

        [TestCase("", null)]
        [TestCase("1+2", "1%2B2")]
        public async Task LoginUsesUsersEndpointAndEncodesFormValues(string captcha, string encodedCaptcha)
        {
            var client = new LoginClient();
            var indexer = new TestLostFilm(client);
            var config = JArray.FromObject(new[]
            {
                new { id = "username", value = "user+test@example.org" },
                new { id = "password", value = "a+b&c%" },
                new { id = "captchatext", value = captcha }
            });

            var status = await indexer.ApplyConfiguration(config);

            Assert.That(status, Is.EqualTo(IndexerConfigurationStatus.RequiresTesting));
            Assert.That(client.Login.Type, Is.EqualTo(RequestType.POST));
            Assert.That(client.Login.Url, Is.EqualTo(indexer.SiteLink + "ajaxik.users.php"));
            Assert.That(client.Login.Referer, Is.EqualTo(indexer.SiteLink + "login"));
            var form = client.Login.PostData.ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.That(form["mail"], Is.EqualTo("user%2Btest%40example.org"));
            Assert.That(form["pass"], Is.EqualTo("a%2Bb%26c%25"));
            var hasCaptcha = encodedCaptcha != null;
            Assert.That(form.TryGetValue("need_captcha", out var flag), Is.EqualTo(hasCaptcha));
            Assert.That(form.TryGetValue("captcha", out var actual), Is.EqualTo(hasCaptcha));
            Assert.That(flag, Is.EqualTo(hasCaptcha ? "1" : null));
            Assert.That(actual, Is.EqualTo(encodedCaptcha));
        }
    }
}
