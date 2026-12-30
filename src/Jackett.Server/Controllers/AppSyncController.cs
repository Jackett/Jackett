using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Jackett.Common.Exceptions;
using Jackett.Common.Models.Config;
using Jackett.Common.Models.DTO;
using Jackett.Common.Services.AppSync;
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
                case AppSyncException _:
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

        [HttpGet("categories")]
        public IReadOnlyDictionary<AppSyncAppType, AppSyncCategories> Categories() =>
            _appSyncService.GetCategories();

        [HttpPost]
        public async Task<AppSyncAppResponse> AddAsync([FromBody] AppSyncAppRequest request) =>
            await _appSyncService.AddAppAsync(request);

        [HttpPut("{id}")]
        public AppSyncAppResponse Update(string id, [FromBody] AppSyncAppRequest request) =>
            _appSyncService.UpdateApp(id, request);

        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteAsync(string id, [FromQuery] bool removeIndexers = false)
        {
            if (removeIndexers)
                await _appSyncService.RemoveIndexersAsync(id);
            _appSyncService.DeleteApp(id);
            return NoContent();
        }

        [HttpPost("test")]
        public async Task<IActionResult> TestAsync([FromBody] AppSyncAppRequest request, [FromQuery] string id = null)
        {
            await _appSyncService.TestConnectionAsync(request, id);
            return NoContent();
        }

        [HttpPost("{id}/preview")]
        public async Task<AppSyncRunResult> PreviewAsync(string id) => await _appSyncService.PreviewAsync(id);

        [HttpPost("{id}/preview-update")]
        public async Task<AppSyncRunResult> PreviewUpdateAsync(string id, [FromBody] AppSyncAppRequest request) =>
            await _appSyncService.PreviewUpdateAsync(id, request);

        [HttpPost("{id}/sync")]
        public async Task<IActionResult> SyncAsync(string id)
        {
            await _appSyncService.SyncAsync(id);
            return NoContent();
        }

        [HttpPost("sync")]
        public async Task<IActionResult> SyncAllAsync()
        {
            await _appSyncService.SyncAllAsync();
            return NoContent();
        }
    }
}
