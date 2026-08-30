using System.Net.Http;
using System.Text.RegularExpressions;

namespace UdonMQTT_Bridge.Services
{
    /// <summary>One row of the Status tab's subscription table. Counter properties
    /// raise change notifications so rows update in place on every metrics tick
    /// instead of the table being rebuilt.</summary>
    public class WorldSubscription : System.ComponentModel.INotifyPropertyChanged
    {
        public string ConnectionId { get; set; } = "";
        public string Topic { get; set; } = "";

        private int _queued;
        public int Queued
        {
            get => _queued;
            set
            {
                if (_queued == value) return;
                _queued = value;
                OnPropertyChanged(nameof(QueuedDisplay));
            }
        }

        private long _messages;
        public long Messages
        {
            get => _messages;
            set
            {
                if (_messages == value) return;
                _messages = value;
                OnPropertyChanged(nameof(MessagesDisplay));
            }
        }

        private long _bytes;
        public long Bytes
        {
            get => _bytes;
            set
            {
                if (_bytes == value) return;
                _bytes = value;
                OnPropertyChanged(nameof(BytesDisplay));
            }
        }

        public string QueuedDisplay => Queued > 0 ? Queued.ToString() : "";
        public string MessagesDisplay => Messages.ToString("N0");
        public string BytesDisplay => FormatBytes(Bytes);

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string name) =>
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));

        internal static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F1} GB";
        }
    }

    public class MetricsSnapshot
    {
        public bool Available { get; set; }
        public bool MqttConnected { get; set; }
        public bool VrchatStarted { get; set; }
        public bool WindowFound { get; set; }
        public bool LogfileFound { get; set; }
        public bool WorldConnected { get; set; }
        public long MqttMessagesPublished { get; set; }
        public long MqttMessagesReceived { get; set; }
        public long MqttConnectionChanges { get; set; }
        public int MqttSubscriptions { get; set; }
        public long KeyboardStringsSent { get; set; }
        public long KeyboardCharsDroppedQuota { get; set; }
        public int KeyboardQueueDepth { get; set; }
        public long WorldBadlines { get; set; }
        public long CommandsRejectedStaleKey { get; set; }
        public long LastPingUnixSeconds { get; set; }
        public long LogLinesProcessed { get; set; }
        public long Errors { get; set; }
        public long MessagesDroppedOversized { get; set; }
        public double ProcessUptimeSeconds { get; set; }
        public List<WorldSubscription> WorldSubscriptions { get; set; } = new();
    }

    public class MetricsService
    {
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };

        /// <summary>
        /// Reads the metric values directly from the in-process registry (the bridge
        /// workers run in this process). Unlike the HTTP scrape, this cannot fail on a
        /// metrics-port conflict, so the Status tab stays live even when the Prometheus
        /// listener could not start.
        /// </summary>
        public static MetricsSnapshot FromInProcess()
        {
            var s = UdonMQTT.PrometheusMetricsNet.GetSnapshot();

            var snap = new MetricsSnapshot
            {
                Available = true,
                MqttConnected = s.MqttConnected,
                VrchatStarted = s.VrchatStarted,
                WindowFound = s.WindowFound,
                LogfileFound = s.LogfileFound,
                WorldConnected = s.WorldConnected,
                MqttMessagesPublished = s.MqttMessagesPublished,
                MqttMessagesReceived = s.MqttMessagesReceived,
                MqttConnectionChanges = s.MqttConnectionChanges,
                MqttSubscriptions = s.MqttSubscriptionCount,
                KeyboardStringsSent = s.KeyboardStringsSent,
                KeyboardCharsDroppedQuota = s.KeyboardCharsDroppedQuota,
                WorldBadlines = s.WorldBadlines,
                CommandsRejectedStaleKey = s.CommandsRejectedStaleKey,
                LastPingUnixSeconds = s.LastPingUnixSeconds,
                LogLinesProcessed = s.LogLinesProcessed,
                Errors = s.Errors,
                MessagesDroppedOversized = s.MessagesDroppedOversized,
                ProcessUptimeSeconds = s.ProcessUptimeSeconds,
            };

            int totalQueued = 0;
            foreach (var depth in s.QueueDepths.Values) totalQueued += depth;
            snap.KeyboardQueueDepth = totalQueued;

            foreach (var kvp in s.Subscriptions.OrderBy(k => k.Key))
            {
                s.Forwarded.TryGetValue(kvp.Key, out var fwd);
                snap.WorldSubscriptions.Add(new WorldSubscription
                {
                    ConnectionId = kvp.Key.ToString(),
                    Topic = kvp.Value,
                    Queued = s.QueueDepths.TryGetValue(kvp.Key, out int q) ? q : 0,
                    Messages = fwd.Messages,
                    Bytes = fwd.Bytes,
                });
            }
            return snap;
        }

        public async Task<MetricsSnapshot> FetchAsync(string host, int port)
        {
            try
            {
                string url = $"http://{host}:{port}/metrics";
                string text = await _http.GetStringAsync(url).ConfigureAwait(false);
                return Parse(text);
            }
            catch
            {
                return new MetricsSnapshot { Available = false };
            }
        }

        private static readonly Regex SubscriptionInfoRegex = new(
            "^udonmqtt_mqtt_subscription_info\\{connection_id=\"([^\"]*)\",topic=\"((?:[^\"\\\\]|\\\\.)*)\"\\}\\s+1",
            RegexOptions.Compiled);

        private static MetricsSnapshot Parse(string text)
        {
            var vals = new Dictionary<string, double>(StringComparer.Ordinal);
            var subscriptions = new List<WorldSubscription>();

            foreach (var rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                int space = line.IndexOf(' ');
                if (space < 1) continue;

                string name = line[..space];
                string valStr = line[(space + 1)..].Trim();

                // Labelled lines: only the subscription info series is of interest
                if (name.Contains('{'))
                {
                    var m = SubscriptionInfoRegex.Match(line);
                    if (m.Success)
                    {
                        subscriptions.Add(new WorldSubscription
                        {
                            ConnectionId = m.Groups[1].Value,
                            Topic = m.Groups[2].Value.Replace("\\\"", "\"").Replace("\\\\", "\\"),
                        });
                    }
                    continue;
                }

                if (double.TryParse(valStr, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double v))
                {
                    vals[name] = v;
                }
            }
            subscriptions.Sort((a, b) => string.CompareOrdinal(a.ConnectionId, b.ConnectionId));

            return new MetricsSnapshot
            {
                Available = true,
                MqttConnected = GetBool(vals, "udonmqtt_mqtt_connected"),
                VrchatStarted = GetBool(vals, "udonmqtt_vrchat_started"),
                WindowFound = GetBool(vals, "udonmqtt_window_found"),
                LogfileFound = GetBool(vals, "udonmqtt_logfile_found"),
                WorldConnected = GetBool(vals, "udonmqtt_world_connected"),
                MqttMessagesPublished = (long)GetVal(vals, "udonmqtt_mqtt_messages_published_total"),
                MqttMessagesReceived = (long)GetVal(vals, "udonmqtt_mqtt_messages_received_total"),
                MqttConnectionChanges = (long)GetVal(vals, "udonmqtt_mqtt_connection_changes_total"),
                MqttSubscriptions = (int)GetVal(vals, "udonmqtt_mqtt_subscriptions"),
                KeyboardStringsSent = (long)GetVal(vals, "udonmqtt_keyboard_strings_sent_total"),
                LogLinesProcessed = (long)GetVal(vals, "udonmqtt_log_lines_processed_total"),
                Errors = (long)GetVal(vals, "udonmqtt_errors_total"),
                MessagesDroppedOversized = (long)GetVal(vals, "udonmqtt_messages_dropped_oversized_total"),
                ProcessUptimeSeconds = GetVal(vals, "udonmqtt_process_uptime_seconds"),
                WorldSubscriptions = subscriptions,
            };
        }

        private static bool GetBool(Dictionary<string, double> d, string k)
            => d.TryGetValue(k, out double v) && v >= 1.0;

        private static double GetVal(Dictionary<string, double> d, string k)
            => d.TryGetValue(k, out double v) ? v : 0.0;
    }
}
