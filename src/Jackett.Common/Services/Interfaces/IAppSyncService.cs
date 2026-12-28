using System.Collections.Generic;
using System.Threading.Tasks;
using Jackett.Common.Models.DTO;

namespace Jackett.Common.Services.Interfaces
{
    public interface IAppSyncService
    {
        List<AppSyncAppResponse> GetApps();

        Task<AppSyncAppResponse> AddAppAsync(AppSyncAppRequest request);

        AppSyncAppResponse UpdateApp(string id, AppSyncAppRequest request);

        Task RemoveIndexersAsync(string id);

        void DeleteApp(string id);

        Task TestConnectionAsync(AppSyncAppRequest request, string id = null);

        Task<AppSyncRunResult> PreviewAsync(string id);

        Task SyncAsync(string id);

        Task SyncAllAsync();

        void RequestSync();

        void RequestSyncAfterBaseUrlChange();

        void Start();
    }
}
