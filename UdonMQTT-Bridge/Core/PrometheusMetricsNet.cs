using Prometheus;
using System;
using System.Reflection;
using System.Threading;

namespace UdonMQTT
{
    /// <summary>
    /// Prometheus metrics helper based on the prometheus-net library.
    /// </summary>
    class PrometheusMetricsNet
    {
        private static MetricServer server;
        private static readonly object serverLock = new object();
        private static bool serverStarted;

        // Static ctor: set up build info & before-collect callback
        static PrometheusMetricsNet()
        {
            try
            {
                var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
                var version = asm.GetName().Version?.ToString() ?? "unknown";

                // Ensure uptime is updated right before metrics are collected
                Metrics.DefaultRegistry.AddBeforeCollectCallback(UpdateDynamicMetrics);
            }
            catch
            {
                // Never crash app due to metrics; swallow any reflection/registry issues.
            }
        }

        // Process lifetime tracking for uptime
        private static readonly DateTime _processStartTimeUtc = DateTime.UtcNow;

        // --- Metric definitions ---

        // MQTT counters / gauges
        private static readonly Counter MqttMessagesPublishedTotal = Metrics.CreateCounter(
            "udonmqtt_mqtt_messages_published_total",
            "Total number of MQTT messages published by UdonMQTT.");

        private static readonly Counter MqttMessagesReceivedTotal = Metrics.CreateCounter(
            "udonmqtt_mqtt_messages_received_total",
            "Total number of MQTT messages received by UdonMQTT.");

        // Per-topic traffic. Topic label values are capped (MaxTopicLabelValues) so a
        // wildcard subscription flooding unique topics cannot blow up series cardinality;
        // past the cap traffic is folded into the "(other)" label. Each label family has
        // its own cap — the receive side is broker/wildcard-driven and must not be able
        // to exhaust the publish or subscription-filter budgets.
        private static readonly Counter TopicMessagesPublishedTotal = Metrics.CreateCounter(
            "udonmqtt_mqtt_topic_messages_published_total",
            "Total number of MQTT messages published by UdonMQTT, by topic.",
            new CounterConfiguration { LabelNames = new[] { "topic" } });

        private static readonly Counter TopicPublishedBytesTotal = Metrics.CreateCounter(
            "udonmqtt_mqtt_topic_published_bytes_total",
            "Total MQTT payload bytes published by UdonMQTT, by topic.",
            new CounterConfiguration { LabelNames = new[] { "topic" } });

        private static readonly Counter TopicMessagesReceivedTotal = Metrics.CreateCounter(
            "udonmqtt_mqtt_topic_messages_received_total",
            "Total number of MQTT messages received by UdonMQTT, by topic.",
            new CounterConfiguration { LabelNames = new[] { "topic" } });

        private static readonly Counter TopicReceivedBytesTotal = Metrics.CreateCounter(
            "udonmqtt_mqtt_topic_received_bytes_total",
            "Total MQTT payload bytes received by UdonMQTT, by topic.",
            new CounterConfiguration { LabelNames = new[] { "topic" } });

        // Per-subscription forwarding (message matched a world subscription and was
        // queued for the keyboard channel). The topic label is the subscription FILTER,
        // not the concrete message topic, so it aligns with the subscription table.
        private static readonly Counter SubscriptionMessagesForwardedTotal = Metrics.CreateCounter(
            "udonmqtt_mqtt_subscription_messages_forwarded_total",
            "Total number of MQTT messages forwarded to a world connection, by connection ID and subscribed topic filter.",
            new CounterConfiguration { LabelNames = new[] { "connection_id", "topic" } });

        private static readonly Counter SubscriptionForwardedBytesTotal = Metrics.CreateCounter(
            "udonmqtt_mqtt_subscription_forwarded_bytes_total",
            "Total MQTT payload bytes forwarded to a world connection, by connection ID and subscribed topic filter.",
            new CounterConfiguration { LabelNames = new[] { "connection_id", "topic" } });

        private const int MaxTopicLabelValues = 100;
        private const string OverflowTopicLabel = "(other)";
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> seenPublishedTopicLabels = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> seenReceivedTopicLabels = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> seenFilterTopicLabels = new();

        private static string TopicLabel(System.Collections.Concurrent.ConcurrentDictionary<string, byte> seen, string topic)
        {
            if (seen.ContainsKey(topic)) return topic;
            if (seen.Count >= MaxTopicLabelValues) return OverflowTopicLabel;
            if (seen.TryAdd(topic, 0))
            {
                // Concurrent first-sightings can overshoot the cap — undo the add so the
                // set stays bounded and the value folds into the overflow label.
                if (seen.Count > MaxTopicLabelValues && seen.TryRemove(topic, out _))
                    return OverflowTopicLabel;
            }
            return topic;
        }

