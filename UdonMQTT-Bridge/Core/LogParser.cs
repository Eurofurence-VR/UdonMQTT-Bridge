using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace UdonMQTT
{
    class LogParser
    {
        const int MAX_BYTES_PER_LINE = 100000;
        const int CONNECTION_KEY_LENGTH = 8;
        const string BEHAVIOUR_JOINWORLD_TAG = "[Behaviour] Joining wrld";
        const string UDONMQTT_TAG = "[UdonMQTT]";
        byte[] lineSeparator = Encoding.UTF8.GetBytes("\r\n");

        KeyboardManager keyboardManager;
        MQTTManager mqttManager;
        FileStream currentLog;
        long previousFileLength = 0;
        // Active connection key
        string connectionKey;
        // Old connection key (kept valid for a grace period)
        string oldConnectionKey = null;
        // First ping received flag
        bool firstPingReceived = false;

        // Log parser interval from config
        private readonly int logparserIntervalMS;
        private readonly int minVrcProcessSeconds;
        private string logFolder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "Low\\VRChat\\VRChat";
        private volatile bool logFound = false;
        private FileSystemWatcher logWatcher = null;

        // Configurable intervals
        private TimeSpan keyUpdateInterval; // How often to rotate
        private TimeSpan keyGracePeriod;     // Grace period for old key

        // Tracking for periodic key updates
        DateTime nextKeyUpdateTime = DateTime.MinValue;
        DateTime oldKeyExpiryTime = DateTime.MinValue;

        bool debugMode;

        public LogParser(KeyboardManager _keyboardManager, MQTTManager _mqttManager, Config _config)
        {
            keyboardManager = _keyboardManager;
            mqttManager = _mqttManager;
            logparserIntervalMS = _config.LogparserIntervalMS;
            minVrcProcessSeconds = _config.MinVrcProcessSeconds;
            keyUpdateInterval = TimeSpan.FromMinutes(_config.KeyUpdateIntervalMinutes);
            keyGracePeriod = TimeSpan.FromMinutes(_config.KeyGracePeriodMinutes);
            debugMode = _config.DebugMode;

            GenerateConnectionKey(); // Initial connection key
            nextKeyUpdateTime = DateTime.Now + keyUpdateInterval; // Schedule the first rotation
        }

        void GenerateConnectionKey()
        {
            connectionKey = RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789", CONNECTION_KEY_LENGTH);
        }

        void OnLogCreated(object sender, FileSystemEventArgs e)
        {
            if (debugMode) Console.WriteLine($"[DEBUG] New log file created: {e.FullPath}");
            // A new log file was created, we will pick it up in the next Run loop iteration
            logFound = false;
        }

        public void Run(CancellationToken cts)
        {
            try
            {
                // Start log parsing
                byte[] bytes = new byte[MAX_BYTES_PER_LINE];
                int bytesOffset = 0;
                Console.WriteLine("Starting log parser.");
                while (true)
                {
                    if (cts.IsCancellationRequested)
                    {
                        Console.WriteLine("Stopping Logparsing.");
                        break;
                    }
                    // Check if VRChat window is found, if not, we consider the log lost
                    if (!keyboardManager.WindowFound)
                        logFound = false;

                    // Check for new log file and VRChat processes if we don't have one yet
                    if (!logFound)
                    {
                        PrometheusMetricsNet.SetLogfileFound(false);
                        if (currentLog != null)
                        {
                            // Log is still open from before, close it
                            currentLog.Close();
                            previousFileLength = 0;
                        }
                        bytesOffset = 0;
                        if (logWatcher == null)
                        {
                            // Add a watcher for newly opened output logs in the future
                            logWatcher = new FileSystemWatcher(logFolder);
                            logWatcher.NotifyFilter = NotifyFilters.FileName;
                            logWatcher.Created += OnLogCreated;
                            logWatcher.Filter = "output_log_*.txt";
                            logWatcher.EnableRaisingEvents = true;
                        }
                        // Use the same PID that KeyboardManager resolved via the window handle,
                        // so the log and the keyboard target are always the same VRChat instance.
                        uint windowPid = keyboardManager.WindowPid;
                        if (windowPid == 0)
                        {
                            Thread.Sleep(1000);
                            continue;
                        }

                        // Also enforce the minVrcProcessSeconds guard to avoid picking up a freshly
                        // launched VRChat that hasn't written meaningful log data yet.
                        try
                        {
                            var proc = Process.GetProcessById((int)windowPid);
                            if ((DateTime.Now - proc.StartTime).TotalSeconds < minVrcProcessSeconds)
                            {
                                if (debugMode) Console.WriteLine($"[DEBUG] VRChat PID={windowPid} has not been running for {minVrcProcessSeconds}s yet, waiting.");
                                Thread.Sleep(1000);
                                continue;
                            }
                        }
                        catch
                        {
                            // Process already exited; window will be invalidated by KeyboardManager
                            Thread.Sleep(1000);
                            continue;
                        }

                        try
                        {
                            if (Directory.Exists(logFolder))
                            {
                                string[] logs = Directory.GetFiles(logFolder, "output_log_*.txt");
                                if (logs.Length > 0)
                                {
                                    // Pick the newest log (by creation time)
                                    string newestLog = logs
                                        .OrderByDescending(File.GetCreationTime)
                                        .FirstOrDefault();

                                    if (!string.IsNullOrEmpty(newestLog))
                                    {
                                        // Validate that this log is held open by the same PID as the window
                                        bool validLog = false;
                                        if (FileInUseChecker.TryGetLockingProcesses(newestLog, out var holders))
                                        {
                                            validLog = holders.Any(h => h.Pid == (int)windowPid);
                                        }
                                        if (!validLog)
                                        {
                                            if (debugMode) Console.WriteLine($"[DEBUG] Newest log {newestLog} is not held by VRChat PID={windowPid}, waiting.");
                                            Thread.Sleep(1000);
                                            continue;
                                        }
                                        currentLog = File.Open(newestLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                                        previousFileLength = currentLog.Length;
                                        logFound = true;
                                        PrometheusMetricsNet.SetLogfileFound(true);
                                        Console.WriteLine("Active VRChat log switched to: " + newestLog);
                                    }
                                }
                            }
                            else
                            {
                                Thread.Sleep(1000);
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[ERROR] Exception while handling logs: {ex.Message}");
                            Thread.Sleep(1000); // Wait before retrying
                        }
                    }

                    // Periodically rotate the connection key
                    if (DateTime.Now >= nextKeyUpdateTime)
                    {
                        oldConnectionKey = connectionKey;
                        oldKeyExpiryTime = DateTime.Now + keyGracePeriod;
                        nextKeyUpdateTime = DateTime.Now + keyUpdateInterval;
                        GenerateConnectionKey();
                    }
                    // Clear expired old key
                    if (oldConnectionKey != null && DateTime.Now >= oldKeyExpiryTime)
                    {
                        oldConnectionKey = null;
                    }

                    if (logFound && currentLog.Length > previousFileLength)
                    {
                        currentLog.Seek(previousFileLength, SeekOrigin.Begin);
                        previousFileLength = currentLog.Length;

                        // Read bytes from the log.  Do not assume all lines are completely flushed at once
                        while (currentLog.Position < previousFileLength)
                        {
                            if (bytesOffset >= MAX_BYTES_PER_LINE)
                            {
                                // Line exceeds buffer, discard and skip to next line
                                if (debugMode) Console.WriteLine($"[DEBUG] Log line exceeded {MAX_BYTES_PER_LINE} bytes, skipping.");
                                bytesOffset = 0;
                            }
                            bytes[bytesOffset] = (byte)currentLog.ReadByte();
                            if (bytes[bytesOffset] == lineSeparator[lineSeparator.Length - 1])
                            {
                                int tempOffset = bytesOffset;
                                bool separatorMatch = true;
                                for (int i = lineSeparator.Length - 1; i >= 0; i--)
                                    if (tempOffset < 0 || bytes[tempOffset--] != lineSeparator[i])
                                    {
                                        separatorMatch = false;
                                        break;
                                    }

                                if (separatorMatch)
                                {
                                    ProcessLogLine(Encoding.UTF8.GetString(bytes, 0, bytesOffset - lineSeparator.Length + 1));
                                    bytesOffset = 0;
                                    continue;
                                }
                            }
                            bytesOffset++;
                        }
                    }
                    // Wait a bit before checking for new log data
                    Thread.Sleep(logparserIntervalMS);
                }
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("Log parser stopped.");
            }
            finally
            {
                currentLog?.Close();
                logWatcher?.Dispose();
                logWatcher = null;
            }
        }

        void ProcessLogLine(string line)
        {

            // --- Get world information ---
            // Example:
            // 2021.01.01 00:00:00 Log        -  [Behaviour] Joining wrld_xxx:12345~group(grp_xxx)~groupAccessType(public)~ageGate~region(eu)
            if (line.Length >= 34 + BEHAVIOUR_JOINWORLD_TAG.Length &&
                string.CompareOrdinal(line, 34, BEHAVIOUR_JOINWORLD_TAG, 0, BEHAVIOUR_JOINWORLD_TAG.Length) == 0)
            {
                // Start 4 characters before the tag; next char should be 'w' from 'wrld_...'
                string payload = line.Substring(34 + BEHAVIOUR_JOINWORLD_TAG.Length - 4);

                // Match worldId and instanceId, then allow arbitrary ~modifier segments
                // (private, friends, hidden, canRequestInvite, nonce, group, groupAccessType, ageGate, region, etc.)
                var baseMatch = Regex.Match(
                    payload,
                    @"^(?<worldId>wrld_[0-9A-Fa-f-]{36}):(?<instanceId>\d+)(?<modifiers>(?:~.*)?)$"
                );

                if (baseMatch.Success)
                {
                    string worldId = baseMatch.Groups["worldId"].Value;
                    string instanceId = baseMatch.Groups["instanceId"].Value;
                    string modifiers = baseMatch.Groups["modifiers"].Value;

                    // Extract known fields from modifiers individually; unknown modifiers are safely ignored
                    var groupMatch = Regex.Match(modifiers, @"~group\((?<v>grp_[0-9A-Fa-f-]{36})\)");
                    string groupId = groupMatch.Success ? groupMatch.Groups["v"].Value : null;

                    var accessMatch = Regex.Match(modifiers, @"~groupAccessType\((?<v>[a-z]+)\)");
                    string groupAccessType = accessMatch.Success ? accessMatch.Groups["v"].Value : null;

                    bool ageGate = modifiers.Contains("~ageGate");

                    var regionMatch = Regex.Match(modifiers, @"~region\((?<v>[a-z]+)\)");
                    string region = regionMatch.Success ? regionMatch.Groups["v"].Value : null;

                    mqttManager.HandleMQTTJoinWorld(
                        worldId,
                        instanceId,
                        groupId,
                        groupAccessType,
                        ageGate,
                        region);
                    Console.WriteLine($"[WorldJoin] Joining WorldId: {worldId}, InstanceId: {instanceId}, GroupId: {groupId}, GroupAccessType: {groupAccessType}, AgeGate: {ageGate}, Region: {region}");
                }
                else
                {
                    // If format changes, you still get a notice without affecting the rest of the pipeline
                    Console.WriteLine($"[WorldJoin] Unparsed payload: {payload}");
                }
                PrometheusMetricsNet.IncrementLogLinesProcessed();

                return; // Do not continue into the [UdonMQTT] handling below
            }

            // Log lines are expected to be in this format, separated by spaces, with arbitrary data arguments in base64
            // 2021.03.16 20:00:01 Log        -  [UdonMQTT] RESET
            // 2021.01.01 00:00:00 Log        -  [UdonMQTT] PING
            // 2021.01.01 00:00:00 Log        -  [UdonMQTT] connectionKey SUB connectionID base64encoded_UTF8_topic_string
            // 2021.01.01 00:00:00 Log        -  [UdonMQTT] connectionKey UNSUB connectionID
            // 2021.01.01 00:00:00 Log        -  [UdonMQTT] connectionKey RESUB connectionID base64encoded_UTF8_topic_string
            // 2021.01.01 00:00:00 Log        -  [UdonMQTT] connectionKey PUB base64encoded_UTF8_topic_string base64encoded_UTF8_data_string
            // 2021.01.01 00:00:00 Log        -  [UdonMQTT] connectionKey PUBR base64encoded_UTF8_topic_string base64encoded_UTF8_data_string
            if (line.Length >= 34 + UDONMQTT_TAG.Length &&
                string.CompareOrdinal(line, 34, UDONMQTT_TAG, 0, UDONMQTT_TAG.Length) == 0)
            {
                string[] args = line.Substring(34 + UDONMQTT_TAG.Length + 1).Split(' ');

                // Check if first argument matches either the current key or the still-valid old key
                bool isCurrentKey = (args[0] != "" && args[0] == connectionKey);
                bool isOldKey = (oldConnectionKey != null && DateTime.Now < oldKeyExpiryTime && args[0] == oldConnectionKey);

                if (isCurrentKey || isOldKey)
                {
                    // If the first argument is the connectionKey we assume its an MQTT command
                    mqttManager.HandleMQTTCommand(args);
                }
                // If the first argument is not the connectionKey, check if it's a status command
                else
                {
                    switch (args[0])
                    {
                        case "PING":
                            Ping();
                            break;
                        case "RESET":
                            Reset();
                            break;
                        case "ONLINE":
                            Online();
                            break;
                        case "BADLINE":
                            // World-side corruption report: [UdonMQTT] BADLINE <stage>
                            // (d = decode, l = length gate, p = parse, r = record cap)
                            Badline(args.Length > 1 ? args[1] : "unknown");
                            break;
                    }
                }
                PrometheusMetricsNet.IncrementLogLinesProcessed();
            }
        }
        void Online()
        {
            Console.WriteLine("World sent ONLINE status. We are now online.");
            PrometheusMetricsNet.SetWorldConnected(true);
            if (mqttManager.SubscriptionCount == 0)
            {
                Console.WriteLine("[WARN] World is online with no subscriptions registered (normal right after a world load - SUBs should follow within seconds). If this state persists, the world is assuming stale subscriptions from before a bridge restart and needs a rejoin/reload to re-subscribe.");
            }
        }
        void Badline(string stage)
        {
            Console.WriteLine($"[WARN] World reported a corrupt keyboard line (stage '{stage}').");
            PrometheusMetricsNet.IncrementWorldBadline(stage);
        }
        void Reset()
        {
            // This should only be called once on world change
            Console.WriteLine("World send reset. Clearing connections.");
            PrometheusMetricsNet.SetWorldConnected(false);
            keyboardManager.Reset();
            mqttManager.Reset();
            firstPingReceived = false;
        }
        void Ping()
        {
            // PING messages are sent from Udon to signal that the logic is still running.
            if (!firstPingReceived)
            {
                Console.WriteLine("First PING received from World. Sending PONG, we should be online soon.");
                firstPingReceived = true;
            }
            keyboardManager.SendPingResponse(connectionKey);
        }
    }
}
