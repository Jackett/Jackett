using System.Collections.Generic;
using System.Threading.Tasks;
using Jackett.Common.Models.DTO;

namespace Jackett.Common.Services.Interfaces
{
    /// <summary>
    /// Keeps the indexers of Sonarr, Radarr and Lidarr in sync with the ones configured in Jackett.
    /// Throws KeyNotFoundException if the app does not exist, ArgumentException if the settings are not valid, and
    /// ArrException if the app returns an error. The messages do not contain API keys.
    /// </summary>
    public interface IAppSyncService
    {
        List<AppSyncAppResponse> GetApps();

        /// <summary>
        /// Adds an app if it is possible to connect to it. It is disabled until it is updated, so the user can preview the
        /// changes first
        /// </summary>
        Task<AppSyncAppResponse> AddAppAsync(AppSyncAppRequest request);

        /// <summary>Updates an app, stops its running sync, and requests a new one if it is enabled</summary>
        AppSyncAppResponse UpdateApp(string id, AppSyncAppRequest request);

        /// <summary>
        /// Deletes from the app the indexers managed by Jackett. The app is disabled first, so they are not added again
        /// </summary>
        Task RemoveIndexersAsync(string id);

        /// <summary>Forgets the app. Its indexers are not deleted</summary>
        void DeleteApp(string id);

        /// <param name="request">Settings to test, saved or not</param>
        /// <param name="id">App that provides the API key when the request does not include it</param>
        Task TestConnectionAsync(AppSyncAppRequest request, string id = null);

        /// <summary>Returns what a sync would do, without changing anything</summary>
        Task<AppSyncRunResult> PreviewAsync(string id);

        /// <summary>
        /// Synchronizes an app and waits until it finishes. Sync errors are not thrown, they are in the last result
        /// </summary>
        Task SyncAsync(string id);

        /// <summary>Synchronizes all the enabled apps and waits until it finishes</summary>
        Task SyncAllAsync();

        /// <summary>
        /// Requests a sync of all the enabled apps in the background. Returns immediately and never throws.
        /// Several requests in a row result in only one sync.
        /// </summary>
        void RequestSync();

        /// <summary>Like RequestSync, but only for the apps that use the Base URL Override</summary>
        void RequestSyncAfterBaseUrlChange();

        /// <summary>Starts the periodic sync, which recovers from trackers and apps that were down</summary>
        void Start();
    }
}
