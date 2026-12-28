using Jackett.Common.Models.Config;

namespace Jackett.Common.Services.AppSync
{
    public class ArrConnection
    {
        public AppSyncAppType Type { get; set; }
        public string Url { get; set; }

        public string ApiKey { get; set; }
    }
}
