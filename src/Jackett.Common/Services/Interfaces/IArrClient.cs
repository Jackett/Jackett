using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jackett.Common.Services.AppSync;
using Newtonsoft.Json.Linq;

namespace Jackett.Common.Services.Interfaces
{
    /// <summary>
    /// API client for Sonarr, Radarr and Lidarr. All the methods throw ArrException if something goes wrong.
    /// </summary>
    public interface IArrClient
    {
        /// <summary>Checks that the app is reachable, accepts the API key and is of the expected type</summary>
        Task TestConnectionAsync(ArrConnection connection, CancellationToken cancellationToken = default);

        Task<List<AppSyncRemoteIndexer>> GetIndexersAsync(ArrConnection connection,
                                                          CancellationToken cancellationToken = default);

        /// <summary>Returns the template required to create indexers. It can be reused for several of them</summary>
        Task<JObject> GetTemplateAsync(ArrConnection connection, CancellationToken cancellationToken = default);

        /// <summary>Creates an indexer and returns the ID assigned by the app</summary>
        Task<int> CreateIndexerAsync(ArrConnection connection, JObject template, AppSyncAction action, string jackettApiKey,
                                     CancellationToken cancellationToken = default);

        /// <summary>Updates an indexer, unless it has changed in the app since the plan was made</summary>
        Task UpdateIndexerAsync(ArrConnection connection, AppSyncAction action, string jackettApiKey,
                                CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes an indexer, unless it has changed in the app since the plan was made.
        /// It is not an error if it no longer exists.
        /// </summary>
        Task DeleteIndexerAsync(ArrConnection connection, AppSyncAction action, CancellationToken cancellationToken = default);
    }
}
