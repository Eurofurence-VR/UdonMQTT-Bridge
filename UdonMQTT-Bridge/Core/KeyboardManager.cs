using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UdonMQTT
{
    internal class KeyboardManager
    {
        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        
        [DllImport("user32.dll", SetLastError = true)]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr hWnd);


        const uint WM_CHAR = 0x0102; // Sends a character input
        const string VRCHAT_WINDOW_TITLE = "VRChat";

        public const int MAX_ACTIVE_CONNECTIONS = 256;
        public const int MAX_USABLE_CONNECTIONS = 255;
        public const int HELPER_CONNECTION_ID = 255;

        private int connectionIndex = 0;
        public static int intervalMs; // Delay between chunks (milliseconds)
        public static int chunkSize; // Number of characters to send in each chunk
        private volatile bool windowFound = false;
        private uint windowPid = 0;
        public static bool debugMode;

        // ---- Safety throttles ----
        private static int maxCharsPerSecond;
        private static int minNewlineIntervalMs;
        private static int maxBurstChars;

        private static readonly object _rateLock = new object();
        private static readonly Stopwatch _clock = Stopwatch.StartNew();

        private static double _charTokens;
        private static long _lastRefillMs = 0;
        private static long _nextNewlineAllowedMs = 0;

        private static void WaitForChars(int count)
        {
            while (true)
            {
                int sleepMs;
                lock (_rateLock)
                {
                    long now = _clock.ElapsedMilliseconds;
                    if (_lastRefillMs == 0) _lastRefillMs = now;

                    long elapsed = now - _lastRefillMs;
                    if (elapsed > 0)
                    {
                        _charTokens = Math.Min(
                            _charTokens + elapsed * (maxCharsPerSecond / 1000.0),
                            maxBurstChars
                        );
                        _lastRefillMs = now;
                    }

                    if (_charTokens >= count)
                    {
                        _charTokens -= count;
                        return;
                    }

                    sleepMs = (int)Math.Ceiling((count - _charTokens) * 1000.0 / maxCharsPerSecond);
                }

                Thread.Sleep(Math.Clamp(sleepMs, 1, 200));
            }
        }

        private static void WaitForNewlineSlot()
        {
            while (true)
            {
                int sleepMs;
                lock (_rateLock)
                {
                    long now = _clock.ElapsedMilliseconds;
                    if (now >= _nextNewlineAllowedMs)
                    {
                        _nextNewlineAllowedMs = now + minNewlineIntervalMs;
                        return;
                    }
                    sleepMs = (int)(_nextNewlineAllowedMs - now);
                }

                Thread.Sleep(Math.Clamp(sleepMs, 1, 200));
            }
        }

        public bool WindowFound
        {
            get { return windowFound; }
        }
        public uint WindowPid
        {
            get { return windowPid; }
        }
        class ConnectionResponse
        {
            public int connectionID;
            public string mqttString;
        }
        ConcurrentQueue<ConnectionResponse>[] messageBuffer = new ConcurrentQueue<ConnectionResponse>[MAX_ACTIVE_CONNECTIONS];

        public KeyboardManager(Config _config)
        {
            intervalMs = _config.ChunkIntervalMS;
            chunkSize = _config.ChunkSize;
            debugMode = _config.DebugMode;
            maxCharsPerSecond = _config.MaxCharsPerSecond;
            minNewlineIntervalMs = _config.MinNewlineIntervalMs;
            maxBurstChars = _config.MaxBurstChars;
            _charTokens = maxCharsPerSecond; // start "full"

            if (debugMode) Console.WriteLine($"[DEBUG] KeyboardManager initialized with intervalMs={intervalMs}, chunkSize={chunkSize}, maxCharsPerSecond={maxCharsPerSecond}, minNewlineIntervalMs={minNewlineIntervalMs}, maxBurstChars={maxBurstChars}");

            for (int i = 0; i < MAX_ACTIVE_CONNECTIONS; i++)
            {
                messageBuffer[i] = new ConcurrentQueue<ConnectionResponse>();
            }
        }

        public static void SendString(IntPtr hWnd, string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            // Avoid accidental embedded newlines causing multiple "submits"
            text = text.Replace("\r", "").Replace("\n", "");

            int totalLength = text.Length;

            for (int i = 0; i < totalLength; i += chunkSize)
            {
                string chunk = text.Substring(i, Math.Min(chunkSize, totalLength - i));
                if (debugMode) Console.WriteLine($"[DEBUG] Sending chunk len={chunk.Length}");

                // Rate-limit this chunk as a unit
                WaitForChars(chunk.Length);

                foreach (char c in chunk)
                    PostMessage(hWnd, WM_CHAR, (IntPtr)c, IntPtr.Zero);

                // Small pause to avoid building a huge PostMessage backlog
                Thread.Sleep(intervalMs);
            }

            // Debounce "submit"
            WaitForNewlineSlot();
            WaitForChars(1);
            PostMessage(hWnd, WM_CHAR, (IntPtr)'\n', IntPtr.Zero);
        }

        public void AddMessageToBuffer(int connectionID, string message)
        {
            if (connectionID < 0 || connectionID >= MAX_ACTIVE_CONNECTIONS)
            {
                Console.WriteLine($"Error: connectionID {connectionID} out of range.");
                return;
            }
            // Add a response to the queue for the specified connection
            ConnectionResponse cr = new ConnectionResponse();
            cr.mqttString = message;
            cr.connectionID = connectionID;
            messageBuffer[connectionID].Enqueue(cr);
        }
        public Task SendConnectionKey(string connectionKey)
        {
            var jsonData = new
            {
                T = "k",
                d = connectionKey
            };

            string jsonString = JsonSerializer.Serialize(jsonData);
            AddMessageToBuffer(255, jsonString);
            return Task.CompletedTask;
        }
        public Task SendMQTTData(int connectionID, byte[] mqttData)
        {
            string mqttDataString = UnicodeEncoding.UTF8.GetString(mqttData);
            var jsonData = new
            {
                T = "m",
                i = connectionID,
                d = mqttDataString
            };

            string jsonString = JsonSerializer.Serialize(jsonData);
            AddMessageToBuffer(connectionID, jsonString);
            return Task.CompletedTask;
        }

        public Task SendMQTTSubscribe(int connectionID, string topic)
        {
            var jsonData = new
            {
                T = "s",
                i = connectionID,
                d = topic
            };
            string jsonString = JsonSerializer.Serialize(jsonData);
            AddMessageToBuffer(connectionID, jsonString);
            return Task.CompletedTask;
        }

        public Task SendMQTTResubscribe(int connectionID, string topic)
        {
            var jsonData = new
            {
                T = "r",
                i = connectionID,
                d = topic
            };
            string jsonString = JsonSerializer.Serialize(jsonData);
            AddMessageToBuffer(connectionID, jsonString);
            return Task.CompletedTask;
        }

        public Task SendMQTTUnsubscribe(int connectionID)
        {
            var jsonData = new
            {
                T = "u",
                i = connectionID
            };
            string jsonString = JsonSerializer.Serialize(jsonData);
            AddMessageToBuffer(connectionID, jsonString);
            return Task.CompletedTask;
        }
        public void ClearQueuedResponses(int connectionID)
        {
            while (messageBuffer[connectionID].TryDequeue(out _)) ;
        }
        public void InvalidateWindow()
        {
            windowFound = false;
            windowPid = 0;
        }
        public void Reset()
        {
            for (int i = 0; i < MAX_ACTIVE_CONNECTIONS; i++)
            {
                messageBuffer[i] = new ConcurrentQueue<ConnectionResponse>();
            }
        }

        public async void SendPingResponse(string connectionKey)
        {
            await SendConnectionKey(connectionKey);
        }

        public void Run(CancellationToken cts)
        {
            IntPtr hWnd = IntPtr.Zero;
            Console.WriteLine("Starting Keyboard Manager.");

            while (true)
            {
                if (cts.IsCancellationRequested)
                {
                    Console.WriteLine("Stopping Keyboard Manager.");
                    break;
                }
                if (!IsWindow(hWnd) || !windowFound)
                {
                    if (!IsWindow(hWnd) && windowFound)
                    {
                        if (debugMode) Console.WriteLine("[DEBUG] VRChat window lost, retrying.");
                        windowFound = false;
                        windowPid = 0;
                        PrometheusMetricsNet.SetWindowFound(false);
                        PrometheusMetricsNet.SetVrchatStarted(false);
                        PrometheusMetricsNet.IncrementError();

                    }

                    // Try to find the VRChat window
                    hWnd = FindWindow(null, VRCHAT_WINDOW_TITLE);

                    if (IsWindow(hWnd))
                    {
                        GetWindowThreadProcessId(hWnd, out uint pid);

                        // Verify the window actually belongs to VRChat.exe, not some other window with the same title
                        bool isVRChat = false;
                        try { isVRChat = Process.GetProcessById((int)pid).ProcessName.Equals("VRChat", StringComparison.OrdinalIgnoreCase); }
                        catch { }

                        if (!isVRChat)
                        {
                            if (debugMode) Console.WriteLine($"[DEBUG] Window titled '{VRCHAT_WINDOW_TITLE}' found but PID={pid} is not VRChat.exe, skipping.");
                            Thread.Sleep(1000);
                            continue;
                        }

                        windowPid = pid;
                        if (debugMode) Console.WriteLine($"[DEBUG] VRChat window found! PID={pid}");
                        windowFound = true;
                        PrometheusMetricsNet.SetWindowFound(true);
                        PrometheusMetricsNet.SetVrchatStarted(true);
                    }
                    else
                    {
                        Thread.Sleep(1000);
                        continue;
                    }
                }

                string messageToSend = null;
                if (messageBuffer[HELPER_CONNECTION_ID].Count > 0)
                {
                    // Always prioritize helper messages
                    if (messageBuffer[HELPER_CONNECTION_ID].TryDequeue(out ConnectionResponse cr))
                        messageToSend = Convert.ToBase64String(Encoding.UTF8.GetBytes(cr.mqttString));
                }
                else if (messageBuffer.Take(MAX_USABLE_CONNECTIONS).Sum(queue => queue?.Count ?? 0) > 0)
                {
                    // Round robin the rest of the responses
                    int attempts = 0;
                    do
                    {
                        connectionIndex++;
                        if (connectionIndex >= MAX_USABLE_CONNECTIONS)
                            connectionIndex = 0;
                        attempts++;
                    }
                    while (messageBuffer[connectionIndex].Count == 0 && attempts < MAX_USABLE_CONNECTIONS);

                    if (messageBuffer[connectionIndex].TryDequeue(out ConnectionResponse cr))
                    {
                        if (debugMode)
                        {
                            Console.WriteLine($"[DEBUG] Dequeued message for connection ID {cr.connectionID}");
                            Console.WriteLine($"[DEBUG] Message content: {cr.mqttString}");
                            Console.WriteLine($"[DEBUG] Message length: {cr.mqttString.Length}");
                        }
                        messageToSend = Convert.ToBase64String(Encoding.UTF8.GetBytes(cr.mqttString));
                    }
                }

                if (!string.IsNullOrEmpty(messageToSend))
                {
                    SendString(hWnd, messageToSend);
                    PrometheusMetricsNet.IncrementKeyboardStringsSent();
                    if (debugMode) Console.WriteLine("[DEBUG] Message sent!");
                } 
                else
                {
                    // No messages to send, just wait a bit
                    Thread.Sleep(intervalMs);
                }
            }
        }
    }
}
