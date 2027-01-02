using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Jackett.Common.Exceptions;
using Jackett.Common.Extensions;
using Jackett.Common.Models.Config;
using Jackett.Common.Models.DTO;
using Jackett.Common.Services.AppSync;
using Jackett.Common.Services.Interfaces;
using Jackett.Common.Utils.Logging;
using NLog;
using ServerConfig = Jackett.Common.Models.Config.ServerConfig;

namespace Jackett.Common.Services
{
    public class AppSyncService : IAppSyncService, IDisposable
    {
        private const string MissingJackettUrlMessage =
            "The Jackett URL is required, unless Base URL Override is set in the Jackett configuration";

        private const int MaxErrorLength = 2000;

        private static readonly TimeSpan _DefaultRequestDelay = TimeSpan.FromSeconds(5);

        // The apps connect to Jackett during the sync, so the web server has to be ready
        private static readonly TimeSpan _StartDelay = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan _SyncInterval = TimeSpan.FromHours(6);

        private readonly IReadOnlyDictionary<AppSyncAppType, IAppSyncClient> _clients;
        private readonly IIndexerManagerService _indexerManagerService;
        private readonly IIndexerConfigurationService _indexerConfigurationService;
        private readonly IConfigurationService _configurationService;
        private readonly IProtectionService _protectionService;
        private readonly ServerConfig _serverConfig;
        private readonly Logger _logger;

        private readonly TimeSpan _requestDelay;
        private readonly Timer _requestTimer;
        private readonly Timer _periodicTimer;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly SemaphoreSlim _syncLock = new SemaphoreSlim(1, 1);

        // Protects the fields below. Never held while waiting for an app
        private readonly object _stateLock = new object();
        private readonly AppSyncConfig _config;
        private HashSet<string> _nextSyncIds = new HashSet<string>();
        private HashSet<string> _runningSyncIds = new HashSet<string>();
        private Task _nextSync;

        private readonly HashSet<string> _requestedIds = new HashSet<string>();

        private string _runningId;
        private CancellationTokenSource _runningCancellation;
        private AppSyncProgress _progress;

        public AppSyncService(IEnumerable<IAppSyncClient> clients, IIndexerManagerService indexerManagerService,
                              IIndexerConfigurationService indexerConfigurationService,
                              IConfigurationService configurationService, IProtectionService protectionService,
                              ServerConfig serverConfig, Logger logger)
            : this(clients, indexerManagerService, indexerConfigurationService, configurationService, protectionService,
                   serverConfig, logger, _DefaultRequestDelay)
        {
        }

        public AppSyncService(IEnumerable<IAppSyncClient> clients, IIndexerManagerService indexerManagerService,
                              IIndexerConfigurationService indexerConfigurationService,
                              IConfigurationService configurationService, IProtectionService protectionService,
                              ServerConfig serverConfig, Logger logger, TimeSpan requestDelay)
        {
            _clients = clients.ToDictionary(c => c.Type);
            _indexerManagerService = indexerManagerService;
            _indexerConfigurationService = indexerConfigurationService;
            _configurationService = configurationService;
            _protectionService = protectionService;
            _serverConfig = serverConfig;
            _logger = logger;
            _requestDelay = requestDelay;
            _config = configurationService.GetConfig<AppSyncConfig>() ?? new AppSyncConfig();
            _requestTimer = new Timer(_ => SyncInBackgroundAsync(SyncRequestedAsync));
            _periodicTimer = new Timer(_ => SyncInBackgroundAsync(SyncAllAsync));
        }

        public List<AppSyncAppResponse> GetApps()
        {
            lock (_stateLock)
                return _config.Apps.Select(ToResponse).ToList();
        }

        public IReadOnlyDictionary<AppSyncAppType, AppSyncCategories> GetCategories() =>
            _clients.ToDictionary(c => c.Key, c => c.Value.Categories);

        public async Task<AppSyncAppResponse> AddAppAsync(AppSyncAppRequest request)
        {
            Validate(request);
            await TestConnectionAsync(request).ConfigureAwait(false);

            var app = new AppSyncApp { Id = Guid.NewGuid().ToString() };
            lock (_stateLock)
            {
                ApplyRequest(app, request);
                app.Enabled = false;
                _config.Apps.Add(app);
                Save();
                return ToResponse(app);
            }
        }