        // Plain per-subscription mirror so the GUI snapshot doesn't read label series.
        internal sealed class ForwardCounts
        {
            public long Messages;
            public long Bytes;
        }
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int ConnectionId, string Topic), ForwardCounts> forwardedBySubscription = new();

        private static readonly Counter MqttConnectionChangesTotal = Metrics.CreateCounter(
            "udonmqtt_mqtt_connection_changes_total",
            "Number of MQTT connection state changes.");

        private static readonly Gauge MqttSubscriptions = Metrics.CreateGauge(
            "udonmqtt_mqtt_subscriptions",
            "Number of MQTT topic subscriptions active by UdonMQTT.");

        // Info-style gauge: one series per active world subscription (value is always 1),
        // connection ID and topic carried as labels so the GUI / Grafana can list them.
        private static readonly Gauge MqttSubscriptionInfo = Metrics.CreateGauge(
            "udonmqtt_mqtt_subscription_info",
            "Active world subscriptions by connection ID and topic (value is always 1).",
            new GaugeConfiguration { LabelNames = new[] { "connection_id", "topic" } });
        private static readonly object subscriptionInfoLock = new object();
        private static readonly System.Collections.Generic.List<string[]> knownSubscriptionLabels = new System.Collections.Generic.List<string[]>();

        private static readonly Gauge MqttConnected = Metrics.CreateGauge(
            "udonmqtt_mqtt_connected",
            "Whether UdonMQTT is currently connected to the MQTT broker (1 = connected, 0 = disconnected).");

        private static readonly Gauge VrchatStarted = Metrics.CreateGauge(
            "udonmqtt_vrchat_started",
            "Whether VRChat has been started (1 = started, 0 = not started).");

        private static readonly Gauge WindowFound = Metrics.CreateGauge(
            "udonmqtt_window_found",
            "Whether UdonMQTT has found the VRChat window (1 = found, 0 = not found).");

        private static readonly Gauge LogfileFound = Metrics.CreateGauge(
            "udonmqtt_logfile_found",
            "Whether UdonMQTT has found the VRChat log file (1 = found, 0 = not found).");

        private static readonly Gauge WorldConnected = Metrics.CreateGauge(
            "udonmqtt_world_connected",
            "Whether the UdonMQTT helper is connected the VRChat world (1 = connected, 0 = disconnected).");

        private static readonly Counter KeyboardStringsSentTotal = Metrics.CreateCounter(
            "udonmqtt_keyboard_strings_sent_total",
            "Total number of keyboard lines sent to VRChat by UdonMQTT (one line may carry multiple TB2 records).");

        private static readonly Counter KeyboardRecordsSentTotal = Metrics.CreateCounter(
            "udonmqtt_keyboard_records_sent_total",
            "Total number of TB2 records sent to VRChat inside keyboard lines.");

        private static readonly Counter KeyboardCharsDroppedQuotaTotal = Metrics.CreateCounter(
            "udonmqtt_keyboard_chars_dropped_quota_total",
            "Total number of characters lost because PostMessage hit the Win32 posted-message quota.");

        private static readonly Counter WorldBadlinesTotal = Metrics.CreateCounter(
            "udonmqtt_world_badlines_total",
            "Total number of BADLINE reports from the world (corrupt/dropped keyboard lines), by stage.",
            new CounterConfiguration { LabelNames = new[] { "stage" } });

        private static readonly Counter VrchatMidiErrorsTotal = Metrics.CreateCounter(
            "udonmqtt_vrchat_midi_errors_total",
            "MIDI errors VRChat logged: 'read' = exception in its MIDI input update (VRCMidiHandler / VRCPortMidi), 'open' = MIDI device could not be opened.",
            new CounterConfiguration { LabelNames = new[] { "kind" } });

        private static readonly Counter MidiFramesTotal = Metrics.CreateCounter(
            "udonmqtt_midi_frames_total",
            "MIDI ingress frames by outcome: acked, resent (lost, sent again after MRDY), nak (arrived corrupt), failed (line dropped).",
            new CounterConfiguration { LabelNames = new[] { "result" } });

        // Log / error tracking
        private static readonly Counter LogLinesProcessedTotal = Metrics.CreateCounter(
            "udonmqtt_log_lines_processed_total",
            "Total number of UdonMQTT related VRChat log lines processed.");

