using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Jackett.Common.Exceptions;
using Jackett.Common.Models.DTO;
using Jackett.Common.Services.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jackett.Server.Controllers
{
    // Expected errors do not need a stack trace, unlike the ones handled by CustomExceptionHandler
    public class AppSyncExceptionFilterAttribute : ExceptionFilterAttribute
    {
        public override void OnException(ExceptionContext context)
        {
            var error = new
            {
                result = "error",
                error = context.Exception.Message
            };

            switch (context.Exception)
            {
                case KeyNotFoundException _:
                    context.Result = new NotFoundObjectResult(error);
                    break;
                case ArgumentException _:
                case ArrException _:
                    context.Result = new BadRequestObjectResult(error);
                    break;
            }
        }
    }

    [ApiController]
    [AppSyncExceptionFilter]
    [Route("api/v2.0/apps")]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public class AppSyncController : Controller
    {
        private readonly IAppSyncService _appSyncService;

        public AppSyncController(IAppSyncService appSyncService)
        {
            _appSyncService = appSyncService;
        }

        [HttpGet]
        public List<AppSyncAppResponse> Apps() => _appSyncService.GetApps();

        [HttpPost]
        public Task<AppSyncAppResponse> AddAsync([FromBody] AppSyncAppRequest request) => _appSyncService.AddAppAsync(request);

        [HttpPut("{id}")]
        public AppSyncAppResponse Update(string id, [FromBody] AppSyncAppRequest request) =>
            _appSyncService.UpdateApp(id, request);

        /// <param name="id">App to delete</param>
        /// <param name="removeIndexers">Also delete its indexers from the app. If it fails, the app is not deleted</param>
        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteAsync(string id, [FromQuery] bool removeIndexers = false)
        {
            if (removeIndexers)
                await _appSyncService.RemoveIndexersAsync(id);
            _appSyncService.DeleteApp(id);
            return NoContent();
        }

        /// <param name="request">Settings to test, saved or not</param>
        /// <param name="id">Saved app that provides the API key when it is not in the request</param>
        [HttpPost("test")]
        public async Task<IActionResult> TestAsync([FromBody] AppSyncAppRequest request, [FromQuery] string id = null)
        {
            await _appSyncService.TestConnectionAsync(request, id);
            return NoContent();
        }

        [HttpPost("{id}/preview")]
        public Task<AppSyncRunResult> PreviewAsync(string id) => _appSyncService.PreviewAsync(id);

        // A sync can take minutes, so these do not wait for it. IsSyncing and LastResult tell how it goes
        [HttpPost("{id}/sync")]
        public IActionResult Sync(string id)
        {
            _ = _appSyncService.SyncAsync(id);
            return Accepted();
        }

        [HttpPost("sync")]
        public IActionResult SyncAll()
        {
            _ = _appSyncService.SyncAllAsync();
            return Accepted();
        }
    }
}
