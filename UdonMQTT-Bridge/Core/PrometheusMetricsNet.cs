using Prometheus;
using System;
using System.Reflection;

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

        // Simple process uptime gauge (updated on collection)
        private static readonly Gauge ProcessUptimeSeconds = Metrics.CreateGauge(
            "udonmqtt_process_uptime_seconds",
            "Uptime of the UdonMQTT process in seconds.");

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
                foreach (var subscription in subscriptions)
                {
                    var labels = new[] { subscription.Key.ToString(), subscription.Value };
                    MqttSubscriptionInfo.WithLabels(labels).Set(1);
                    knownSubscriptionLabels.Add(labels);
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
            }
            catch
            {
                // Never throw in before-collect callbacks.
            }
        }

        #endregion
    }
}