        public AppSyncAppResponse UpdateApp(string id, AppSyncAppRequest request)
        {
            Validate(request);

            AppSyncAppResponse response;
            lock (_stateLock)
            {
                var app = GetApp(id);
                ApplyUpdate(app, request);
                Save();
                response = ToResponse(app);
            }

            CancelRunningSync(id);
            if (response.Enabled)
                RequestSync(new[] { id });
            return response;
        }

        public async Task RemoveIndexersAsync(string id)
        {
            AppSyncApp app;
            lock (_stateLock)
            {
                // the app could finish adding an indexer after its request is cancelled
                if (_runningId == id)
                    throw new ArgumentException("The app is being synchronized. Try again when it finishes");

                GetApp(id).Enabled = false;
                Save();
                app = GetSnapshot(id);
            }

            var connection = GetConnection(app);
            string error = null;
            var failed = 0;
            try
            {
                app.ExcludedIndexers = _indexerManagerService.GetAllIndexers().Select(i => i.Id).ToList();
                var plan = await BuildPlanAsync(app, connection, null, _shutdown.Token).ConfigureAwait(false);
                foreach (var action in plan.Actions.Where(a => a.Type == AppSyncActionType.Delete))
                {
                    try
                    {
                        await DeleteIndexerAsync(app, connection, action, _shutdown.Token).ConfigureAwait(false);
                        _logger.Info($"App sync: {app.Name}: {action.Type} {action.Name}");
                    }
                    catch (AppSyncException e)
                    {
                        failed++;
                        error ??= $"{action.Name}: {e.Message}";
                    }
                }
            }
            catch (AppSyncException e)
            {
                error = e.Message;
            }

            if (error == null)
                return;

            error = Cleanse(error, connection.ApiKey);
            _logger.Error($"App sync: {app.Name}: Unable to remove the indexers: {error}");
            throw new AppSyncException(failed > 1 ? $"{failed} indexers could not be removed. {error}" : error);
        }

        public void DeleteApp(string id)
        {
            lock (_stateLock)
            {
                _config.Apps.Remove(GetApp(id));
                Save();
            }

            CancelRunningSync(id);
        }

        public async Task TestConnectionAsync(AppSyncAppRequest request, string id = null)
        {
            ValidateUrl(request.Url, "app");

            var apiKey = request.ApiKey?.Trim();
            if (string.IsNullOrEmpty(apiKey) && id != null)
            {
                var app = GetSnapshot(id);
                CheckSavedApiKeyUse(app, request);
                apiKey = GetApiKey(app);
            }
            if (string.IsNullOrEmpty(apiKey))
                throw new ArgumentException("The API key is required");

            var connection = new AppSyncConnection
            {
                Url = NormalizeUrl(request.Url),
                ApiKey = apiKey
            };
            await CleanseErrorsAsync(connection, () => _clients[request.Type].TestConnectionAsync(connection, _shutdown.Token))
                .ConfigureAwait(false);
        }

        public Task<AppSyncRunResult> PreviewAsync(string id) => PreviewAsync(GetSnapshot(id));

        public Task<AppSyncRunResult> PreviewUpdateAsync(string id, AppSyncAppRequest request)
        {
            Validate(request);
            var app = GetSnapshot(id);
            ApplyUpdate(app, request);
            app.JackettUrl ??= GetDefaultJackettUrl();
            return PreviewAsync(app);
        }

        private async Task<AppSyncRunResult> PreviewAsync(AppSyncApp app)
        {
            var result = new AppSyncRunResult { Date = DateTime.UtcNow };
            AppSyncConnection connection = null;
            try
            {
                connection = GetConnection(app);
                var plan = await BuildPlanAsync(app, connection, HashApiKey(_serverConfig.APIKey), _shutdown.Token)
                    .ConfigureAwait(false);
                result.Indexers = plan.Actions.Select(ToResult).ToList();
            }
            catch (AppSyncException e)
            {
                result.Error = Cleanse(e.Message, connection?.ApiKey);
            }

            return result;
        }

