using System.Collections.Generic;
using System.Threading.Tasks;
using Jackett.Common.Models.Config;
using Jackett.Common.Models.DTO;
using Jackett.Common.Services.AppSync;

namespace Jackett.Common.Services.Interfaces
{
    public interface IAppSyncService
    {
        List<AppSyncAppResponse> GetApps();

        IReadOnlyDictionary<AppSyncAppType, AppSyncCategories> GetCategories();

        Task<AppSyncAppResponse> AddAppAsync(AppSyncAppRequest request);

        AppSyncAppResponse UpdateApp(string id, AppSyncAppRequest request);

        Task RemoveIndexersAsync(string id);

        void DeleteApp(string id);

        Task TestConnectionAsync(AppSyncAppRequest request, string id = null);

        Task<AppSyncRunResult> PreviewAsync(string id);

        Task<AppSyncRunResult> PreviewUpdateAsync(string id, AppSyncAppRequest request);

        Task SyncAsync(string id);

        Task SyncAllAsync();

        void RequestSync();

        void RequestSyncAfterBaseUrlChange();

        void Start();
    }
}
