using System.IO;

namespace UdonMQTT_Bridge.Services
{
    public class ConfigService
    {
        public static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UdonMQTT");

        public static readonly string ConfigFilePath = Path.Combine(DataDir, "mqtt_config.json");

        /// <summary>Loads the UdonMQTT config (creates with defaults if missing).</summary>
        public UdonMQTT.Config LoadConfig()
        {
            Directory.CreateDirectory(DataDir);
            return new UdonMQTT.Config().LoadOrCreateConfig(ConfigFilePath);
        }

        /// <summary>Persists the config to the shared config file.</summary>
        public void SaveConfig(UdonMQTT.Config config)
        {
            Directory.CreateDirectory(DataDir);
            config.SaveConfig(config, ConfigFilePath);
        }

    }
}
