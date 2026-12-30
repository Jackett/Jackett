using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jackett.Common.Models.Config;
using Jackett.Common.Services.AppSync;

namespace Jackett.Common.Services.Interfaces
{
    public interface IAppSyncClient
    {
        AppSyncAppType Type { get; }

        AppSyncCategories Categories { get; }

        Task TestConnectionAsync(AppSyncConnection connection, CancellationToken cancellationToken = default);

        Task<List<AppSyncRemoteIndexer>> GetIndexersAsync(AppSyncConnection connection,
                                                          CancellationToken cancellationToken = default);

        // Returns the ID of the new indexer in the app
        Task<string> CreateIndexerAsync(AppSyncConnection connection, AppSyncAction action, string jackettApiKey,
                                        CancellationToken cancellationToken = default);

        Task UpdateIndexerAsync(AppSyncConnection connection, AppSyncAction action, string jackettApiKey,
                                CancellationToken cancellationToken = default);

        Task DeleteIndexerAsync(AppSyncConnection connection, AppSyncAction action, CancellationToken cancellationToken = default);
    }
}