        public async Task SyncAsync(string id)
        {
            if (!GetSnapshot(id).Enabled)
                throw new ArgumentException("The app is disabled");

            await QueueSyncAsync(new[] { id }).ConfigureAwait(false);
        }

        public async Task SyncAllAsync() => await QueueSyncAsync(GetEnabledIds(_ => true)).ConfigureAwait(false);

        public void RequestSync() => RequestSync(GetEnabledIds(_ => true));

        public void RequestSyncAfterBaseUrlChange() => RequestSync(GetEnabledIds(app => app.JackettUrl == null));

        public void Start() => Schedule(_periodicTimer, _StartDelay, _SyncInterval);

        public void Dispose()
        {
            _shutdown.Cancel();
            _requestTimer.Dispose();
            _periodicTimer.Dispose();
        }

        private void RequestSync(IReadOnlyCollection<string> ids)
        {
            if (ids.Count == 0)
                return;

            lock (_stateLock)
                _requestedIds.UnionWith(ids);
            Schedule(_requestTimer, _requestDelay, Timeout.InfiniteTimeSpan);
        }

        private async Task SyncRequestedAsync()
        {
            string[] ids;
            lock (_stateLock)
            {
                ids = _requestedIds.ToArray();
                _requestedIds.Clear();
            }

            await QueueSyncAsync(ids).ConfigureAwait(false);
        }

        private string[] GetEnabledIds(Func<AppSyncApp, bool> filter)
        {
            lock (_stateLock)
                return _config.Apps.Where(a => a.Enabled && filter(a)).Select(a => a.Id).ToArray();
        }

        private void CancelRunningSync(string id)
        {
            CancellationTokenSource cancellation;
            lock (_stateLock)
                cancellation = _runningId == id ? _runningCancellation : null;

            try
            {
                // not inside the lock, because it can run the rest of the sync in this thread
                cancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // the sync has just finished
            }
        }

        private static void Schedule(Timer timer, TimeSpan delay, TimeSpan interval)
        {
            try
            {
                timer.Change(delay, interval);
            }
            catch (ObjectDisposedException)
            {
                // Jackett is being stopped
            }
        }

        private async void SyncInBackgroundAsync(Func<Task> sync)
        {
            try
            {
                await sync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Jackett is being stopped
            }
            catch (Exception e)
            {
                _logger.Error($"App sync: {Cleanse(e.Message, null)}");
            }
        }

        private async Task QueueSyncAsync(IReadOnlyCollection<string> ids)
        {
            if (ids.Count == 0)
                return;

            Task nextSync;
            lock (_stateLock)
            {
                _nextSyncIds.UnionWith(ids);
                nextSync = _nextSync ??= Task.Run(RunNextSyncAsync);
            }

            await nextSync.ConfigureAwait(false);
        }

        private async Task RunNextSyncAsync()
        {
            await _syncLock.WaitAsync(_shutdown.Token).ConfigureAwait(false);
            try
            {
                HashSet<string> ids;
                lock (_stateLock)
                {
                    ids = _nextSyncIds;
                    _runningSyncIds = new HashSet<string>(ids);
                    _nextSyncIds = new HashSet<string>();
                    _nextSync = null;
                }

                foreach (var id in ids)
                {
                    await SyncAppAsync(id).ConfigureAwait(false);
                    lock (_stateLock)
                        _runningSyncIds.Remove(id);
                }
            }
            finally
            {
                _syncLock.Release();
            }
        }

        private async Task SyncAppAsync(string id)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            AppSyncApp app;
            lock (_stateLock)
            {
                var current = _config.Apps.FirstOrDefault(a => a.Id == id);
                if (current?.Enabled != true)
                    return;
                app = Copy(current);
                _requestedIds.Remove(id);
                _runningId = id;
                _runningCancellation = cancellation;
            }

