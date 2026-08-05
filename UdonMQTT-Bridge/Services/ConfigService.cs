using System.IO;
using System.Text.Json;

namespace UdonMQTT_Bridge.Services
{
    public class ConfigService
    {
        private const string DefaultFolderName = "UdonMQTT";
        private const string ConfigFileName    = "mqtt_config.json";

        /// <summary>
        /// Root directory for the config file and rotated log files. Defaults to
        /// <c>%LocalAppData%\UdonMQTT</c>; overridable at startup via <c>--config-dir</c>.
        /// </summary>
        public static string DataDir { get; private set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DefaultFolderName);

        public static string ConfigFilePath => Path.Combine(DataDir, ConfigFileName);

        /// <summary>CLI config overrides (property name → value). Applied on load, never persisted.</summary>
        public static IReadOnlyDictionary<string, object?> Overrides { get; private set; }
            = new Dictionary<string, object?>();

        /// <summary>Overrides the data directory (config + logs). Call once at startup, before any load.</summary>
        public static void SetConfigDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            DataDir = Path.GetFullPath(dir);
            Directory.CreateDirectory(DataDir);
        }

        /// <summary>Registers CLI config overrides. Call once at startup, before any load.</summary>
        public static void SetOverrides(IReadOnlyDictionary<string, object?>? overrides)
            => Overrides = overrides ?? new Dictionary<string, object?>();

        /// <summary>Loads the UdonMQTT config (creating defaults if missing), then applies CLI overrides.</summary>
        public UdonMQTT.Config LoadConfig()
        {
            Directory.CreateDirectory(DataDir);
            var config = new UdonMQTT.Config().LoadOrCreateConfig(ConfigFilePath);
            if (Overrides.Count > 0)
            {
                ConfigOverrides.Apply(config, Overrides);
                // Overrides bypass LoadOrCreateConfig's clamps — re-apply the wire-protocol
                // hard limits or a CLI value can make the world silently drop every line.
                UdonMQTT.Config.ApplyLimits(config);
            }
            return config;
        }

        /// <summary>
        /// Persists the config to the shared config file. CLI overrides are NOT written: the
        /// on-disk values for any overridden property are restored before saving, so command-line
        /// overrides stay transient.
        /// </summary>
        public void SaveConfig(UdonMQTT.Config config)
        {
            Directory.CreateDirectory(DataDir);

            if (Overrides.Count > 0)
            {
                var baseline = new UdonMQTT.Config().LoadOrCreateConfig(ConfigFilePath);
                var toSave = Clone(config);
                ConfigOverrides.Restore(toSave, baseline, Overrides.Keys);
                toSave.SaveConfig(toSave, ConfigFilePath);
            }
            else
            {
                config.SaveConfig(config, ConfigFilePath);
            }
        }

        private static UdonMQTT.Config Clone(UdonMQTT.Config c)
            => JsonSerializer.Deserialize<UdonMQTT.Config>(JsonSerializer.Serialize(c))!;
    }
}
