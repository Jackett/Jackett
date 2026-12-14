namespace Jackett.Common.Models.IndexerConfig.Bespoke
{
    internal class ConfigurationDataYemaPT : ConfigurationData
    {
        public PasswordConfigurationItem ApiKey { get; } = new PasswordConfigurationItem("API Key");
        public DisplayInfoConfigurationItem ApiKeyInfo { get; } = new DisplayInfoConfigurationItem("API Key Info",
            "Create an API Auth Key under 个人中心 → 安全设置 → API Auth Key. Paste the key without a Bearer prefix.");
        public BoolConfigurationItem FreeleechOnly { get; } = new BoolConfigurationItem("Search freeleech only");
    }
}
