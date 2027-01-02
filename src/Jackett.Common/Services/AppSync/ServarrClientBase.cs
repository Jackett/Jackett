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
    public abstract class ServarrClientBase : IAppSyncClient
    {
        private static readonly TimeSpan _DefaultTimeout = TimeSpan.FromSeconds(15);

        // The apps test the tracker when an indexer is saved, and FlareSolverr alone can take 55 seconds
        private static readonly TimeSpan _DefaultSaveTimeout = TimeSpan.FromSeconds(90);

        // Far more than what the apps return, only to not exhaust the memory if the URL is wrong or malicious
        private const int MaxResponseSize = 10 * 1024 * 1024;

        private readonly HttpClient _httpClient;
        private readonly TimeSpan _timeout;
        private readonly TimeSpan _saveTimeout;

        protected ServarrClientBase(RuntimeSettings runtimeSettings)
            : this(CreateHandler(runtimeSettings), _DefaultTimeout, _DefaultSaveTimeout)
        {
        }

        protected ServarrClientBase(HttpMessageHandler handler, TimeSpan timeout, TimeSpan saveTimeout)
        {
            _httpClient = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan,
                MaxResponseContentBufferSize = MaxResponseSize
            };
            _timeout = timeout;
            _saveTimeout = saveTimeout;
        }

        public abstract AppSyncAppType Type { get; }

        public abstract AppSyncCategories Categories { get; }

        // The preferred one goes first and the oldest one goes last
        protected abstract IReadOnlyList<string> ApiVersions { get; }

        public async Task TestConnectionAsync(AppSyncConnection connection, CancellationToken cancellationToken = default)
        {
            var status = await SendAsync<JObject>(connection, HttpMethod.Get, "system/status", null, cancellationToken)
                .ConfigureAwait(false);

            var appName = GetString(status["appName"]);
            if (!string.Equals(appName, Type.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new AppSyncException($"Expected {Type}, but the app identifies itself as {appName ?? "unknown"}");
        }

        public async Task<List<AppSyncRemoteIndexer>> GetIndexersAsync(AppSyncConnection connection,
                                                                       CancellationToken cancellationToken = default)
        {
            var indexers = await SendAsync<JArray>(connection, HttpMethod.Get, "indexer", null, cancellationToken)
                .ConfigureAwait(false);

            return indexers.OfType<JObject>().Select(ReadIndexer).ToList();
        }

        private async Task<JObject> GetTemplateAsync(AppSyncConnection connection, CancellationToken cancellationToken)
        {
            if (connection.IndexerTemplate != null)
                return connection.IndexerTemplate;

            var schemas = await SendAsync<JArray>(connection, HttpMethod.Get, "indexer/schema", null, cancellationToken)
                .ConfigureAwait(false);

            var template = schemas.OfType<JObject>().FirstOrDefault(s => GetString(s["implementation"]) == "Torznab") ??
                           throw new AppSyncException($"{Type} does not support Torznab indexers");
            template.Remove("presets");
            connection.IndexerTemplate = template;
            return template;
        }

        public async Task<string> CreateIndexerAsync(AppSyncConnection connection, AppSyncAction action, string jackettApiKey,
                                                     CancellationToken cancellationToken = default)
        {
            var template = await GetTemplateAsync(connection, cancellationToken).ConfigureAwait(false);
            var indexer = (JObject)template.DeepClone();
            indexer["name"] = action.Name;
            indexer["enableRss"] = true;
            indexer["enableAutomaticSearch"] = true;
            indexer["enableInteractiveSearch"] = true;
            SetFields(connection, indexer, action, jackettApiKey);

            var created = await SendAsync<JObject>(
                connection, HttpMethod.Post, GetSavePath(connection, "indexer"), indexer, cancellationToken).ConfigureAwait(false);
            return GetId(created);
        }

        public async Task<string> UpdateIndexerAsync(AppSyncConnection connection, AppSyncAction action, string jackettApiKey,
                                                     CancellationToken cancellationToken = default)
        {
            var indexer = await FindUnchangedIndexerAsync(connection, action, cancellationToken).ConfigureAwait(false) ??
                          throw new AppSyncException($"The indexer no longer exists in {Type}");
            if (action.NewName != null)
                indexer["name"] = action.NewName;
            SetFields(connection, indexer, action, jackettApiKey);

            var path = GetSavePath(connection, $"indexer/{action.RemoteId}");
            await SendAsync(connection, HttpMethod.Put, path, indexer, cancellationToken).ConfigureAwait(false);
            return action.RemoteId;
        }

        public async Task DeleteIndexerAsync(AppSyncConnection connection, AppSyncAction action,
                                             CancellationToken cancellationToken = default)
        {
            var indexer = await FindUnchangedIndexerAsync(connection, action, cancellationToken).ConfigureAwait(false);
            if (indexer == null)
                return;

            await SendAsync(connection, HttpMethod.Delete, $"indexer/{action.RemoteId}", null, cancellationToken)
                .ConfigureAwait(false);
        }

        protected virtual AppSyncRemoteIndexer ReadIndexer(JObject indexer) =>
            new AppSyncRemoteIndexer
            {
                Id = GetId(indexer),
                Name = GetString(indexer["name"]),
                BaseUrl = GetBaseUrl(indexer),
                Categories = GetCategories(indexer, "categories"),
                Settings = new AppSyncIndexerSettings
                {
                    MinimumSeeders = (int?)GetNumber(FindField(indexer, "minimumSeeders")?["value"]),
                    SeedRatio = GetNumber(FindField(indexer, "seedCriteria.seedRatio")?["value"])
                }
            };

        protected virtual void SetFields(AppSyncConnection connection, JObject indexer, AppSyncAction action,
                                         string jackettApiKey)
        {
            SetField(indexer, "baseUrl", action.BaseUrl);
            SetField(indexer, "apiPath", "/api");
            SetField(indexer, "apiKey", jackettApiKey);
            SetField(indexer, "categories", new JArray(action.Categories));

            var settings = action.Settings;
            if (settings.MinimumSeeders != null)
                SetField(indexer, "minimumSeeders", settings.MinimumSeeders);
            if (settings.SeedRatio != null)
                SetField(indexer, "seedCriteria.seedRatio", settings.SeedRatio);
        }

        protected virtual string GetSavePath(AppSyncConnection connection, string path) => $"{path}?forceSave=true";

        protected void SetField(JObject indexer, string name, JToken value)
        {
            var field = FindField(indexer, name) ??
                        throw new AppSyncException($"This version of {Type} is not supported: field {name} is missing");
            field["value"] = value;
        }

        private async Task SetApiVersionAsync(AppSyncConnection connection, CancellationToken cancellationToken)
        {
            if (connection.ApiVersion != null)
                return;

            JObject info = null;
            try
            {
                info = ParseJson(await SendRequestAsync(connection, HttpMethod.Get, "api", null, cancellationToken)
                                     .ConfigureAwait(false)) as JObject;
            }
            catch (AppSyncException e) when (e.IsNotFound)
            {
                // old versions of the apps do not tell it
            }

            var current = GetString(info?["current"]);
            if (current == null)
            {
                connection.ApiVersion = ApiVersions.Last();
                return;
            }

            var available = ((info["deprecated"] as JArray)?.Select(GetString) ?? Enumerable.Empty<string>()).Append(current);
            connection.ApiVersion = ApiVersions.FirstOrDefault(available.Contains) ??
                                    throw new AppSyncException(
                                        $"Expected {Type} with API {string.Join(" or ", ApiVersions)}, but the app has " +
                                        $"API {current}. Check the app type and version");
        }

        // A sync can take minutes, so the user may have edited the indexer since the plan was made
        private async Task<JObject> FindUnchangedIndexerAsync(AppSyncConnection connection, AppSyncAction action,
                                                              CancellationToken cancellationToken)
        {
            JObject indexer;
            try
            {
                indexer = await SendAsync<JObject>(
                    connection, HttpMethod.Get, $"indexer/{action.RemoteId}", null, cancellationToken).ConfigureAwait(false);
            }
            catch (AppSyncException e) when (e.IsNotFound)
            {
                return null;
            }

            if (GetBaseUrl(indexer) != action.RemoteBaseUrl)
                throw new AppSyncException($"The indexer was modified in {Type} during the sync, so it was not changed");

            return indexer;
        }

        private async Task<T> SendAsync<T>(AppSyncConnection connection, HttpMethod method, string path, JObject body,
                                           CancellationToken cancellationToken)
            where T : JToken
        {
            var content = await SendAsync(connection, method, path, body, cancellationToken).ConfigureAwait(false);
            return ParseJson(content) as T ?? throw UnexpectedResponse();
        }

        private async Task<string> SendAsync(AppSyncConnection connection, HttpMethod method, string path, JObject body,
                                             CancellationToken cancellationToken)
        {
            await SetApiVersionAsync(connection, cancellationToken).ConfigureAwait(false);
            return await SendRequestAsync(connection, method, $"api/{connection.ApiVersion}/{path}", body, cancellationToken)
                .ConfigureAwait(false);
        }

        private async Task<string> SendRequestAsync(AppSyncConnection connection, HttpMethod method, string path, JObject body,
                                                    CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(method, GetUri(connection, path));
            request.Headers.Add("Accept", "application/json");
            if (!request.Headers.TryAddWithoutValidation("X-Api-Key", connection.ApiKey))
                throw new AppSyncException($"The {Type} API key is not valid");
            if (body != null)
                request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

            var timeout = body == null ? _timeout : _saveTimeout;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cancellation.CancelAfter(timeout);

            try
            {
                using var response = await _httpClient.SendAsync(request, cancellation.Token).ConfigureAwait(false);
                var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new AppSyncException(GetErrorMessage(response.StatusCode, content))
                    {
                        IsNotFound = response.StatusCode == HttpStatusCode.NotFound && ParseJson(content) is JObject,
                        MayHaveSucceeded = method != HttpMethod.Get && response.StatusCode == HttpStatusCode.GatewayTimeout
                    };
                }

                return content;
            }
            catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
            {
                var hint = body == null ? "" : ". Check that it can reach the Jackett URL. The tracker may also be too slow";
                throw new AppSyncException(
                    $"{Type} did not respond within {timeout.TotalSeconds:0} seconds{hint}", e)
                {
                    MayHaveSucceeded = method != HttpMethod.Get
                };
            }
            catch (HttpRequestException e)
            {
                // the useful part (connection refused, unknown host...) is in the innermost exception
                throw new AppSyncException($"Unable to connect to {Type}: {e.GetBaseException().Message}", e)
                {
                    MayHaveSucceeded = method != HttpMethod.Get
                };
            }
        }

        private static HttpClientHandler CreateHandler(RuntimeSettings runtimeSettings)
        {
            var handler = new HttpClientHandler
            {
                UseProxy = false,
                UseCookies = false,
                // a redirect could send the API key to another host
                AllowAutoRedirect = false
            };
            if (runtimeSettings.IgnoreSslErrors == true)
                handler.ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) => true;
            return handler;
        }

        private Uri GetUri(AppSyncConnection connection, string path)
        {
            if (!Uri.TryCreate(connection.Url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new AppSyncException($"The {Type} URL must start with http:// or https://");

            return new Uri($"{uri.GetLeftPart(UriPartial.Path).TrimEnd('/')}/{path}");
        }

        private string GetErrorMessage(HttpStatusCode statusCode, string content)
        {
            var code = (int)statusCode;
            if (statusCode == HttpStatusCode.Unauthorized)
                return $"{Type} rejected the API key";
            if (code >= 300 && code < 400)
                return $"{Type} returned a redirect (HTTP {code}). Check the URL, including its base path";
            if (statusCode == HttpStatusCode.NotFound)
                return $"The {Type} API was not found (HTTP 404). Check the URL and the app type";

            var details = ParseJson(content) switch
            {
                JArray errors => string.Join("; ", errors.OfType<JObject>()
                                                         .Select(e => GetString(e["errorMessage"]))
                                                         .Where(m => !string.IsNullOrWhiteSpace(m))),
                JObject error => GetString(error["message"]),
                _ => null
            };
            return string.IsNullOrWhiteSpace(details) ? $"{Type} returned HTTP {code}" : details;
        }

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

        private AppSyncException UnexpectedResponse() =>
            new AppSyncException($"Unexpected response from {Type}. Check the URL");

        private static JObject FindField(JObject indexer, string name) =>
            (indexer["fields"] as JArray)?.OfType<JObject>().FirstOrDefault(f => GetString(f["name"]) == name);

        private static string GetBaseUrl(JObject indexer) => GetString(FindField(indexer, "baseUrl")?["value"]);

        protected static List<int> GetCategories(JObject indexer, string fieldName) =>
            (FindField(indexer, fieldName)?["value"] as JArray)?
            .Where(c => c.Type == JTokenType.Integer).Select(c => (int)c).ToList() ?? new List<int>();

        private string GetId(JObject indexer) =>
            indexer["id"] is { Type: JTokenType.Integer } id ? (string)id : throw UnexpectedResponse();

        private static double? GetNumber(JToken token) =>
            token?.Type == JTokenType.Integer || token?.Type == JTokenType.Float ? (double?)token : null;

        private static string GetString(JToken token) => token?.Type == JTokenType.String ? (string)token : null;
    }
}
