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
        const int KEY_SESSION_LENGTH = 4;
        const string KEY_ALPHABET = "abcdefghijklmnopqrstuvwxyz0123456789";

        // A world from before UdonMQTT 2.5.1 that stays online across a quick bridge restart never
        // re-subscribes. Withholding PONGs past its 15 s pong timeout makes it reconnect, and the
        // reconnect re-subscribes every consumer.
        const int STALE_WORLD_PONG_PAUSE_SECONDS = 16;
        const string BEHAVIOUR_JOINWORLD_TAG = "[Behaviour] Joining wrld";
        const string UDONMQTT_TAG = "[UdonMQTT]";
        byte[] lineSeparator = Encoding.UTF8.GetBytes("\r\n");

        KeyboardManager keyboardManager;
        MQTTManager mqttManager;
        FileStream currentLog;
        long previousFileLength = 0;
        // Active connection key, "<session>-<random>". The session part is new for every bridge session
        // (start, world reset) and kept by rotations, so a world (UdonMQTT 2.5.1+) tells a restarted
        // bridge from a key rotation and re-subscribes its consumers.
        string connectionKey;
        string keySession;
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
        private bool windowWasFound = false;

        // Configurable intervals
        private TimeSpan keyUpdateInterval; // How often to rotate
        private TimeSpan keyGracePeriod;     // Grace period for old key

        // Tracking for periodic key updates
        DateTime nextKeyUpdateTime = DateTime.MinValue;
        DateTime oldKeyExpiryTime = DateTime.MinValue;

        // Ping timeout tracking: ONLINE used to latch world_connected forever (RESET is
        // only sent on a clean world change) — a VRChat crash or wedged world logic left
        // the state stale. The world pings ~every 10 s while its logic runs.
        private readonly TimeSpan pingTimeout;
        private DateTime lastPingTime = DateTime.MinValue;
        private bool worldOnline = false;
        private bool onlineSeenThisSession = false;

        // Stale world: no ONLINE between this session's first PONG and the next PING means the world was
        // already online with the previous bridge session and still assumes its subscriptions.
        private bool staleWorldChecked = false;
        private DateTime withholdPongsUntil = DateTime.MinValue;

        // Rate limit for stale-key warnings (they can arrive in bursts)
        private DateTime lastStaleKeyWarn = DateTime.MinValue;

        // Tailing: Windows sends no reliable change notification while VRChat holds its log open (a
        // FileSystemWatcher on Size/LastWrite fires about once a minute), so the loop blocks between size checks:
        // every LogparserIntervalMS while idle, every millisecond on a high-resolution timer while a MIDI frame
        // waits for its MACK. A sent frame, a new log file or a stop wakes it at once. One size check is a single
        // GetFileSizeEx call; nothing spins.
        private readonly AutoResetEvent logActivity = new AutoResetEvent(false);
        private HighResolutionTimer fastTimer;
        private readonly byte[] readBuffer = new byte[65536];

        // VRChat's own MIDI errors. An exception is one "Error"/"Exception" line followed by its stack trace;
        // a stack through VRCMidiHandler / VRCPortMidi is an error in VRChat's MIDI input. The known one is
        // "Index was outside the bounds of the array" from VRCPortMidiInput.Update when more than 128 events
        // wait in one frame (PortMidi buffer overrun).
        private string lastLogErrorMessage = "";
        private bool lastLogErrorCounted = true;
        private DateTime lastMidiErrorWarn = DateTime.MinValue;
        private int midiErrorsSinceWarn = 0;

        bool debugMode;

        public LogParser(KeyboardManager _keyboardManager, MQTTManager _mqttManager, Config _config)
        {
            keyboardManager = _keyboardManager;
            mqttManager = _mqttManager;
            logparserIntervalMS = _config.LogparserIntervalMS;
            minVrcProcessSeconds = _config.MinVrcProcessSeconds;
            keyUpdateInterval = TimeSpan.FromMinutes(_config.KeyUpdateIntervalMinutes);
            keyGracePeriod = TimeSpan.FromMinutes(_config.KeyGracePeriodMinutes);
            pingTimeout = TimeSpan.FromSeconds(_config.PingTimeoutSeconds);
            debugMode = _config.DebugMode;

            keySession = NewKeySession();
            GenerateConnectionKey(); // Initial connection key
            nextKeyUpdateTime = DateTime.Now + keyUpdateInterval; // Schedule the first rotation
            keyboardManager.SetMidiFrameSentHandler(() => logActivity.Set());
        }

        internal static string NewKeySession() => RandomNumberGenerator.GetString(KEY_ALPHABET, KEY_SESSION_LENGTH);

        internal static string NewConnectionKey(string session) =>
            session + "-" + RandomNumberGenerator.GetString(KEY_ALPHABET, CONNECTION_KEY_LENGTH);

        void GenerateConnectionKey()
        {
            connectionKey = NewConnectionKey(keySession);
        }

        void OnLogCreated(object sender, FileSystemEventArgs e)
        {
            if (debugMode) Console.WriteLine($"[DEBUG] New log file created: {e.FullPath}");
            // A new log file was created, we will pick it up in the next Run loop iteration
            logFound = false;
            logActivity.Set();
        }

        // Blocks until the next size check is due (see the tailing note above).
        void WaitForLogActivity(CancellationToken cts)
        {
            if (keyboardManager.MidiAwaitingAck)
            {
                fastTimer ??= new HighResolutionTimer();
                fastTimer.Start(1);
                WaitHandle.WaitAny(new WaitHandle[] { logActivity, fastTimer, cts.WaitHandle });
                return;
            }
            WaitHandle.WaitAny(new WaitHandle[] { logActivity, cts.WaitHandle }, logparserIntervalMS);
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
                    bool windowFound = keyboardManager.WindowFound;
                    if (!windowFound)
                    {
                        logFound = false;
                        if (windowWasFound)
                        {
                            // VRChat exited or crashed — that world session can never come
                            // back, so drop its subscriptions now instead of consuming
                            // broker messages for a dead session until the next RESET.
                            Console.WriteLine("VRChat window lost — clearing world state and subscriptions.");
                            ClearWorldState();
                        }
                    }
                    windowWasFound = windowFound;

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
                                        CheckMidiLaunchArgument(newestLog);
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

                    // Ping timeout: pings stopped → the world session is gone (VRChat
                    // crash, player left, logic wedged). Without this the ONLINE state
                    // stays latched and the bridge types into a dead accumulator forever.
                    if (worldOnline && lastPingTime != DateTime.MinValue &&
                        DateTime.Now - lastPingTime > pingTimeout)
                    {
                        Console.WriteLine($"[WARN] No PING from world for {pingTimeout.TotalSeconds:F0}s — marking world disconnected.");
                        worldOnline = false;
                        PrometheusMetricsNet.SetWorldConnected(false);
                    }

                    if (logFound && currentLog.Length > previousFileLength)
                    {
                        currentLog.Seek(previousFileLength, SeekOrigin.Begin);
                        long end = currentLog.Length;

                        // Read blocks from the log. Do not assume all lines are completely flushed at once:
                        // a partial line stays in 'bytes' until its "\r\n" arrives.
                        while (previousFileLength < end)
                        {
                            int n = currentLog.Read(readBuffer, 0, (int)Math.Min(readBuffer.Length, end - previousFileLength));
                            if (n <= 0) break;
                            previousFileLength += n;
                            for (int k = 0; k < n; k++)
                            {
                                if (bytesOffset >= MAX_BYTES_PER_LINE)
                                {
                                    // Line exceeds buffer, discard and skip to next line
                                    if (debugMode) Console.WriteLine($"[DEBUG] Log line exceeded {MAX_BYTES_PER_LINE} bytes, skipping.");
                                    bytesOffset = 0;
                                }
                                byte b = readBuffer[k];
                                bytes[bytesOffset] = b;
                                if (b == lineSeparator[1] && bytesOffset > 0 && bytes[bytesOffset - 1] == lineSeparator[0])
                                {
                                    ProcessLogLine(Encoding.UTF8.GetString(bytes, 0, bytesOffset - 1));
                                    bytesOffset = 0;
                                    continue;
                                }
                                bytesOffset++;
                            }
                        }
                    }

                    if (logFound) WaitForLogActivity(cts);
                    else Thread.Sleep(logparserIntervalMS);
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
                fastTimer?.Dispose();
                fastTimer = null;
            }
        }

        void CheckVrchatMidiError(string line)
        {
            bool timestamped = line.Length > 34 && line[4] == '.' && line[7] == '.' && line[13] == ':';
            if (timestamped)
            {
                string level = line.Substring(20, 9).TrimEnd();
                if (level == "Error" || level == "Exception")
                {
                    string message = line.Substring(34);
                    int nl = message.IndexOf('\n');
                    lastLogErrorMessage = (nl >= 0 ? message.Substring(0, nl) : message).Trim();
                    lastLogErrorCounted = false;
                }
                else
                {
                    lastLogErrorCounted = true;
                }
            }

            string kind = null;
            if (line.Contains("Could Not Open Midi Device") || line.Contains("Error opening Default Device")
                || line.Contains("Failed to open MIDI input device"))
                kind = "open";
            else if (line.Contains("VRCMidiHandler") || line.Contains("VRCPortMidi"))
                kind = "read";
            if (kind == null) return;

            // count an exception once, however many of its stack lines name the MIDI classes
            if (kind == "read" && lastLogErrorCounted) return;
            lastLogErrorCounted = true;

            PrometheusMetricsNet.IncrementVrchatMidiError(kind);
            if (kind == "read") keyboardManager.OnVrchatMidiReadError();
            midiErrorsSinceWarn++;
            if (DateTime.Now - lastMidiErrorWarn < TimeSpan.FromSeconds(10)) return;
            string detail = kind == "open"
                ? "VRChat could not open its MIDI input - check the port exists and VRChat runs with --midi=<port name>."
                : "VRChat's MIDI input threw while reading the port - more than 128 MIDI events waiting in one frame overrun its buffer; frames of that moment are lost and resent after MRDY.";
            Console.WriteLine($"[WARN] VRChat MIDI error ({kind}, {midiErrorsSinceWarn} since last report): {(kind == "open" ? line.Substring(Math.Min(34, line.Length)).Trim() : lastLogErrorMessage)} - {detail}");
            lastMidiErrorWarn = DateTime.Now;
            midiErrorsSinceWarn = 0;
        }

        // In MIDI mode: VRChat only reads MIDI when started with --midi=<name>, where <name> is matched as a
        // case-insensitive substring of the device name. Its arguments are logged at the top of the log file.
        void CheckMidiLaunchArgument(string logPath)
        {
            if (!keyboardManager.UsesMidi) return;
            try
            {
                using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var head = new byte[Math.Min(fs.Length, 262144)];
                int n = fs.Read(head, 0, head.Length);
                var match = Regex.Match(Encoding.UTF8.GetString(head, 0, n), @"Arg: --midi=(?<name>[^\r\n]*)");
                string device = keyboardManager.MidiDeviceName;
                if (!match.Success)
                    Console.WriteLine($"[WARN] VRChat was started without --midi=<port>: MIDI frames to '{device}' will not arrive. Start it with --midi={device}.");
                else if (device.IndexOf(match.Groups["name"].Value.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                    Console.WriteLine($"[WARN] VRChat listens to MIDI device '{match.Groups["name"].Value.Trim()}', the bridge sends to '{device}'.");
                else
                    Console.WriteLine($"VRChat listens to MIDI via --midi={match.Groups["name"].Value.Trim()}.");
            }
            catch (Exception ex)
            {
                if (debugMode) Console.WriteLine($"[DEBUG] Could not check VRChat's --midi argument: {ex.Message}");
            }
        }

        void ProcessLogLine(string line)
        {
            CheckVrchatMidiError(line);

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
                        // MIDI ingress feedback: [UdonMQTT] MACK|MNAK|MRDY <seq>
                        case "MACK":
                            if (TryParseSeq(args, out int ackSeq)) keyboardManager.OnMidiAck(ackSeq);
                            break;
                        case "MNAK":
                            if (TryParseSeq(args, out int nakSeq)) keyboardManager.OnMidiNak(nakSeq);
                            break;
                        case "MRDY":
                            if (TryParseSeq(args, out int readySeq)) keyboardManager.OnMidiReady(readySeq);
                            break;
                        default:
                            // Keyed command shape but neither the current key, the grace-period
                            // old key, nor a status command: a stale key (lost key line /
                            // expired grace) or a stale world session. Silent drops here
                            // masked real outages in the past — count and (rate-limited) warn.
                            if (args.Length >= 2)
                            {
                                PrometheusMetricsNet.IncrementCommandRejectedStaleKey();
                                if (DateTime.Now - lastStaleKeyWarn > TimeSpan.FromSeconds(10))
                                {
                                    lastStaleKeyWarn = DateTime.Now;
                                    Console.WriteLine($"[WARN] Ignoring world command '{args[1]}' with stale/unknown connection key — the world should recover on the next PONG key delivery.");
                                }
                            }
                            break;
                    }
                }
                PrometheusMetricsNet.IncrementLogLinesProcessed();
            }
        }
        static bool TryParseSeq(string[] args, out int seq)
        {
            seq = 0;
            return args.Length > 1 && int.TryParse(args[1], out seq) && seq >= -1 && seq <= 127;
        }

        void Online()
        {
            Console.WriteLine("World sent ONLINE status. We are now online.");
            worldOnline = true;
            onlineSeenThisSession = true;
            if (lastPingTime == DateTime.MinValue) lastPingTime = DateTime.Now;
            PrometheusMetricsNet.SetWorldConnected(true);
            if (mqttManager.SubscriptionCount == 0)
            {
                Console.WriteLine("World is online with no subscriptions registered yet - its consumers subscribe within seconds.");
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
            ClearWorldState();
        }
        // Drops the bridge's view of the world session, its subscriptions included. The key gets a new
        // session part, so a world that is still online re-subscribes on the next PONG.
        void ClearWorldState()
        {
            worldOnline = false;
            onlineSeenThisSession = false;
            lastPingTime = DateTime.MinValue;
            PrometheusMetricsNet.SetWorldConnected(false);
            keyboardManager.Reset();
            mqttManager.Reset();
            firstPingReceived = false;
            staleWorldChecked = false;
            withholdPongsUntil = DateTime.MinValue;
            oldConnectionKey = connectionKey;
            oldKeyExpiryTime = DateTime.Now + keyGracePeriod;
            keySession = NewKeySession();
            GenerateConnectionKey();
        }
        void Ping()
        {
            // PING messages are sent from Udon to signal that the logic is still running.
            lastPingTime = DateTime.Now;
            PrometheusMetricsNet.RecordWorldPing();

            if (!worldOnline && onlineSeenThisSession)
            {
                // Pings resumed after a ping-timeout without a fresh handshake — same
                // world session (no RESET/ONLINE), so restore the connected state.
                Console.WriteLine("PING resumed from world — marking world connected again.");
                worldOnline = true;
                PrometheusMetricsNet.SetWorldConnected(true);
            }

            if (DateTime.Now < withholdPongsUntil)
                return;

            if (!firstPingReceived)
            {
                Console.WriteLine("First PING received from World. Sending PONG, we should be online soon.");
                firstPingReceived = true;
            }
            else if (!onlineSeenThisSession && !staleWorldChecked)
            {
                // A world that was offline logs ONLINE on the first PONG, and a 2.5.1+ world logs it when the
                // key's session part changes. Neither happened: the world is online with the previous bridge
                // session's subscriptions, which this session does not have.
                staleWorldChecked = true;
                withholdPongsUntil = DateTime.Now.AddSeconds(STALE_WORLD_PONG_PAUSE_SECONDS);
                Console.WriteLine($"[WARN] The world stayed online across the bridge restart without re-subscribing (UdonMQTT before 2.5.1). Withholding PONGs for {STALE_WORLD_PONG_PAUSE_SECONDS} s so it reconnects and subscribes again.");
                return;
            }
            keyboardManager.SendPingResponse(connectionKey);
        }
    }
}
