using MQTTnet;
using MQTTnet.Protocol;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UdonMQTT
{
    class MQTTManager
    {
        private IMqttClient mqttClient;
        private MqttClientOptions mqttOptions;
        private KeyboardManager keyboardManager;
        private ConcurrentDictionary<int, string> mqttSubscriptions = new ConcurrentDictionary<int, string>();
        public int SubscriptionCount => mqttSubscriptions.Count;
        private string baseTopic;
        private string joinWorldTopic;
        private string bridgeStateTopic;
        // Remote ingress switch: payload "midi" or "keyboard" (non-retained only)
        private string ingressSetTopic;
        private string bridgeDroppedTopic;
        private int maxMessageSizeBytes;
        private bool debugMode;

        // Reconnect handling: ONE loop at a time (failed ConnectAsync re-fires
        // DisconnectedAsync — without the guard that recursion multiplies handlers,
        // which produced an ~88 lines/s log storm during the 2026-07-31 broker outage).
        private int reconnectActive;
        private volatile bool stopping;
        private bool hadConnected;
        private const int ReconnectBaseDelayMs = 1_000;
        private const int ReconnectMaxDelayMs = 60_000;

        private static readonly string BridgeVersion =
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown";
        private readonly string sessionId = Guid.NewGuid().ToString("N").Substring(0, 8);

        public MQTTManager(KeyboardManager _keyboardManager, Config _config)
        {
            keyboardManager = _keyboardManager;
            baseTopic = _config.BaseTopic;
            joinWorldTopic = _config.JoinWorldTopic;
            bridgeStateTopic = baseTopic + "/bridge/state";
            bridgeDroppedTopic = baseTopic + "/bridge/dropped";
            ingressSetTopic = baseTopic + "/bridge/ingress/set";
            maxMessageSizeBytes = _config.MaxMessageSizeBytes;
            debugMode = _config.DebugMode;

            var factory = new MqttClientFactory();
            mqttClient = factory.CreateMqttClient();
            mqttOptions = BuildClientOptions(_config);

            mqttClient.ConnectedAsync += OnConnectedAsync;
            keyboardManager.IngressModeChanged += (mode, automatic) =>
            {
                if (mqttClient.IsConnected && !stopping) _ = PublishBridgeState("online");
            };

            mqttClient.ApplicationMessageReceivedAsync += async e =>
            {
                string topic = e.ApplicationMessage.Topic;
                var sequence = e.ApplicationMessage.Payload;
                if (topic == ingressSetTopic)
                {
                    if (!e.ApplicationMessage.Retain)
                    {
                        string mode = Encoding.UTF8.GetString(sequence.ToArray()).Trim();
                        if (!keyboardManager.SetIngressMode(mode))
                            Console.WriteLine(BuildFeatures.KeyboardIngress
                                ? $"[WARN] Ignoring ingress switch to '{mode}' (expected 'midi' or 'keyboard')."
                                : $"[WARN] Ignoring ingress switch to '{mode}' (this build sends over MIDI only).");
                    }
                    return;
                }
                byte[] payload;
                if (sequence.IsSingleSegment)
                {
                    payload = sequence.FirstSpan.ToArray();
                }
                else
                {
                    payload = sequence.ToArray();
                }
                await HandleIncomingMessage(topic, payload);
                PrometheusMetricsNet.IncrementMqttMessagesReceived();
                PrometheusMetricsNet.RecordTopicReceived(topic, payload.Length);
            };

            mqttClient.DisconnectedAsync += e =>
            {
                PrometheusMetricsNet.SetMqttConnected(false);
                if (stopping) return Task.CompletedTask;

                // Log only the initial drop — every failed reconnect attempt fires this
                // event again, and those are already narrated by the backoff loop.
                if (Volatile.Read(ref reconnectActive) == 0)
                {
                    Console.WriteLine($"Disconnected from MQTT broker ({e.Reason}). Reconnecting with backoff.");
                    PrometheusMetricsNet.IncrementError();
                }
                _ = Task.Run(ReconnectLoop);
                return Task.CompletedTask;
            };
        }

        /// <summary>Builds the client options for the given config. Shared with the
        /// settings UI's Test Connection so both always use identical TLS/auth logic.</summary>
        public static MqttClientOptions BuildClientOptions(Config _config)
        {
            var optionsBuilder = new MqttClientOptionsBuilder()
                .WithTcpServer(_config.BrokerAddress, _config.Port)
                .WithCredentials(_config.Username, _config.Password)
                .WithCleanSession()
                .WithWillTopic(_config.BaseTopic + "/bridge/state")
                .WithWillPayload(JsonSerializer.Serialize(new { state = "offline" }))
                .WithWillRetain(true)
                .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);

            if (_config.UseTLS)
            {
                optionsBuilder = optionsBuilder.WithTlsOptions(tls =>
                {
                    tls.UseTls(true);
                    if (_config.AllowUntrustedCert)
                        tls.WithAllowUntrustedCertificates(true);

                    if (_config.IgnoreCertErrors) {
                        tls.WithIgnoreCertificateChainErrors(true);
                        tls.WithIgnoreCertificateRevocationErrors(true);
                    }
                });
            }

            return optionsBuilder.Build();
        }

        private async Task OnConnectedAsync(MqttClientConnectedEventArgs e)
        {
            try
            {
                if (stopping)
                {
                    // A connect attempt raced Stop() and won — don't publish a stale
                    // retained "online" from a dead manager; just tear down again.
                    await mqttClient.DisconnectAsync();
                    return;
                }

                Console.WriteLine(hadConnected ? "Reconnected to MQTT broker." : "Connected to MQTT broker.");
                PrometheusMetricsNet.SetMqttConnected(true);
                if (hadConnected) PrometheusMetricsNet.IncrementMqttConnectionChange();
                hadConnected = true;

                // Re-establish every world subscription broker-side. This runs on the
                // connect path (not the disconnect path) so "connected but the broker has
                // no subscriptions" can no longer happen — CleanSession drops them on
                // every disconnect.
                foreach (var subscription in mqttSubscriptions.ToArray())
                {
                    Console.WriteLine("Subscribing broker-side to topic: " + subscription.Value);
                    var result = await SubscribeQos1(subscription.Value);
                    if (!SubscribeGranted(result, subscription.Value))
                    {
                        mqttSubscriptions.TryRemove(subscription.Key, out _);
                        PrometheusMetricsNet.UpdateSubscriptionInfo(mqttSubscriptions);
                        PrometheusMetricsNet.DecrementMqttSubscriptions();
                    }
                }

                var ingressResult = await SubscribeQos1(ingressSetTopic);
                if (!SubscribeGranted(ingressResult, ingressSetTopic))
                    Console.WriteLine($"[WARN] Broker refused {ingressSetTopic} - the ingress can only be switched locally.");

                await PublishBridgeState("online");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error during post-connect setup: {ex.Message}");
                PrometheusMetricsNet.IncrementError();
            }
        }

        public void Connect()
        {
            stopping = false;
            _ = Task.Run(ReconnectLoop);
        }

        private async Task ReconnectLoop()
        {
            if (Interlocked.Exchange(ref reconnectActive, 1) == 1)
                return; // single-flight: a loop is already driving reconnection

            try
            {
                int delayMs = ReconnectBaseDelayMs;
                while (!stopping && !mqttClient.IsConnected)
                {
                    try
                    {
                        await mqttClient.ConnectAsync(mqttOptions);
                        break; // OnConnectedAsync takes over
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"MQTT connect failed: {ex.Message} — retrying in {delayMs / 1000.0:F0}s.");
                    }

                    // Exponential backoff with jitter, capped at 60 s
                    int jitter = Random.Shared.Next(0, delayMs / 4 + 1);
                    await Task.Delay(delayMs + jitter);
                    delayMs = Math.Min(delayMs * 2, ReconnectMaxDelayMs);
                }
            }
            finally
            {
                Interlocked.Exchange(ref reconnectActive, 0);
            }

            // Closing race: a disconnect that fired while the guard was still held was
            // absorbed as a no-op — re-check so that drop is not missed.
            if (!stopping && !mqttClient.IsConnected)
                _ = Task.Run(ReconnectLoop);
        }

        private Task<MqttClientSubscribeResult> SubscribeQos1(string topic)
        {
            // QoS 1: with QoS 0 (the SubscribeAsync(topic) default) inbound messages can
            // be dropped silently even while connected.
            var options = new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter(topic, MqttQualityOfServiceLevel.AtLeastOnce)
                .Build();
            return mqttClient.SubscribeAsync(options);
        }

        private async Task PublishBridgeState(string state)
        {
            try
            {
                var payload = JsonSerializer.Serialize(new
                {
                    state,
                    session = sessionId,
                    ingress = keyboardManager.IngressMode,
                    version = BridgeVersion,
                    timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                });
                var msg = new MqttApplicationMessageBuilder()
                    .WithTopic(bridgeStateTopic)
                    .WithPayload(payload)
                    .WithRetainFlag(true)
                    .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                    .Build();
                await mqttClient.PublishAsync(msg);
                PrometheusMetricsNet.IncrementMqttMessagesPublished();
                PrometheusMetricsNet.RecordTopicPublished(bridgeStateTopic, Encoding.UTF8.GetByteCount(payload));
                if (debugMode) Console.WriteLine($"[DEBUG] Published bridge state '{state}' to {bridgeStateTopic}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to publish bridge state: {ex.Message}");
                PrometheusMetricsNet.IncrementError();
            }
        }

        private async Task PublishDropNotice(string droppedTopic, int size)
        {
            try
            {
                var payload = JsonSerializer.Serialize(new
                {
                    topic = droppedTopic,
                    size,
                    limit = maxMessageSizeBytes,
                    reason = "oversized",
                    timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                });
                var msg = new MqttApplicationMessageBuilder()
                    .WithTopic(bridgeDroppedTopic)
                    .WithPayload(payload)
                    .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                    .Build();
                await mqttClient.PublishAsync(msg);
                PrometheusMetricsNet.IncrementMqttMessagesPublished();
                PrometheusMetricsNet.RecordTopicPublished(bridgeDroppedTopic, Encoding.UTF8.GetByteCount(payload));
            }
            catch (Exception ex)
            {
                if (debugMode) Console.WriteLine($"[DEBUG] Failed to publish drop notice: {ex.Message}");
            }
        }

        public async Task PublishMessage(string topic, string message, bool retain)
        {
            if (topic.StartsWith(baseTopic) && !topic.StartsWith(baseTopic + "/bridge"))
            {
                try
                {
                    var builder = new MqttApplicationMessageBuilder()
                        .WithTopic(topic)
                        .WithPayload(message)
                        .WithRetainFlag(retain)
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);

                    var mqttMessage = builder.Build();
                    await mqttClient.PublishAsync(mqttMessage);
                    PrometheusMetricsNet.IncrementMqttMessagesPublished();
                    PrometheusMetricsNet.RecordTopicPublished(topic, Encoding.UTF8.GetByteCount(message));
                    if (debugMode) Console.WriteLine($"[DEBUG] World published to topic: {topic} ({message.Length} chars, retain={retain})");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to publish message to topic: { topic } with error: {ex.Message}");
                    PrometheusMetricsNet.IncrementError();
                }
            }
            else
            {
                Console.WriteLine($"Message not sent. Wrong baseTopic or tried to use bridge topic(s): { topic }");
                PrometheusMetricsNet.IncrementError();
            }
        }

        private async Task HandleIncomingMessage(string topic, byte[] payload)
        {
            if (payload.Length > maxMessageSizeBytes)
            {
                Console.WriteLine($"[WARN] Dropping oversized message on topic '{topic}': {payload.Length} bytes exceeds limit of {maxMessageSizeBytes} bytes.");
                PrometheusMetricsNet.IncrementMessagesDroppedOversized();
                // Tell the producer side — a local WARN is invisible to whoever
                // misconfigured their payload size.
                await PublishDropNotice(topic, payload.Length);
                return;
            }

            bool matched = false;
            foreach (var subscription in mqttSubscriptions)
            {
                if (MqttTopicFilterComparer.Compare(topic, subscription.Value) == MqttTopicFilterCompareResult.IsMatch)
                {
                    matched = true;
                    int connectionID = subscription.Key;
                    if (debugMode) Console.WriteLine($"[DEBUG] Forwarding message on topic '{topic}' ({payload.Length} bytes) to connectionID {connectionID}.");
                    bool enqueued = await keyboardManager.SendMQTTData(connectionID, payload);
                    if (enqueued)
                        PrometheusMetricsNet.RecordSubscriptionForwarded(connectionID, subscription.Value, payload.Length);
                }
            }
            if (!matched && debugMode)
            {
                Console.WriteLine($"[DEBUG] Incoming message on topic '{topic}' matched no active world subscription, dropping.");
            }
        }

        public async void Disconnect()
        {
            stopping = true;
            try
            {
                if (mqttClient.IsConnected)
                {
                    // Graceful counterpart of the LWT — a clean stop must not leave a
                    // stale retained "online".
                    await PublishBridgeState("offline");
                }
                await mqttClient.DisconnectAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to disconnect: {ex.Message}");
                PrometheusMetricsNet.IncrementError();
            }
        }

        public async void HandleMQTTCommand(string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Error: Incorrect number of arguments in MQTT command.");
                return;
            }
            switch (args[1])
            {
                case "SUB":
                    await MQTTSub(args);
                    break;
                case "RESUB":
                    await MQTTResub(args);
                    break;
                case "UNSUB":
                    await MQTTUnsub(args);
                    break;
                case "PUB":
                    await MQTTPub(args, false);
                    break;
                case "PUBR":
                    await MQTTPub(args, true);
                    break;
                default:
                    Console.WriteLine("Error: Invalid MQTT command.");
                    break;
            }
        }

        public async void HandleMQTTJoinWorld(string worldID, string instanceId, string groupId, string groupAccessType, bool ageGate, string region)
        {
            try
            {
                var mqttData = new
                {
                    timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    worldID = worldID,
                    instanceId = instanceId,
                    groupId = groupId,
                    groupAccessType = groupAccessType,
                    ageGate = ageGate,
                    region = region
                };

                string payload = JsonSerializer.Serialize(mqttData);
                var builder = new MqttApplicationMessageBuilder()
                    .WithTopic(joinWorldTopic)
                    .WithPayload(payload)
                    .WithRetainFlag(true)
                    .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);

                var mqttMessage = builder.Build();
                await mqttClient.PublishAsync(mqttMessage);
                PrometheusMetricsNet.IncrementMqttMessagesPublished();
                PrometheusMetricsNet.RecordTopicPublished(joinWorldTopic, Encoding.UTF8.GetByteCount(payload));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error publishing join world message: {ex.Message}");
                PrometheusMetricsNet.IncrementError();
            }
        }
        async Task MQTTSub(string[] args)
        {
            try
            {
                int connectionID = Int32.Parse(args[2]);
                if (connectionID < 0 || connectionID >= KeyboardManager.MAX_USABLE_CONNECTIONS)
                {
                    // The keyboard channel cannot address this ID — without the guard the
                    // subscription would persist and match traffic that can never be sent.
                    Console.WriteLine($"Error: SUB with out-of-range connectionID {connectionID}, ignoring.");
                    PrometheusMetricsNet.IncrementError();
                    return;
                }
                string topic = LogArg.Decode(args[3]);
                Console.WriteLine("Subscribing connectionID: " + connectionID + " to topic: " + topic);

                if (topic.StartsWith(baseTopic) && !topic.StartsWith(baseTopic + "/bridge") && IsValidMqttTopicFilter(topic))
                {
                    if (!mqttSubscriptions.TryGetValue(connectionID, out string existingTopic) || existingTopic != topic)
                    {
                        if (existingTopic != null)
                        {
                            // Same connectionID subscribing to a different topic - most likely two in-world
                            // devices sharing one connection ID (only one of them can work; last SUB wins)
                            Console.WriteLine($"[WARN] connectionID {connectionID} subscribed with a different topic (old: {existingTopic}, new: {topic}) - possible connection ID collision between two devices!");
                            PrometheusMetricsNet.IncrementError();
                            mqttSubscriptions.TryRemove(connectionID, out _);
                            if (!mqttSubscriptions.Any(entry => entry.Value == existingTopic))
                            {
                                await mqttClient.UnsubscribeAsync(existingTopic);
                            }
                        }
                        var result = await SubscribeQos1(topic);
                        if (!SubscribeGranted(result, topic))
                        {
                            PrometheusMetricsNet.UpdateSubscriptionInfo(mqttSubscriptions);
                            await keyboardManager.SendMQTTUnsubscribe(connectionID);
                            return;
                        }
                        mqttSubscriptions.TryAdd(connectionID, topic);
                        PrometheusMetricsNet.UpdateSubscriptionInfo(mqttSubscriptions);
                        await keyboardManager.SendMQTTSubscribe(connectionID, topic);
                        PrometheusMetricsNet.IncrementMqttSubscriptions();
                    }
                    else
                    {
                        // The world retries SUB when our ack got lost on the keyboard channel - always re-ack,
                        // otherwise the world waits forever for a subscription we already hold
                        Console.WriteLine("Duplicate SUB from connectionID: " + connectionID + " for topic: " + topic + ", re-sending ack.");
                        await keyboardManager.SendMQTTSubscribe(connectionID, topic);
                    }
                }
                else
                {
                    // Send unsubscribe if topic is invalid
                    await keyboardManager.SendMQTTUnsubscribe(connectionID);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("Error subscribing connectionID to topic: " + e.Message);
            }
        }

        async Task MQTTUnsub(string[] args)
        {
            try
            {
                int connectionID = Int32.Parse(args[2]);
                Console.WriteLine("Unsubscribing connectionID: " + connectionID + " from topics");

                if (mqttSubscriptions.TryRemove(connectionID, out string removedTopic))
                {
                    int subscriberCount = mqttSubscriptions.Count(entry => entry.Value == removedTopic);
                    if (subscriberCount == 0)
                    {
                        await mqttClient.UnsubscribeAsync(removedTopic);
                    }
                    PrometheusMetricsNet.UpdateSubscriptionInfo(mqttSubscriptions);
                    await keyboardManager.SendMQTTUnsubscribe(connectionID);
                    PrometheusMetricsNet.DecrementMqttSubscriptions();
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("Error unsubscribing from topics: " + e.Message);
            }
        }

        async Task MQTTResub(string[] args)
        {
            try
            {
                int connectionID = Int32.Parse(args[2]);
                if (connectionID < 0 || connectionID >= KeyboardManager.MAX_USABLE_CONNECTIONS)
                {
                    Console.WriteLine($"Error: RESUB with out-of-range connectionID {connectionID}, ignoring.");
                    PrometheusMetricsNet.IncrementError();
                    return;
                }
                string topic = LogArg.Decode(args[3]);
                Console.WriteLine("Resubscribing connectionID: " + connectionID + " to topic: " + topic);

                if (mqttSubscriptions.TryRemove(connectionID, out string oldTopic))
                {
                    int subscriberCount = mqttSubscriptions.Count(entry => entry.Value == oldTopic);
                    if (subscriberCount == 0)
                    {
                        await mqttClient.UnsubscribeAsync(oldTopic);
                    }
                }

                if (topic.StartsWith(baseTopic) && !topic.StartsWith(baseTopic + "/bridge") && IsValidMqttTopicFilter(topic))
                {
                    var result = await SubscribeQos1(topic);
                    if (!SubscribeGranted(result, topic))
                    {
                        PrometheusMetricsNet.UpdateSubscriptionInfo(mqttSubscriptions);
                        await keyboardManager.SendMQTTUnsubscribe(connectionID);
                        return;
                    }
                    mqttSubscriptions.TryAdd(connectionID, topic);
                    PrometheusMetricsNet.UpdateSubscriptionInfo(mqttSubscriptions);
                    await keyboardManager.SendMQTTResubscribe(connectionID, topic);
                }
                else
                {
                    PrometheusMetricsNet.UpdateSubscriptionInfo(mqttSubscriptions);
                    await keyboardManager.SendMQTTUnsubscribe(connectionID);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("Error resubscribing topic: " + e.Message);
            }
        }

        async Task MQTTPub(string[] args, bool retain)
        {
            try
            {
                if (args.Length < 4)
                {
                    Console.WriteLine("Error: Incorrect number of arguments in MQTT publish request.");
                    return;
                }
                string topic = LogArg.Decode(args[2]);
                string payload = LogArg.Decode(args[3]);

                if (!IsValidMqttTopicFilter(topic))
                {
                    Console.WriteLine("Error: Invalid MQTT topic format: " + topic);
                    return;
                }
                await PublishMessage(topic, payload, retain);
            }
            catch (Exception e)
            {
                Console.WriteLine("Error publishing MQTT Topic: " + e.Message);
            }
        }

        // MQTTnet does not throw when the broker refuses a subscription - the per-topic
        // reason codes in the SUBACK must be checked explicitly (>= 128 means failure)
        private bool SubscribeGranted(MqttClientSubscribeResult result, string topic)
        {
            foreach (var item in result.Items)
            {
                if ((int)item.ResultCode >= 128)
                {
                    Console.WriteLine($"Broker rejected subscription to topic: {topic} with code: {item.ResultCode}");
                    PrometheusMetricsNet.IncrementError();
                    return false;
                }
            }
            return true;
        }

        private bool IsValidMqttTopicFilter(string topic)
        {
            if (string.IsNullOrEmpty(topic) || topic.Contains('\0')) return false;

            var segments = topic.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i];

                if (segment.Contains('+') && segment != "+")
                    return false;

                if (segment.Contains('#'))
                {
                    if (!(i == segments.Length - 1 && segment == "#"))
                        return false;
                }
            }
            return true;
        }

        async Task ClearSubscriptions()
        {
            var subscriptions = mqttSubscriptions.ToList();
            foreach (var kvp in subscriptions)
            {
                await mqttClient.UnsubscribeAsync(kvp.Value);
                mqttSubscriptions.TryRemove(kvp.Key, out _);
            }
            PrometheusMetricsNet.UpdateSubscriptionInfo(mqttSubscriptions);
            PrometheusMetricsNet.SetMqttSubscriptions(0);
        }

        public async void Reset()
        {
            await ClearSubscriptions();
        }
    }
}
