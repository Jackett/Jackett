using System.Text.Json.Serialization;

namespace Jackett.Common.Models.IndexerConfig
{
    public class ConfigurationDataAPIKeyAndMetaKey : ConfigurationData
    {
        [JsonPropertyOrder(1)]
        public StringConfigurationItem ApiKey { get; private set; }

        [JsonPropertyOrder(2)]
        public StringConfigurationItem MetaApiKey { get; private set; }

        [JsonPropertyOrder(3)]
        public DisplayInfoConfigurationItem Instructions { get; private set; }

        public ConfigurationDataAPIKeyAndMetaKey(string instructionMessageOptional = null)
        {
            ApiKey = new StringConfigurationItem("API Key");
            MetaApiKey = new StringConfigurationItem("Meta API Key");
            Instructions = new DisplayInfoConfigurationItem("", instructionMessageOptional);
        }
    }
}
