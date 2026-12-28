using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jackett.Common.Exceptions;
using Jackett.Common.Models.Config;
using Jackett.Common.Services.Interfaces;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Jackett.Common.Services.AppSync
{
    // It does not use the WebClient of the indexers because that one applies the proxy and FlareSolverr settings
    public class ArrClient : IArrClient
    {
        // The apps test the tracker when an indexer is saved, and it can be slow
        private static readonly TimeSpan _DefaultTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan _DefaultSaveTimeout = TimeSpan.FromSeconds(30);

        // Far more than what the apps return, only to not exhaust the memory if the URL is wrong or malicious
        private const int MaxResponseSize = 10 * 1024 * 1024;

        private readonly HttpClient _httpClient;
        private readonly TimeSpan _timeout;
        private readonly TimeSpan _saveTimeout;

        public ArrClient()
            : this(CreateHandler(), _DefaultTimeout, _DefaultSaveTimeout)
        {
        }

        public ArrClient(HttpMessageHandler handler, TimeSpan timeout, TimeSpan saveTimeout)
        {
            // each request has its own timeout
            _httpClient = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan,
                MaxResponseContentBufferSize = MaxResponseSize
            };
            _timeout = timeout;
            _saveTimeout = saveTimeout;
        }

        public async Task TestConnectionAsync(ArrConnection connection, CancellationToken cancellationToken = default)
        {
            var status = await SendAsync<JObject>(connection, HttpMethod.Get, "system/status", null, cancellationToken)
                .ConfigureAwait(false);

            var appName = GetString(status["appName"]);
            if (!string.Equals(appName, connection.Type.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new ArrException($"Expected {connection.Type}, but the app identifies itself as {appName ?? "unknown"}");
        }

        public async Task<List<AppSyncRemoteIndexer>> GetIndexersAsync(ArrConnection connection,
                                                                       CancellationToken cancellationToken = default)
        {
            var indexers = await SendAsync<JArray>(connection, HttpMethod.Get, "indexer", null, cancellationToken)
                .ConfigureAwait(false);

            return indexers.OfType<JObject>().Select(indexer => new AppSyncRemoteIndexer
            {
                Id = GetId(connection, indexer),
                Name = GetString(indexer["name"]),
                BaseUrl = GetBaseUrl(indexer),
                Categories = GetCategories(indexer, "categories"),
                AnimeCategories = GetCategories(indexer, "animeCategories")
            }).ToList();
        }

        public async Task<JObject> GetTemplateAsync(ArrConnection connection, CancellationToken cancellationToken = default)
        {
            var schemas = await SendAsync<JArray>(connection, HttpMethod.Get, "indexer/schema", null, cancellationToken)
                .ConfigureAwait(false);

            var template = schemas.OfType<JObject>().FirstOrDefault(s => GetString(s["implementation"]) == "Torznab") ??
                           throw new ArrException($"{connection.Type} does not support Torznab indexers");
            template.Remove("presets");
            return template;
        }

        public async Task<int> CreateIndexerAsync(ArrConnection connection, JObject template, AppSyncAction action,
                                                  string jackettApiKey, CancellationToken cancellationToken = default)
        {
            var indexer = (JObject)template.DeepClone();
            indexer["name"] = action.Name;
            indexer["enableRss"] = true;
            indexer["enableAutomaticSearch"] = true;
            indexer["enableInteractiveSearch"] = true;
            SetFields(connection, indexer, action, jackettApiKey);

            var created = await SendAsync<JObject>(
                connection, HttpMethod.Post, "indexer?forceSave=true", indexer, cancellationToken).ConfigureAwait(false);
            return GetId(connection, created);
        }

        public async Task UpdateIndexerAsync(ArrConnection connection, AppSyncAction action, string jackettApiKey,
                                             CancellationToken cancellationToken = default)
        {
            var indexer = await FindUnchangedIndexerAsync(connection, action, cancellationToken).ConfigureAwait(false) ??
                          throw new ArrException($"The indexer no longer exists in {connection.Type}");
            if (action.NewName != null)
                indexer["name"] = action.NewName;
            SetFields(connection, indexer, action, jackettApiKey);

            await SendAsync(connection, HttpMethod.Put, $"indexer/{action.RemoteId}?forceSave=true", indexer, cancellationToken)
                .ConfigureAwait(false);
        }

        public async Task DeleteIndexerAsync(ArrConnection connection, AppSyncAction action,
                                             CancellationToken cancellationToken = default)
        {
            var indexer = await FindUnchangedIndexerAsync(connection, action, cancellationToken).ConfigureAwait(false);
            if (indexer == null)
                return;

            await SendAsync(connection, HttpMethod.Delete, $"indexer/{action.RemoteId}", null, cancellationToken)
                .ConfigureAwait(false);
        }

        // A sync can take minutes, so the user may have edited the indexer since the plan was made
        private async Task<JObject> FindUnchangedIndexerAsync(ArrConnection connection, AppSyncAction action,
                                                              CancellationToken cancellationToken)
        {
            JObject indexer;
            try
            {
                indexer = await SendAsync<JObject>(
                    connection, HttpMethod.Get, $"indexer/{action.RemoteId}", null, cancellationToken).ConfigureAwait(false);
            }
            catch (ArrException e) when (e.IsNotFound)
            {
                return null;
            }

            if (GetBaseUrl(indexer) != action.RemoteBaseUrl)
                throw new ArrException($"The indexer was modified in {connection.Type} during the sync, so it was not changed");

            return indexer;
        }

        private async Task<T> SendAsync<T>(ArrConnection connection, HttpMethod method, string path, JObject body,
                                           CancellationToken cancellationToken)
            where T : JToken
        {
            var content = await SendAsync(connection, method, path, body, cancellationToken).ConfigureAwait(false);
            return ParseJson(content) as T ?? throw UnexpectedResponse(connection);
        }

        private async Task<string> SendAsync(ArrConnection connection, HttpMethod method, string path, JObject body,
                                             CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(method, GetApiUri(connection, path));
            request.Headers.Add("Accept", "application/json");
            if (!request.Headers.TryAddWithoutValidation("X-Api-Key", connection.ApiKey))
                throw new ArrException($"The {connection.Type} API key is not valid");
            if (body != null)
                request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

            // when an indexer is saved, the app connects to Jackett and tests the tracker before it responds
            var timeout = body == null ? _timeout : _saveTimeout;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cancellation.CancelAfter(timeout);

            try
            {
                using var response = await _httpClient.SendAsync(request, cancellation.Token).ConfigureAwait(false);
                var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new ArrException(GetErrorMessage(connection, response.StatusCode, content))
                    {
                        IsNotFound = response.StatusCode == HttpStatusCode.NotFound && ParseJson(content) is JObject
                    };
                }

                return content;
            }
            catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
            {
                var hint = body == null ? "" : ". Check that it can reach the Jackett URL. The tracker may also be too slow";
                throw new ArrException(
                    $"{connection.Type} did not respond within {timeout.TotalSeconds:0} seconds{hint}", e);
            }
            catch (HttpRequestException e)
            {
                // the useful part (connection refused, unknown host...) is in the innermost exception
                throw new ArrException($"Unable to connect to {connection.Type}: {e.GetBaseException().Message}", e);
            }
        }

        private static HttpClientHandler CreateHandler() =>
            new HttpClientHandler
            {
                // the apps are usually in the local network
                UseProxy = false,
                UseCookies = false,
                // a redirect could send the API key to another host
                AllowAutoRedirect = false
            };

        private static Uri GetApiUri(ArrConnection connection, string path)
        {
            if (!Uri.TryCreate(connection.Url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new ArrException($"The {connection.Type} URL must start with http:// or https://");

            var version = connection.Type == AppSyncAppType.Lidarr ? "v1" : "v3";
            return new Uri($"{uri.GetLeftPart(UriPartial.Path).TrimEnd('/')}/api/{version}/{path}");
        }

        private static string GetErrorMessage(ArrConnection connection, HttpStatusCode statusCode, string content)
        {
            var code = (int)statusCode;
            if (statusCode == HttpStatusCode.Unauthorized)
                return $"{connection.Type} rejected the API key";
            if (code >= 300 && code < 400)
                return $"{connection.Type} returned a redirect (HTTP {code}). Check the URL, including its base path";
            if (statusCode == HttpStatusCode.NotFound)
                return $"The {connection.Type} API was not found (HTTP 404). Check the URL and the app type";

            // validation errors are a list and the others are an object
            var details = ParseJson(content) switch
            {
                JArray errors => string.Join("; ", errors.OfType<JObject>()
                                                         .Select(e => GetString(e["errorMessage"]))
                                                         .Where(m => !string.IsNullOrWhiteSpace(m))),
                JObject error => GetString(error["message"]),
                _ => null
            };
            return string.IsNullOrWhiteSpace(details) ? $"{connection.Type} returned HTTP {code}" : details;
        }

        // Returns null if it is not valid JSON
        private static JToken ParseJson(string content)
        {
            try
            {
                // dates are kept as text to send back exactly what was received
                using var reader = new JsonTextReader(new StringReader(content)) { DateParseHandling = DateParseHandling.None };
                return JToken.ReadFrom(reader);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static ArrException UnexpectedResponse(ArrConnection connection) =>
            new ArrException($"Unexpected response from {connection.Type}. Check the URL");

        private static void SetFields(ArrConnection connection, JObject indexer, AppSyncAction action, string jackettApiKey)
        {
            SetField("baseUrl", action.BaseUrl);
            SetField("apiPath", "/api");
            SetField("apiKey", jackettApiKey);
            SetField("categories", new JArray(action.Categories));
            if (action.AnimeCategories != null)
                SetField("animeCategories", new JArray(action.AnimeCategories));

            void SetField(string name, JToken value)
            {
                var field = FindField(indexer, name) ??
                            throw new ArrException(
                                $"This version of {connection.Type} is not supported: field {name} is missing");
                field["value"] = value;
            }
        }

        private static JObject FindField(JObject indexer, string name) =>
            (indexer["fields"] as JArray)?.OfType<JObject>().FirstOrDefault(f => GetString(f["name"]) == name);

        private static string GetBaseUrl(JObject indexer) => GetString(FindField(indexer, "baseUrl")?["value"]);

        private static List<int> GetCategories(JObject indexer, string fieldName) =>
            (FindField(indexer, fieldName)?["value"] as JArray)?
            .Where(c => c.Type == JTokenType.Integer).Select(c => (int)c).ToList() ?? new List<int>();

        private static int GetId(ArrConnection connection, JObject indexer) =>
            indexer["id"] is { Type: JTokenType.Integer } id ? (int)id : throw UnexpectedResponse(connection);

        private static string GetString(JToken token) => token?.Type == JTokenType.String ? (string)token : null;
    }
}
