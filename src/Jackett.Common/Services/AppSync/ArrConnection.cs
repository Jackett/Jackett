namespace Jackett.Common.Services.AppSync
{
    public class ArrConnection
    {
        public string Url { get; set; }

        public string ApiKey { get; set; }

        // Set by the client in the first request
        public string ApiVersion { get; set; }
    }
}