            var result = new AppSyncRunResult();
            AppSyncConnection connection = null;
            try
            {
                connection = GetConnection(app);
                await RunActionsAsync(app, connection, result, cancellation.Token).ConfigureAwait(false);
            }
            catch (Exception) when (cancellation.IsCancellationRequested)
            {
                // the user changed the app, or Jackett is being stopped
            }
            catch (Exception e)
            {
                result.Error = Cleanse(e.Message, connection?.ApiKey);
                _logger.Error($"App sync: {app.Name}: {result.Error}");
            }

            lock (_stateLock)
            {
                _runningId = null;
                _runningCancellation = null;
                _progress = null;

                // the result of a cancelled sync is incomplete and belongs to the old settings
                if (!cancellation.IsCancellationRequested)
                {
                    result.Date = DateTime.UtcNow;
                    UpdateApp(app, current => current.LastResult = result);
                }
            }
        }

        private async Task RunActionsAsync(AppSyncApp app, AppSyncConnection connection, AppSyncRunResult result,
                                           CancellationToken cancellationToken)
        {
            // the same key must be used for the hash and for the requests
            var jackettApiKey = _serverConfig.APIKey;
            var apiKeyHash = HashApiKey(jackettApiKey);
            var plan = await BuildPlanAsync(app, connection, apiKeyHash, cancellationToken).ConfigureAwait(false);

            var staleIds = new HashSet<string>(plan.StaleRecords.Select(r => r.RemoteId));
            UpdateApp(app, current =>
            {
                current.OwnedIndexers.RemoveAll(r => staleIds.Contains(r.RemoteId));
                current.OwnedIndexers.ForEach(r => r.NeedsConfirmation = false);
                foreach (var record in plan.RecoveredRecords)
                {
                    current.PendingIndexers.RemoveAll(r => r.IndexerId == record.IndexerId);
                    current.OwnedIndexers.Add(Copy(record));
                }
            });

            var client = _clients[app.Type];
            var total = plan.Actions.Count(ChangesTheApp);
            var current = 0;

            // the ones that failed may take long to fail again, so the rest do not wait for them
            var failedIds = new HashSet<string>(
                app.LastResult?.Indexers.Where(i => i.Error != null).Select(i => i.IndexerId) ?? Enumerable.Empty<string>());
            foreach (var action in plan.Actions.OrderBy(a => failedIds.Contains(a.IndexerId)))
            {
                // stop if the user changed the app. If it is still enabled, there is another sync requested
                cancellationToken.ThrowIfCancellationRequested();

                var actionResult = ToResult(action);
                result.Indexers.Add(actionResult);
                if (!ChangesTheApp(action))
                    continue;

                current++;
                lock (_stateLock)
                {
                    _progress = new AppSyncProgress
                    {
                        Name = actionResult.Name,
                        Current = current,
                        Total = total
                    };
                }

                try
                {
                    switch (action.Type)
                    {
                        case AppSyncActionType.Create:
                            SetPendingIndexer(app, action, apiKeyHash);
                            string remoteId;
                            try
                            {
                                remoteId = await client
                                    .CreateIndexerAsync(connection, action, jackettApiKey, cancellationToken)
                                    .ConfigureAwait(false);
                            }
                            catch (AppSyncException e) when (!e.MayHaveSucceeded &&
                                                             app.PendingIndexers.All(r => r.IndexerId != action.IndexerId))
                            {
                                // if there was an earlier attempt, that one could still finish
                                UpdateApp(app, current => current.PendingIndexers.RemoveAll(r => r.IndexerId == action.IndexerId));
                                throw;
                            }

                            SetOwnedIndexer(app, remoteId, action, apiKeyHash);
                            break;
                        case AppSyncActionType.Update:
                            var updatedId = await client
                                .UpdateIndexerAsync(connection, action, jackettApiKey, cancellationToken).ConfigureAwait(false);
                            SetOwnedIndexer(app, updatedId, action, apiKeyHash);
                            break;
                        case AppSyncActionType.Delete:
                            await DeleteIndexerAsync(app, connection, action, cancellationToken).ConfigureAwait(false);
                            break;
                    }

                    _logger.Info($"App sync: {app.Name}: {action.Type} {action.Name}");
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested)
                {
                    actionResult.Error = Cleanse(e.Message, connection.ApiKey);
                    _logger.Error($"App sync: {app.Name}: {action.Type} {action.Name} failed: {actionResult.Error}");
                }
            }
        }

