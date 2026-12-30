using Newtonsoft.Json.Linq;

namespace Jackett.Common.Services.AppSync
{
    public class AppSyncConnection
    {
        public string Url { get; set; }

        public string ApiKey { get; set; }

        // Set by the client in the first request
        public string ApiVersion { get; set; }

        // Set by the clients that need it, to request it only once per sync
        public JObject IndexerTemplate { get; set; }
    }
}