        private static readonly Counter ErrorsTotal = Metrics.CreateCounter(
            "udonmqtt_errors_total",
            "Total number of internal errors tracked by UdonMQTT.");

        private static readonly Counter MessagesDroppedOversizedTotal = Metrics.CreateCounter(
            "udonmqtt_messages_dropped_oversized_total",
            "Total number of incoming MQTT messages dropped because they exceeded MaxMessageSizeBytes.");

        private static readonly Gauge KeyboardQueueDepth = Metrics.CreateGauge(
            "udonmqtt_keyboard_queue_depth",
            "Number of TB2 records currently queued for the keyboard channel across all connections.");

        private static readonly Gauge WorldLastPingTimestampSeconds = Metrics.CreateGauge(
            "udonmqtt_world_last_ping_timestamp_seconds",
            "Unix timestamp of the last PING received from the world (0 = never).");

        private static readonly Counter CommandsRejectedStaleKeyTotal = Metrics.CreateCounter(
            "udonmqtt_commands_rejected_stale_key_total",
            "Total number of world commands ignored because their connection key was stale or unknown.");

        // Simple process uptime gauge (updated on collection)
        private static readonly Gauge ProcessUptimeSeconds = Metrics.CreateGauge(
            "udonmqtt_process_uptime_seconds",
            "Uptime of the UdonMQTT process in seconds.");

        // Plain mirrors of labelled/derived values so the in-process snapshot doesn't
        // have to re-aggregate label series.
        private static long badlinesPlainTotal;
        private static long staleKeyPlainTotal;
        private static long lastPingUnixSeconds;

        // Registered by KeyboardManager: per-connection pending record counts.
        private static Func<System.Collections.Generic.Dictionary<int, int>> queueDepthProvider;

        /// <summary>Registers the callback that reports pending keyboard-queue depths
        /// (per connection). Re-registering on bridge restart replaces the old provider.</summary>
        public static void SetQueueDepthProvider(Func<System.Collections.Generic.Dictionary<int, int>> provider)
        {
            queueDepthProvider = provider;
        }