        private static bool ChangesTheApp(AppSyncAction action) =>
            action.Type == AppSyncActionType.Create ||
            action.Type == AppSyncActionType.Update ||
            action.Type == AppSyncActionType.Delete;

        private async Task<AppSyncPlan> BuildPlanAsync(AppSyncApp app, AppSyncConnection connection, string apiKeyHash,
                                                       CancellationToken cancellationToken)
        {
            if (app.JackettUrl == null)
                throw new AppSyncException(MissingJackettUrlMessage);

            var loadedIndexers = _indexerManagerService.GetAllIndexers().Select(indexer => new AppSyncLocalIndexer
            {
                Id = indexer.Id,
                Name = indexer.Name,
                IsConfigured = indexer.IsConfigured,
                HasSavedConfig = File.Exists(_indexerConfigurationService.GetIndexerConfigFilePath(indexer.Id)),
                Replaces = indexer.Replaces,
                Categories = indexer.IsConfigured
                    ? indexer.TorznabCaps.Categories.GetTorznabCategoryList().Select(c => c.ID).ToList()
                    : new List<int>()
            }).ToList();
            if (loadedIndexers.Count == 0)
                throw new AppSyncException("No indexers are loaded in Jackett");

            var client = _clients[app.Type];
            var remoteIndexers = await client.GetIndexersAsync(connection, cancellationToken).ConfigureAwait(false);
            return AppSyncPlanner.BuildPlan(app, client.Categories, loadedIndexers, remoteIndexers, apiKeyHash);
        }

        private async Task DeleteIndexerAsync(AppSyncApp app, AppSyncConnection connection, AppSyncAction action,
                                              CancellationToken cancellationToken)
        {
            await _clients[app.Type].DeleteIndexerAsync(connection, action, cancellationToken).ConfigureAwait(false);
            UpdateApp(app, current => current.OwnedIndexers.RemoveAll(r => r.RemoteId == action.RemoteId));
        }

        // Saved after each change, so nothing is lost if Jackett is stopped in the middle of a sync
        private void SetOwnedIndexer(AppSyncApp app, string remoteId, AppSyncAction action, string apiKeyHash) =>
            UpdateApp(app, current =>
            {
                current.PendingIndexers.RemoveAll(r => r.IndexerId == action.IndexerId);
                current.OwnedIndexers.RemoveAll(r => r.RemoteId == remoteId || r.RemoteId == action.RemoteId);
                current.OwnedIndexers.Add(new AppSyncOwnedIndexer
                {
                    IndexerId = action.IndexerId,
                    RemoteId = remoteId,
                    Name = action.OwnedName,
                    BaseUrl = action.BaseUrl,
                    ApiKeyHash = apiKeyHash
                });
            });

        // Saved before the request, because Jackett may stop waiting for it or be restarted
        private void SetPendingIndexer(AppSyncApp app, AppSyncAction action, string apiKeyHash) =>
            UpdateApp(app, current =>
            {
                current.PendingIndexers.RemoveAll(r => r.IndexerId == action.IndexerId);
                current.PendingIndexers.Add(new AppSyncOwnedIndexer
                {
                    IndexerId = action.IndexerId,
                    Name = action.OwnedName,
                    BaseUrl = action.BaseUrl,
                    ApiKeyHash = apiKeyHash
                });
            });

        private void UpdateApp(AppSyncApp snapshot, Action<AppSyncApp> update)
        {
            lock (_stateLock)
            {
                var current = _config.Apps.FirstOrDefault(a => a.Id == snapshot.Id);
                if (current == null || current.Type != snapshot.Type || current.Url != snapshot.Url)
                    return;

                update(current);
                Save();
            }
        }

        private void Save() => _configurationService.SaveConfig(_config);

        private AppSyncApp GetApp(string id) =>
            _config.Apps.FirstOrDefault(a => a.Id == id) ?? throw new KeyNotFoundException("The app does not exist");

        private AppSyncApp GetSnapshot(string id)
        {
            lock (_stateLock)
                return Copy(GetApp(id));
        }

