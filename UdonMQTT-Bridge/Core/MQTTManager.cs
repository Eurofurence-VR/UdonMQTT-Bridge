using MQTTnet;
using MQTTnet.Protocol;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace UdonMQTT
{
    class MQTTManager
    {
        private IMqttClient mqttClient;
        private MqttClientOptions mqttOptions;
        private KeyboardManager keyboardManager;
        private ConcurrentDictionary<int, string> mqttSubscriptions = new ConcurrentDictionary<int, string>();
        private string baseTopic;
        private string joinWorldTopic;
        private int maxMessageSizeBytes;
        private bool debugMode;

        public MQTTManager(KeyboardManager _keyboardManager, Config _config)
        {
            keyboardManager = _keyboardManager;
            baseTopic = _config.BaseTopic;
            joinWorldTopic = _config.JoinWorldTopic;
            maxMessageSizeBytes = _config.MaxMessageSizeBytes;
            debugMode = _config.DebugMode;

            var factory = new MqttClientFactory();
            mqttClient = factory.CreateMqttClient();

            var optionsBuilder = new MqttClientOptionsBuilder()
                .WithTcpServer(_config.BrokerAddress, _config.Port)
                .WithCredentials(_config.Username, _config.Password)
                .WithCleanSession();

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

            mqttOptions = optionsBuilder.Build();

            mqttClient.ConnectedAsync += e =>
            {
                Console.WriteLine("Connected to MQTT broker.");
                PrometheusMetricsNet.SetMqttConnected(true);
                return Task.CompletedTask;
            };

            mqttClient.ApplicationMessageReceivedAsync += async e =>
            {
                string topic = e.ApplicationMessage.Topic;
                var sequence = e.ApplicationMessage.Payload;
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
            };

            mqttClient.DisconnectedAsync += async e =>
            {
                Console.WriteLine("Disconnected from MQTT broker. Retrying");
                await TryConnect();
                if (mqttClient.IsConnected)
                {
                    Console.WriteLine("Reconnected to MQTT broker.");
                    PrometheusMetricsNet.SetMqttConnected(true);
                    foreach (var subscription in mqttSubscriptions)
                    {
                        Console.WriteLine("Resubscribing to topic: " + subscription.Value);
                        await mqttClient.SubscribeAsync(subscription.Value);
                        
                    }
                }
                else
                {
                    Console.WriteLine("Reconnection failed.");
                    PrometheusMetricsNet.SetMqttConnected(false);
                    PrometheusMetricsNet.IncrementError();
                }
            };
        }

        public async void Connect()
        {
            await TryConnect();
        }

        private async Task TryConnect()
        {
            try
            {
                await mqttClient.ConnectAsync(mqttOptions);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"MQTT connection failed: {ex.Message}");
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
                return;
            }

            foreach (var subscription in mqttSubscriptions)
            {
                if (MqttTopicFilterComparer.Compare(topic, subscription.Value) == MqttTopicFilterCompareResult.IsMatch)
                {
                    int connectionID = subscription.Key;
                    await keyboardManager.SendMQTTData(connectionID, payload);
                }
            }
        }

        public async void Disconnect()
        {
            try
            {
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

                var builder = new MqttApplicationMessageBuilder()
                    .WithTopic(joinWorldTopic)
                    .WithPayload(JsonSerializer.Serialize(mqttData))
                    .WithRetainFlag(true)
                    .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);

                var mqttMessage = builder.Build();
                await mqttClient.PublishAsync(mqttMessage);
                PrometheusMetricsNet.IncrementMqttMessagesPublished();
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
                string topic = Encoding.Unicode.GetString(Convert.FromBase64String(args[3]));
                Console.WriteLine("Subscribing connectionID: " + connectionID + " to topic: " + topic);

                if (topic.StartsWith(baseTopic) && !topic.StartsWith(baseTopic + "/bridge") && IsValidMqttTopicFilter(topic))
                {
                    if (!mqttSubscriptions.TryGetValue(connectionID, out string existingTopic) || existingTopic != topic)
                    {
                        await mqttClient.SubscribeAsync(topic);
                        mqttSubscriptions.TryAdd(connectionID, topic);
                        await keyboardManager.SendMQTTSubscribe(connectionID, topic);
                        PrometheusMetricsNet.IncrementMqttSubscriptions();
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
                string topic = Encoding.Unicode.GetString(Convert.FromBase64String(args[3]));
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
                    mqttSubscriptions.TryAdd(connectionID, topic);
                    await mqttClient.SubscribeAsync(topic);
                    await keyboardManager.SendMQTTResubscribe(connectionID, topic);
                }
                else
                {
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
                string topic = Encoding.Unicode.GetString(Convert.FromBase64String(args[2]));
                string payload = Encoding.Unicode.GetString(Convert.FromBase64String(args[3]));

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
            PrometheusMetricsNet.SetMqttSubscriptions(0);
        }

        public async void Reset()
        {
            await ClearSubscriptions();
        }
    }
}