        /// <summary>
        /// Starts the prometheus-net MetricServer.
        ///
        /// Call this once during startup (idempotent).
        /// </summary>
        public static void StartServer(Config config)
        {
            lock (serverLock)
            {
                if (serverStarted)
                    return;

                try
                {
                    // MetricServer uses HttpListener and exposes /metrics by default.
                    server = new MetricServer(hostname:  config.PrometheusMetricsHost, port: config.PrometheusMetricsPort);
                    server.Start();
                    serverStarted = true;

                    Console.WriteLine($"Prometheus metrics listening on http://{config.PrometheusMetricsHost}:{config.PrometheusMetricsPort}/metrics");
                }
                catch (Exception ex)
                {
                    // Do not crash main application if metrics fail.
                    Console.WriteLine("Failed to start Prometheus metrics server: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Stops the prometheus-net MetricServer (optional).
        /// Safe to call even if never started.
        /// </summary>
        public static void StopServer()
        {
            lock (serverLock)
            {
                if (!serverStarted)
                    return;

                try
                {
                    server?.Stop();
                }
                catch
                {
                    // ignore
                }
                finally
                {
                    server = null;
                    serverStarted = false;
                }
            }
        }

        #region Public metric update helpers

        // These methods mirror the API of the "no-deps" PrometheusMetrics version,
        // so you can swap calls easily if desired.

        public static void IncrementMqttMessagesPublished()
        {
            MqttMessagesPublishedTotal.Inc();
        }

        public static void IncrementMqttMessagesReceived()
        {
            MqttMessagesReceivedTotal.Inc();
        }

        public static void RecordTopicPublished(string topic, int payloadBytes)
        {
            string label = TopicLabel(seenPublishedTopicLabels, topic);
            TopicMessagesPublishedTotal.WithLabels(label).Inc();
            if (payloadBytes > 0) TopicPublishedBytesTotal.WithLabels(label).Inc(payloadBytes);
        }

        public static void RecordTopicReceived(string topic, int payloadBytes)
        {
            string label = TopicLabel(seenReceivedTopicLabels, topic);
            TopicMessagesReceivedTotal.WithLabels(label).Inc();
            if (payloadBytes > 0) TopicReceivedBytesTotal.WithLabels(label).Inc(payloadBytes);
        }

        public static void RecordSubscriptionForwarded(int connectionId, string topicFilter, int payloadBytes)
        {
            // The filter label is world-controlled (SUB/RESUB commands), so it gets the
            // same cardinality cap as the topic labels. The GUI mirror keeps the raw
            // filter — it is bounded separately by the prune in UpdateSubscriptionInfo.
            string id = connectionId.ToString();
            string label = TopicLabel(seenFilterTopicLabels, topicFilter);
            SubscriptionMessagesForwardedTotal.WithLabels(id, label).Inc();
            if (payloadBytes > 0) SubscriptionForwardedBytesTotal.WithLabels(id, label).Inc(payloadBytes);

            var counts = forwardedBySubscription.GetOrAdd((connectionId, topicFilter), _ => new ForwardCounts());
            Interlocked.Increment(ref counts.Messages);
            Interlocked.Add(ref counts.Bytes, payloadBytes);
        }

        public static void IncrementMqttConnectionChange()
        {
            MqttConnectionChangesTotal.Inc();
        }
        public static void IncrementMqttSubscriptions()
        {
            MqttSubscriptions.Inc();
        }
        public static void DecrementMqttSubscriptions()
        {
            MqttSubscriptions.Dec();
        }
        public static void SetMqttSubscriptions(int subscriptions)
        {
            MqttSubscriptions.Set(subscriptions);
        }
        /// <summary>
        /// Replaces the exported subscription list with the given snapshot.
        /// Call after any subscription table mutation.
        /// </summary>
        public static void UpdateSubscriptionInfo(System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<int, string>> subscriptions)
        {
            lock (subscriptionInfoLock)
            {
                foreach (var labels in knownSubscriptionLabels)
                {
                    MqttSubscriptionInfo.RemoveLabelled(labels);
                }
                knownSubscriptionLabels.Clear();
                var active = new System.Collections.Generic.HashSet<(int, string)>();
                foreach (var subscription in subscriptions)
                {
                    var labels = new[] { subscription.Key.ToString(), subscription.Value };
                    MqttSubscriptionInfo.WithLabels(labels).Set(1);
                    knownSubscriptionLabels.Add(labels);
                    active.Add((subscription.Key, subscription.Value));
                }

                // Prune mirror entries for retired (connection, filter) pairs so a later
                // re-subscribe (including a world rejoin after reset) starts its table
                // counters at zero. The Prometheus counter series stay untouched —
                // removing a counter series would reset it and break rate().
                foreach (var key in forwardedBySubscription.Keys)
                {
                    if (!active.Contains(key))
                        forwardedBySubscription.TryRemove(key, out _);
                }
            }
        }

        public static void SetMqttConnected(bool connected)
        {
            MqttConnected.Set(connected ? 1 : 0);
        }

        public static void SetVrchatStarted(bool started)
        {
            VrchatStarted.Set(started ? 1 : 0);
        }

        public static void SetWindowFound(bool found)
        {
            WindowFound.Set(found ? 1 : 0);
        }

        public static void SetLogfileFound(bool found)
        {
            LogfileFound.Set(found ? 1 : 0);
        }

        public static void SetWorldConnected(bool connected)
        {
            WorldConnected.Set(connected ? 1 : 0);
        }

        public static void IncrementKeyboardStringsSent()
        {
            KeyboardStringsSentTotal.Inc();
        }

        public static void IncrementKeyboardRecordsSent(int count)
        {
            if (count > 0) KeyboardRecordsSentTotal.Inc(count);
        }

        public static void IncrementKeyboardCharsDroppedQuota()
        {
            KeyboardCharsDroppedQuotaTotal.Inc();
        }

        public static void IncrementWorldBadline(string stage)
        {
            WorldBadlinesTotal.WithLabels(string.IsNullOrEmpty(stage) ? "unknown" : stage).Inc();
            Interlocked.Increment(ref badlinesPlainTotal);
        }

        public static void IncrementVrchatMidiError(string kind) => VrchatMidiErrorsTotal.WithLabels(kind).Inc();

        public static void IncrementMidiFrames(string result) => MidiFramesTotal.WithLabels(result).Inc();

        public static void IncrementCommandRejectedStaleKey()
        {
            CommandsRejectedStaleKeyTotal.Inc();
            Interlocked.Increment(ref staleKeyPlainTotal);
        }

        public static void RecordWorldPing()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Interlocked.Exchange(ref lastPingUnixSeconds, now);
            WorldLastPingTimestampSeconds.Set(now);
        }

        public static void IncrementLogLinesProcessed()
        {
            LogLinesProcessedTotal.Inc();
        }

        public static void IncrementError()
        {
            ErrorsTotal.Inc();
        }

        public static void IncrementMessagesDroppedOversized()
        {
            MessagesDroppedOversizedTotal.Inc();
        }

        #endregion

        #region Internal dynamic metrics

        /// <summary>
        /// Called by prometheus-net right before a scrape,
        /// updates any dynamic metrics such as uptime.
        /// </summary>
        private static void UpdateDynamicMetrics()
        {
            try
            {
                var uptimeSeconds = (DateTime.UtcNow - _processStartTimeUtc).TotalSeconds;
                ProcessUptimeSeconds.Set(uptimeSeconds);

                var provider = queueDepthProvider;
                if (provider != null)
                {
                    int total = 0;
                    foreach (var kvp in provider()) total += kvp.Value;
                    KeyboardQueueDepth.Set(total);
                }
            }
            catch
            {
                // Never throw in before-collect callbacks.
            }
        }

        #endregion

        #region In-process snapshot (GUI)

        /// <summary>Point-in-time copy of all metric values, read directly from the
        /// in-process registry. The GUI uses this instead of scraping its own HTTP
        /// endpoint, so a metrics-port conflict can no longer blank the Status tab.</summary>
        internal sealed class Snapshot
        {
            public bool MqttConnected;
            public bool VrchatStarted;
            public bool WindowFound;
            public bool LogfileFound;
            public bool WorldConnected;
            public long MqttMessagesPublished;
            public long MqttMessagesReceived;
            public long MqttConnectionChanges;
            public int MqttSubscriptionCount;
            public long KeyboardStringsSent;
            public long KeyboardRecordsSent;
            public long KeyboardCharsDroppedQuota;
            public long WorldBadlines;
            public long LogLinesProcessed;
            public long Errors;
            public long MessagesDroppedOversized;
            public long CommandsRejectedStaleKey;
            public long LastPingUnixSeconds;
            public double ProcessUptimeSeconds;
            public System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int, string>> Subscriptions = new();
            public System.Collections.Generic.Dictionary<int, int> QueueDepths = new();
            // Keyed by connection ID; counts are for the connection's CURRENT topic
            // filter (a resubscribe to a different filter starts a fresh series).
            public System.Collections.Generic.Dictionary<int, (long Messages, long Bytes)> Forwarded = new();
        }

        internal static Snapshot GetSnapshot()
        {
            var snap = new Snapshot
            {
                MqttConnected = MqttConnected.Value >= 1,
                VrchatStarted = VrchatStarted.Value >= 1,
                WindowFound = WindowFound.Value >= 1,
                LogfileFound = LogfileFound.Value >= 1,
                WorldConnected = WorldConnected.Value >= 1,
                MqttMessagesPublished = (long)MqttMessagesPublishedTotal.Value,
                MqttMessagesReceived = (long)MqttMessagesReceivedTotal.Value,
                MqttConnectionChanges = (long)MqttConnectionChangesTotal.Value,
                MqttSubscriptionCount = (int)MqttSubscriptions.Value,
                KeyboardStringsSent = (long)KeyboardStringsSentTotal.Value,
                KeyboardRecordsSent = (long)KeyboardRecordsSentTotal.Value,
                KeyboardCharsDroppedQuota = (long)KeyboardCharsDroppedQuotaTotal.Value,
                WorldBadlines = Interlocked.Read(ref badlinesPlainTotal),
                LogLinesProcessed = (long)LogLinesProcessedTotal.Value,
                Errors = (long)ErrorsTotal.Value,
                MessagesDroppedOversized = (long)MessagesDroppedOversizedTotal.Value,
                CommandsRejectedStaleKey = Interlocked.Read(ref staleKeyPlainTotal),
                LastPingUnixSeconds = Interlocked.Read(ref lastPingUnixSeconds),
                ProcessUptimeSeconds = (DateTime.UtcNow - _processStartTimeUtc).TotalSeconds,
            };

            lock (subscriptionInfoLock)
            {
                foreach (var labels in knownSubscriptionLabels)
                {
                    if (int.TryParse(labels[0], out int id))
                    {
                        snap.Subscriptions.Add(new System.Collections.Generic.KeyValuePair<int, string>(id, labels[1]));
                        if (forwardedBySubscription.TryGetValue((id, labels[1]), out var counts))
                        {
                            snap.Forwarded[id] = (Interlocked.Read(ref counts.Messages), Interlocked.Read(ref counts.Bytes));
                        }
                    }
                }
            }

            var provider = queueDepthProvider;
            if (provider != null)
            {
                try { snap.QueueDepths = provider(); } catch { }
            }

            return snap;
        }

        #endregion
    }
}