        private AppSyncConnection GetConnection(AppSyncApp app) =>
            new AppSyncConnection
            {
                Url = app.Url,
                ApiKey = GetApiKey(app)
            };

        private string GetApiKey(AppSyncApp app)
        {
            try
            {
                return _protectionService.UnProtect(app.ApiKey);
            }
            catch (CryptographicException)
            {
                throw new AppSyncException($"The API key of {app.Name} cannot be decrypted. Enter it again");
            }
        }

        private void ApplyUpdate(AppSyncApp app, AppSyncAppRequest request)
        {
            CheckSavedApiKeyUse(app, request);
            if (app.Type != request.Type || app.Url != NormalizeUrl(request.Url))
                app.PendingIndexers.Clear();
            if (app.Type != request.Type)
                app.OwnedIndexers.Clear();
            else if (app.Url != NormalizeUrl(request.Url))
                app.OwnedIndexers.ForEach(record => record.NeedsConfirmation = true);

            ApplyRequest(app, request);
        }

        private void ApplyRequest(AppSyncApp app, AppSyncAppRequest request)
        {
            app.Name = request.Name.Trim();
            app.Type = request.Type;
            app.Url = NormalizeUrl(request.Url);
            app.JackettUrl = string.IsNullOrWhiteSpace(request.JackettUrl) ? null : NormalizeUrl(request.JackettUrl);
            app.NameSuffix = string.IsNullOrWhiteSpace(request.NameSuffix) ? null : request.NameSuffix.Trim();
            app.Enabled = request.Enabled;
            app.ExcludedIndexers = (request.ExcludedIndexers ?? new List<string>())
                                   .Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim())
                                   .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            app.SyncCategories = NormalizeCategories(request.SyncCategories);
            app.SyncAnimeCategories = _clients[request.Type].Categories.DefaultAnimeCategories != null
                ? NormalizeCategories(request.SyncAnimeCategories)
                : null;
            app.IndexerSettings = request.IndexerSettings ?? new AppSyncIndexerSettings();
            if (!string.IsNullOrWhiteSpace(request.ApiKey))
                app.ApiKey = _protectionService.Protect(request.ApiKey.Trim());
        }

        private static List<int> NormalizeCategories(List<int> categories) =>
            categories?.Distinct().OrderBy(c => c).ToList();

        private void Validate(AppSyncAppRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                throw new ArgumentException("The name is required");
            if (!Enum.IsDefined(typeof(AppSyncAppType), request.Type))
                throw new ArgumentException("The app type is not valid");
            if (request.SyncCategories?.Count == 0)
                throw new ArgumentException("Select at least one sync category");
            var categories = (request.SyncCategories ?? new List<int>()).Concat(request.SyncAnimeCategories ?? new List<int>());
            if (!_clients[request.Type].Categories.AreAvailable(categories))
                throw new ArgumentException($"Some of the categories are not available in {request.Type}");
            if (request.IndexerSettings?.MinimumSeeders < 0)
                throw new ArgumentException("The minimum seeders cannot be negative");
            if (request.IndexerSettings?.SeedRatio <= 0)
                throw new ArgumentException("The seed ratio must be greater than 0");
            ValidateUrl(request.Url, "app");
            if (!string.IsNullOrWhiteSpace(request.JackettUrl))
                ValidateUrl(request.JackettUrl, "Jackett");
            else if (GetDefaultJackettUrl() == null)
                throw new ArgumentException(MissingJackettUrlMessage);
        }

        // Otherwise anyone with access to the dashboard could get the saved API key by sending it to their own server
        private static void CheckSavedApiKeyUse(AppSyncApp app, AppSyncAppRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.ApiKey) && GetServer(app.Url) != GetServer(request.Url))
                throw new ArgumentException("The app URL is of another server. Enter the API key again");
        }

        private static string GetServer(string url) => new Uri(url.Trim()).GetLeftPart(UriPartial.Authority);

        // Read each time, so the apps that use it follow the changes in the server configuration
        private string GetDefaultJackettUrl() =>
            string.IsNullOrWhiteSpace(_serverConfig.BaseUrlOverride)
                ? null
                : $"{NormalizeUrl(_serverConfig.BaseUrlOverride)}/{_serverConfig.BasePathOverride?.Trim('/')}".TrimEnd('/');

        private static void ValidateUrl(string url, string name)
        {
            if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                uri.Query.Length > 0 || uri.Fragment.Length > 0)
                throw new ArgumentException($"The {name} URL is not valid. It must be like http://host:port");
            // it would be saved and shown in clear text
            if (uri.UserInfo.Length > 0)
                throw new ArgumentException($"The {name} URL must not include a user or password");
        }

        private static string NormalizeUrl(string url) => url.Trim().TrimEnd('/');

        private async Task CleanseErrorsAsync(AppSyncConnection connection, Func<Task> request)
        {
            try
            {
                await request().ConfigureAwait(false);
            }
            catch (AppSyncException e)
            {
                throw new AppSyncException(Cleanse(e.Message, connection.ApiKey));
            }
        }

        // The apps may include in their errors the URL they requested, which contains the Jackett API key
        private string Cleanse(string message, string appApiKey)
        {
            foreach (var secret in new[] { _serverConfig.APIKey, appApiKey })
            {
                if (!string.IsNullOrEmpty(secret))
                    message = message.Replace(secret, "(removed)");
            }

            // cut at the end, because a part of a key would not be recognized
            message = CleanseLogMessage.Cleanse(message);
            return message.Length > MaxErrorLength ? message.Substring(0, MaxErrorLength) + "..." : message;
        }

        private static string HashApiKey(string apiKey) => (apiKey ?? "").SHA256Hash();

        private static AppSyncIndexerResult ToResult(AppSyncAction action) =>
            new AppSyncIndexerResult
            {
                IndexerId = action.IndexerId,
                Name = action.NewName ?? action.Name,
                Action = action.Type
            };

        // The Jackett URL of the copy is the one that has to be used, not the one that is saved
        private AppSyncApp Copy(AppSyncApp app) =>
            new AppSyncApp
            {
                Id = app.Id,
                Name = app.Name,
                Type = app.Type,
                Url = app.Url,
                ApiKey = app.ApiKey,
                JackettUrl = app.JackettUrl ?? GetDefaultJackettUrl(),
                NameSuffix = app.NameSuffix,
                Enabled = app.Enabled,
                ExcludedIndexers = app.ExcludedIndexers.ToList(),
                SyncCategories = app.SyncCategories?.ToList(),
                SyncAnimeCategories = app.SyncAnimeCategories?.ToList(),
                IndexerSettings = app.IndexerSettings,
                LastResult = app.LastResult,
                OwnedIndexers = app.OwnedIndexers.Select(Copy).ToList(),
                PendingIndexers = app.PendingIndexers.Select(Copy).ToList()
            };

        private static AppSyncOwnedIndexer Copy(AppSyncOwnedIndexer record) =>
            new AppSyncOwnedIndexer
            {
                IndexerId = record.IndexerId,
                RemoteId = record.RemoteId,
                Name = record.Name,
                BaseUrl = record.BaseUrl,
                ApiKeyHash = record.ApiKeyHash,
                NeedsConfirmation = record.NeedsConfirmation
            };

        private AppSyncAppResponse ToResponse(AppSyncApp app) =>
            new AppSyncAppResponse
            {
                Id = app.Id,
                Name = app.Name,
                Type = app.Type,
                Url = app.Url,
                HasApiKey = !string.IsNullOrEmpty(app.ApiKey),
                JackettUrl = app.JackettUrl,
                NameSuffix = app.NameSuffix,
                Enabled = app.Enabled,
                ExcludedIndexers = app.ExcludedIndexers.ToList(),
                SyncCategories = app.SyncCategories?.ToList(),
                SyncAnimeCategories = app.SyncAnimeCategories?.ToList(),
                IndexerSettings = app.IndexerSettings,
                IsSyncing = (app.Enabled && _requestedIds.Contains(app.Id)) ||
                            _nextSyncIds.Contains(app.Id) || _runningSyncIds.Contains(app.Id),
                Progress = _runningId == app.Id ? _progress : null,
                LastResult = app.LastResult
            };
    }
}
