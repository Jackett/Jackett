using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jackett.Common.Models.Config;
using Jackett.Common.Services.AppSync;
using Newtonsoft.Json.Linq;

namespace Jackett.Common.Services.Interfaces
{
    public interface IArrClient
    {
        AppSyncAppType Type { get; }

        AppSyncCategories Categories { get; }

        Task TestConnectionAsync(ArrConnection connection, CancellationToken cancellationToken = default);

        Task<List<AppSyncRemoteIndexer>> GetIndexersAsync(ArrConnection connection,
                                                          CancellationToken cancellationToken = default);

        Task<JObject> GetTemplateAsync(ArrConnection connection, CancellationToken cancellationToken = default);

        Task<int> CreateIndexerAsync(ArrConnection connection, JObject template, AppSyncAction action, string jackettApiKey,
                                     CancellationToken cancellationToken = default);

        Task UpdateIndexerAsync(ArrConnection connection, AppSyncAction action, string jackettApiKey,
                                CancellationToken cancellationToken = default);

        Task DeleteIndexerAsync(ArrConnection connection, AppSyncAction action, CancellationToken cancellationToken = default);
    }
}
