using System;
using System.IO;
using System.Text.Json;

namespace UdonMQTT
{
    public class Config
    {
        public string BrokerAddress { get; set; }
        public int Port { get; set; }
        public string BaseTopic { get; set; }
        public string JoinWorldTopic { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        public bool UseTLS { get; set; }
        public bool AllowUntrustedCert { get; set; }
        public bool IgnoreCertErrors { get; set; }
        public int LogparserIntervalMS { get; set; }
        public int ChunkIntervalMS { get; set; }
        public int ChunkSize { get; set; }
        public int KeyUpdateIntervalMinutes { get; set; }
        public int KeyGracePeriodMinutes { get; set; }
        public string PrometheusMetricsHost { get; set; }
        public int PrometheusMetricsPort { get; set; }
        public int MaxCharsPerSecond { get; set; }
        public int MinLineIntervalMs { get; set; }
        public int MaxBurstChars { get; set; }
        public int MaxMessageSizeBytes { get; set; }
        public int MaxBatchContainerBytes { get; set; }
        public int MaxRecordsPerLine { get; set; }
        public int MaxRecordsPerConnectionPerLine { get; set; }
        public int PerConnectionMinIntervalMs { get; set; }
        // Deprecated: never consumed by LogParser. Kept so existing config files and CLI
        // overrides don't break; no longer exposed in the settings UI.
        public int LogSearchTimeoutSeconds { get; set; }

        public int MinVrcProcessSeconds { get; set; }
        // World marked disconnected when no PING arrives for this long (world pings ~every 10 s)
        public int PingTimeoutSeconds { get; set; }

        public bool DebugMode { get; set; }
        public bool AutoStartOnLaunch { get; set; }

        // "keyboard" types each line into the VRChat window; "midi" sends it as frames over a virtual MIDI port
        // (the world needs an UdonMQTTMidiIngress, VRChat runs with --midi=<MidiDeviceName>)
        public string IngressMode { get; set; }
        public string MidiDeviceName { get; set; }
        public int MidiEventsPerFrame { get; set; }
        // A frame without an answer this long gets a query; the world answers with its last accepted frame
        public int MidiQueryAfterMs { get; set; }
        public int MidiAckTimeoutSeconds { get; set; }
        // Opt-in: when frames stop reaching VRChat (its MIDI reader died, port muted), type on until the next
        // VRChat client. Off: lines wait for MIDI (or are dropped once VRChat logged a MIDI read error).
        public bool MidiFallbackToKeyboard { get; set; }

        // A build without keyboard ingress sends over MIDI whatever the file says; the stored value is kept
        [System.Text.Json.Serialization.JsonIgnore]
        public bool UsesMidiIngress =>
            !BuildFeatures.KeyboardIngress || string.Equals(IngressMode, "midi", StringComparison.OrdinalIgnoreCase);

        [System.Text.Json.Serialization.JsonIgnore]
        public bool FallsBackToKeyboard => BuildFeatures.KeyboardIngress && MidiFallbackToKeyboard;

        /// <summary>
        /// Central place for all default values.
        /// When adding new config properties, define their defaults here.
        /// </summary>
        private static Config CreateDefaultConfig()
        {
            return new Config
            {
                BrokerAddress = "localhost",
                Port = 1883,
                BaseTopic = "udonmqtt",
                JoinWorldTopic = "udonmqtt/bridge/joinworld",
                Username = "udonmqtt",
                Password = "udonmqtt",
                UseTLS = false,
                AllowUntrustedCert = false,
                IgnoreCertErrors = false,
                LogparserIntervalMS = 50,
                ChunkIntervalMS = 16,
                ChunkSize = 16,                         // VRChat on Unity 6 drops anything past ~16 chars of one WM_CHAR burst
                KeyUpdateIntervalMinutes = 1,
                KeyGracePeriodMinutes = 1,
                PrometheusMetricsHost = "127.0.0.1",
                PrometheusMetricsPort = 9100,
                MaxCharsPerSecond = 800,
                MinLineIntervalMs = 100,                // '|' line-delimiter pacing — batching window and world-side line-decode rate bound
                MaxBurstChars = 1600,
                MaxMessageSizeBytes = 4096,
                MaxBatchContainerBytes = 1200,          // 1600 base64 chars = one full burst per line
                MaxRecordsPerLine = 16,
                MaxRecordsPerConnectionPerLine = 2,
                PerConnectionMinIntervalMs = 700,       // 2 records / 700 ms ≈ 2.86/s per connection, under NetworkCalling relay caps (TTT: 3/s)
                LogSearchTimeoutSeconds = 30,
                MinVrcProcessSeconds = 20,
                PingTimeoutSeconds = 35,                // 3 missed 10 s pings + margin
                DebugMode = false,
                AutoStartOnLaunch = false,
                IngressMode = "midi",                   // a config file without the field predates MIDI and stays on keyboard
                MidiDeviceName = "UdonMQTT",
                MidiEventsPerFrame = 64,                // VRChat reads at most 128 events per frame; 64 keeps a frame plus its resend inside that
                MidiQueryAfterMs = 1000,
                MidiAckTimeoutSeconds = 30,
                MidiFallbackToKeyboard = false
            };
        }

        public Config LoadOrCreateConfig(string configFilePath)
        {
            Config config = null;

            JsonDocument rawDoc = null;

            if (File.Exists(configFilePath))
            {
                try
                {
                    string json = File.ReadAllText(configFilePath);
                    config = JsonSerializer.Deserialize<Config>(json);
                    rawDoc = JsonDocument.Parse(json);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Failed to read/parse config, using defaults. Error: " + ex.Message);
                    config = null;
                }
            }

            var defaultConfig = CreateDefaultConfig();

            // If file doesn't exist or couldn't be parsed: create full default config
            if (config == null)
            {
                config = defaultConfig;
                SaveConfig(config, configFilePath);
                Console.WriteLine("Default MQTT config created at: " + configFilePath);
                return config;
            }

            // Merge: fill missing/zero/empty values from defaults (for new settings)
            bool changed = false;

            if (string.IsNullOrWhiteSpace(config.BrokerAddress))
            {
                config.BrokerAddress = defaultConfig.BrokerAddress;
                changed = true;
            }

            if (config.Port == 0)
            {
                config.Port = defaultConfig.Port;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(config.BaseTopic))
            {
                config.BaseTopic = defaultConfig.BaseTopic;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(config.JoinWorldTopic))
            {
                config.JoinWorldTopic = defaultConfig.JoinWorldTopic;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(config.Username))
            {
                config.Username = defaultConfig.Username;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(config.Password))
            {
                config.Password = defaultConfig.Password;
                changed = true;
            }

            // UseTLS, AllowUntrustedCert, IgnoreCertErrors are left as-is (false is valid user value).
            // DebugMode and AutoStartOnLaunch use key-presence checks below.

            if (config.LogparserIntervalMS <= 0)
            {
                config.LogparserIntervalMS = defaultConfig.LogparserIntervalMS;
                changed = true;
            }

            if (config.ChunkIntervalMS <= 0)
            {
                config.ChunkIntervalMS = defaultConfig.ChunkIntervalMS;
                changed = true;
            }

            if (config.ChunkSize <= 0)
            {
                config.ChunkSize = defaultConfig.ChunkSize;
                changed = true;
            }

            if (config.KeyUpdateIntervalMinutes <= 0)
            {
                config.KeyUpdateIntervalMinutes = defaultConfig.KeyUpdateIntervalMinutes;
                changed = true;
            }

            if (config.KeyGracePeriodMinutes <= 0)
            {
                config.KeyGracePeriodMinutes = defaultConfig.KeyGracePeriodMinutes;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(config.PrometheusMetricsHost))
            {
                config.PrometheusMetricsHost = defaultConfig.PrometheusMetricsHost;
                changed = true;
            }

            if (config.PrometheusMetricsPort == 0)
            {
                config.PrometheusMetricsPort = defaultConfig.PrometheusMetricsPort;
                changed = true;
            }

            if (config.MaxCharsPerSecond <= 0)
            {
                config.MaxCharsPerSecond = defaultConfig.MaxCharsPerSecond;
                changed = true;
            }

            // Pre-rename config files store this value as "MinNewlineIntervalMs";
            // honor it so a user-set value survives the rename (the re-save below
            // writes the new key).
            if (config.MinLineIntervalMs <= 0 && rawDoc != null
                && rawDoc.RootElement.TryGetProperty("MinNewlineIntervalMs", out var legacyLineInterval))
            {
                if (legacyLineInterval.ValueKind == JsonValueKind.Number
                    && legacyLineInterval.TryGetInt32(out int legacyLineIntervalMs)
                    && legacyLineIntervalMs > 0)
                {
                    config.MinLineIntervalMs = legacyLineIntervalMs;
                }
                else
                {
                    Console.WriteLine($"Ignoring invalid legacy MinNewlineIntervalMs value '{legacyLineInterval}'; using the MinLineIntervalMs default.");
                }
                changed = true;
            }

            if (config.MinLineIntervalMs <= 0)
            {
                config.MinLineIntervalMs = defaultConfig.MinLineIntervalMs;
                changed = true;
            }

            if (config.MaxBurstChars <= 0)
            {
                config.MaxBurstChars = defaultConfig.MaxBurstChars;
                changed = true;
            }

            if (config.MaxMessageSizeBytes <= 0)
            {
                config.MaxMessageSizeBytes = defaultConfig.MaxMessageSizeBytes;
                changed = true;
            }

            if (config.MaxBatchContainerBytes <= 0)
            {
                config.MaxBatchContainerBytes = defaultConfig.MaxBatchContainerBytes;
                changed = true;
            }

            if (config.MaxRecordsPerLine <= 0)
            {
                config.MaxRecordsPerLine = defaultConfig.MaxRecordsPerLine;
                changed = true;
            }

            if (config.MaxRecordsPerConnectionPerLine <= 0)
            {
                config.MaxRecordsPerConnectionPerLine = defaultConfig.MaxRecordsPerConnectionPerLine;
                changed = true;
            }

            if (config.PerConnectionMinIntervalMs <= 0)
            {
                config.PerConnectionMinIntervalMs = defaultConfig.PerConnectionMinIntervalMs;
                changed = true;
            }

            if (ApplyLimits(config))
            {
                changed = true;
            }

            if (config.LogSearchTimeoutSeconds <= 0)
            {
                config.LogSearchTimeoutSeconds = defaultConfig.LogSearchTimeoutSeconds;
                changed = true;
            }

            if (config.MinVrcProcessSeconds <= 0)
            {
                config.MinVrcProcessSeconds = defaultConfig.MinVrcProcessSeconds;
                changed = true;
            }

            if (config.PingTimeoutSeconds <= 0)
            {
                config.PingTimeoutSeconds = defaultConfig.PingTimeoutSeconds;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(config.IngressMode))
            {
                // a file from before 1.4 had keyboard as its only transport: an update must not switch it to MIDI
                config.IngressMode = rawDoc != null ? "keyboard" : defaultConfig.IngressMode;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(config.MidiDeviceName))
            {
                config.MidiDeviceName = defaultConfig.MidiDeviceName;
                changed = true;
            }

            if (config.MidiEventsPerFrame <= 0)
            {
                config.MidiEventsPerFrame = defaultConfig.MidiEventsPerFrame;
                changed = true;
            }

            if (config.MidiQueryAfterMs <= 0)
            {
                config.MidiQueryAfterMs = defaultConfig.MidiQueryAfterMs;
                changed = true;
            }

            if (config.MidiAckTimeoutSeconds <= 0)
            {
                config.MidiAckTimeoutSeconds = defaultConfig.MidiAckTimeoutSeconds;
                changed = true;
            }

            if (rawDoc == null || !rawDoc.RootElement.TryGetProperty(nameof(Config.MidiFallbackToKeyboard), out _))
            {
                config.MidiFallbackToKeyboard = defaultConfig.MidiFallbackToKeyboard;
                changed = true;
            }

            if (rawDoc == null || !rawDoc.RootElement.TryGetProperty(nameof(Config.DebugMode), out _))
            {
                config.DebugMode = defaultConfig.DebugMode;
                changed = true;
            }

            if (rawDoc == null || !rawDoc.RootElement.TryGetProperty(nameof(Config.AutoStartOnLaunch), out _))
            {
                config.AutoStartOnLaunch = defaultConfig.AutoStartOnLaunch;
                changed = true;
            }

            if (changed)
            {
                SaveConfig(config, configFilePath);
                Console.WriteLine("MQTT config updated with new default values at: " + configFilePath);
            }

            return config;
        }

        public Config SaveConfig(Config config, string configFilePath)
        {
            string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(configFilePath, json);
            return config;
        }

        /// <summary>
        /// Hard limits the wire protocol depends on. Runs as part of LoadOrCreateConfig
        /// AND must be re-applied after any other source mutates the config (CLI
        /// overrides, UI edits) — a value past these limits does not degrade throughput,
        /// it makes the world silently drop lines. Returns true if anything was clamped.
        ///
        /// Derivations (world constants: MAX_B64_LINE 10920, MAX_RECORDS_PER_LINE 64,
        /// MAX_PAYLOAD_UNITS 4096):
        ///  - MaxMessageSizeBytes ≤ 4096: the world rejects plen > 4096, and a bigger
        ///    solo record would also blow the line gate.
        ///  - MaxBatchContainerBytes ≤ 4106: keeps every saturated line under the
        ///    world's line gate with margin (the largest legal framed record is 4107 B,
        ///    which ships via the unconditional-first oversized-solo path, so the batch
        ///    budget itself never needs to exceed this).
        ///  - Records per line ≤ 64 = world armor.
        ///  - MaxCharsPerSecond ≥ 1 and MaxBurstChars ≥ ChunkSize: WaitForChars can
        ///    never be satisfied otherwise and the keyboard thread spins forever.
        /// </summary>
        public static bool ApplyLimits(Config config)
        {
            bool changed = false;

            if (config.MaxMessageSizeBytes > 4096)
            {
                config.MaxMessageSizeBytes = 4096;
                changed = true;
            }

            if (config.MaxBatchContainerBytes > 4106)
            {
                config.MaxBatchContainerBytes = 4106;
                changed = true;
            }

            if (config.MaxRecordsPerLine > 64)
            {
                config.MaxRecordsPerLine = 64;
                changed = true;
            }

            if (config.MaxRecordsPerLine < 1)
            {
                config.MaxRecordsPerLine = 1;
                changed = true;
            }

            if (config.MaxRecordsPerConnectionPerLine < 1)
            {
                config.MaxRecordsPerConnectionPerLine = 1;
                changed = true;
            }

            if (config.MaxRecordsPerConnectionPerLine > config.MaxRecordsPerLine)
            {
                config.MaxRecordsPerConnectionPerLine = config.MaxRecordsPerLine;
                changed = true;
            }

            if (config.MaxCharsPerSecond < 1)
            {
                config.MaxCharsPerSecond = 1;
                changed = true;
            }

            if (config.MaxBurstChars < config.ChunkSize)
            {
                config.MaxBurstChars = config.ChunkSize;
                changed = true;
            }

            // MIDI frames: VRChat's PortMidi adapter overruns its read buffer past 128 events per frame
            if (config.MidiEventsPerFrame > MidiIngress.MaxEventsPerFrame)
            {
                config.MidiEventsPerFrame = MidiIngress.MaxEventsPerFrame;
                changed = true;
            }

            if (config.MidiEventsPerFrame > 0 && config.MidiEventsPerFrame < MidiIngress.MinEventsPerFrame)
            {
                config.MidiEventsPerFrame = MidiIngress.MinEventsPerFrame;
                changed = true;
            }

            // Every query that a frame time hike delays is answered with one log line after the hike
            if (config.MidiQueryAfterMs > 0 && config.MidiQueryAfterMs < 250)
            {
                config.MidiQueryAfterMs = 250;
                changed = true;
            }

            if (config.MidiAckTimeoutSeconds > 0 && config.MidiAckTimeoutSeconds < 5)
            {
                config.MidiAckTimeoutSeconds = 5;
                changed = true;
            }

            return changed;
        }
    }
}
