using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        const int ERROR_NOT_ENOUGH_QUOTA = 1816; // Win32 posted-message quota (10k/queue)

        [DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr hWnd);


        const uint WM_CHAR = 0x0102; // Sends a character input
        const string VRCHAT_WINDOW_TITLE = "VRChat";

        // Line delimiter typed after each base64 line. A plain printable ASCII char
        // outside the base64 alphabet — deliberately NOT '\n': Enter is the one key
        // that could submit VRChat UI (chatbox) if a text field ever has focus, and
        // the historic MinNewlineIntervalMs safety margin existed only to keep Enter
        // presses rare. With '|' no Enter is ever posted and the line interval is a
        // pure pacing knob. The world accepts '|', '\n' and '\r' as terminators.
        const char LINE_DELIMITER = '|';

        public const int MAX_ACTIVE_CONNECTIONS = 256;
        public const int MAX_USABLE_CONNECTIONS = 255;
        public const int HELPER_CONNECTION_ID = 255;

        private int connectionIndex = 0; // round-robin pointer; persists across lines, advances to the last-taken queue
        public static int intervalMs; // Delay between chunks (milliseconds)
        public static int chunkSize; // Number of characters to send in each chunk
        private volatile bool windowFound = false;
        private uint windowPid = 0;
        public static bool debugMode;

        // ---- TB2 batching knobs ----
        private static int maxBatchContainerBytes;
        private static int maxRecordsPerLine;
        private static int maxRecordsPerConnectionPerLine;
        private static int maxMessageSizeBytes;
        private static int perConnectionMinIntervalMs;

        // Per-connection pacing: with fast line intervals the per-line record cap no
        // longer bounds a single connection's dispatch rate, but consumer-side
        // NetworkCalling relays still do (TTT ReceiveGameState: 3/s). A connection is
        // only served again after this interval — 2 records per 700 ms ≈ 2.86/s keeps
        // the exact guarantee the old 800 ms Enter slot provided implicitly.
        private readonly long[] _lastServedMs = new long[MAX_USABLE_CONNECTIONS];

        // ---- Safety throttles ----
        private static int maxCharsPerSecond;
        private static int minNewlineIntervalMs;
        private static int maxBurstChars;

        private static readonly object _rateLock = new object();
        private static readonly Stopwatch _clock = Stopwatch.StartNew();

        private static double _charTokens;
        private static long _lastRefillMs = 0;
        private static long _nextNewlineAllowedMs = 0;

        // ---- Torn-line guards ----
        private int _resetGeneration;              // incremented by Reset(); a batch assembled across a reset is discarded
        private volatile bool _needResidueFlush = true; // post a bare '\n' before the first line after startup / window (re)acquire / reset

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

        // Waits until the Enter cooldown window has passed. Does NOT reserve the slot:
        // the timestamp is stamped at the actual '\n' post (StampNewline), so consecutive
        // Enter presses into VRChat are always >= minNewlineIntervalMs apart even though
        // the wait sits BEFORE batch assembly (the full window feeds the batch).
        private static void WaitForNewlineSlot()
        {
            while (true)
            {
                int sleepMs;
                lock (_rateLock)
                {
                    long now = _clock.ElapsedMilliseconds;
                    if (now >= _nextNewlineAllowedMs)
                        return;
                    sleepMs = (int)(_nextNewlineAllowedMs - now);
                }

                Thread.Sleep(Math.Clamp(sleepMs, 1, 200));
            }
        }

        private static void StampNewline()
        {
            lock (_rateLock)
            {
                _nextNewlineAllowedMs = _clock.ElapsedMilliseconds + minNewlineIntervalMs;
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
        internal class ConnectionResponse
        {
            public int connectionID;
            public string record;      // framed TB2 record, ready to concatenate
            public int utf8ByteLen;    // UTF-8 byte count of the framed record (budget unit)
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
            maxBatchContainerBytes = _config.MaxBatchContainerBytes;
            maxRecordsPerLine = _config.MaxRecordsPerLine;
            maxRecordsPerConnectionPerLine = _config.MaxRecordsPerConnectionPerLine;
            maxMessageSizeBytes = _config.MaxMessageSizeBytes;
            perConnectionMinIntervalMs = _config.PerConnectionMinIntervalMs;
            lock (_rateLock)
            {
                _charTokens = maxCharsPerSecond; // start "full"
            }

            // The world's PONG_TIMEOUT_SECONDS is 15 and derived from the DEFAULT throttles.
            // Warn when the worst legal line (solo max-size record) occupies the channel long
            // enough to eat the margin — lowering MaxCharsPerSecond or raising
            // MaxMessageSizeBytes past the defaults breaks pong deterministically.
            double worstLineSeconds =
                (maxMessageSizeBytes + 11) * 4.0 / 3.0 / maxCharsPerSecond
                + minNewlineIntervalMs / 1000.0;
            if (worstLineSeconds > 12.0)
                Console.WriteLine($"[WARN] Worst-case line occupancy ~{worstLineSeconds:F1}s approaches the world's 15s pong timeout — check MaxCharsPerSecond / MaxMessageSizeBytes.");

            if (debugMode) Console.WriteLine($"[DEBUG] KeyboardManager initialized with intervalMs={intervalMs}, chunkSize={chunkSize}, maxCharsPerSecond={maxCharsPerSecond}, minNewlineIntervalMs={minNewlineIntervalMs}, maxBurstChars={maxBurstChars}, maxBatchContainerBytes={maxBatchContainerBytes}, maxRecordsPerLine={maxRecordsPerLine}, maxRecordsPerConnectionPerLine={maxRecordsPerConnectionPerLine}");

            for (int i = 0; i < MAX_ACTIVE_CONNECTIONS; i++)
            {
                messageBuffer[i] = new ConcurrentQueue<ConnectionResponse>();
            }
            for (int i = 0; i < MAX_USABLE_CONNECTIONS; i++)
            {
                // "Never served" — 0 would read as served-at-process-start and put every
                // fresh connection on cooldown until the app outlives the interval.
                _lastServedMs[i] = -1_000_000_000;
            }

            // Queue-depth telemetry: metrics/GUI pull pending record counts on demand.
            // Re-registering on bridge restart replaces the previous instance's provider.
            PrometheusMetricsNet.SetQueueDepthProvider(GetQueueDepths);
        }

        /// <summary>Pending record count per connection (only non-empty queues).</summary>
        public System.Collections.Generic.Dictionary<int, int> GetQueueDepths()
        {
            var depths = new System.Collections.Generic.Dictionary<int, int>();
            var buffers = messageBuffer; // Reset() swaps queue instances, not the array — but read once anyway
            for (int i = 0; i < MAX_ACTIVE_CONNECTIONS; i++)
            {
                int count = buffers[i]?.Count ?? 0;
                if (count > 0) depths[i] = count;
            }
            return depths;
        }

        // ── TB2 record framing (len = UTF-16 code units, matching the world parser
        //    and the editor driver's framing helpers — keep all three in sync) ──────
        public static string FrameData(int connectionId, string payload) =>
            "m" + connectionId + "," + payload.Length + ":" + payload + ";";

        public static string FrameKey(string key) =>
            "k" + key.Length + ":" + key + ";";

        public static string FrameAck(char tag, int connectionId) =>
            tag.ToString() + connectionId + ";";

        private void Enqueue(int connectionID, string record)
        {
            ConnectionResponse cr = new ConnectionResponse();
            cr.connectionID = connectionID;
            cr.record = record;
            cr.utf8ByteLen = Encoding.UTF8.GetByteCount(record);
            messageBuffer[connectionID].Enqueue(cr);
        }

        public Task SendConnectionKey(string connectionKey)
        {
            // World gates klen at 1..256 (1-3 digits); an empty key would frame "k0:;"
            // and kill the whole helper line, including queued pongs.
            if (string.IsNullOrEmpty(connectionKey) || connectionKey.Length > 256)
            {
                Console.WriteLine($"Error: connection key length {connectionKey?.Length ?? 0} outside 1..256.");
                PrometheusMetricsNet.IncrementError();
                return Task.CompletedTask;
            }
            Enqueue(HELPER_CONNECTION_ID, FrameKey(connectionKey));
            return Task.CompletedTask;
        }

        public Task SendMQTTData(int connectionID, byte[] mqttData)
        {
            if (connectionID < 0 || connectionID >= MAX_USABLE_CONNECTIONS)
            {
                // 255 is the helper/key slot and never carries data records
                Console.WriteLine($"Error: connectionID {connectionID} out of range for data.");
                PrometheusMetricsNet.IncrementError();
                return Task.CompletedTask;
            }

            string payload = Encoding.UTF8.GetString(mqttData);

            // Re-check the byte size AFTER the UTF-8 round trip: invalid input bytes decode
            // to U+FFFD (3 bytes re-encoded), so a bridge-accepted binary payload can inflate
            // past the limit and would produce a line the world's length gate silently drops.
            if (Encoding.UTF8.GetByteCount(payload) > maxMessageSizeBytes)
            {
                Console.WriteLine($"[WARN] Dropping message for connectionID {connectionID}: payload exceeds {maxMessageSizeBytes} bytes after UTF-8 round trip.");
                PrometheusMetricsNet.IncrementMessagesDroppedOversized();
                return Task.CompletedTask;
            }

            Enqueue(connectionID, FrameData(connectionID, payload));
            return Task.CompletedTask;
        }

        public Task SendMQTTSubscribe(int connectionID, string topic)
        {
            if (connectionID >= 0 && connectionID < MAX_USABLE_CONNECTIONS)
                Enqueue(connectionID, FrameAck('s', connectionID)); // topic is not part of the TB2 ack
            else
            {
                Console.WriteLine($"Error: connectionID {connectionID} out of range for subscribe ack.");
                PrometheusMetricsNet.IncrementError();
            }
            return Task.CompletedTask;
        }

        public Task SendMQTTResubscribe(int connectionID, string topic)
        {
            if (connectionID >= 0 && connectionID < MAX_USABLE_CONNECTIONS)
                Enqueue(connectionID, FrameAck('r', connectionID));
            else
            {
                Console.WriteLine($"Error: connectionID {connectionID} out of range for resubscribe ack.");
                PrometheusMetricsNet.IncrementError();
            }
            return Task.CompletedTask;
        }

        public Task SendMQTTUnsubscribe(int connectionID)
        {
            if (connectionID >= 0 && connectionID < MAX_USABLE_CONNECTIONS)
                Enqueue(connectionID, FrameAck('u', connectionID));
            else
            {
                Console.WriteLine($"Error: connectionID {connectionID} out of range for unsubscribe ack.");
                PrometheusMetricsNet.IncrementError();
            }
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
            // Generation first: a data batch assembled across this point is discarded
            // before typing (Run re-checks after the slot wait, so the exposed window is
            // the µs-scale assembly, not the 800 ms slot). A reset mid-TypeLine still
            // types a COMPLETE stale-session line — the world will dispatch it into the
            // new session (QoS-0 blast radius <= one line); only assembly is guarded.
            Interlocked.Increment(ref _resetGeneration);
            for (int i = 0; i < MAX_ACTIVE_CONNECTIONS; i++)
            {
                messageBuffer[i] = new ConcurrentQueue<ConnectionResponse>();
            }
            _needResidueFlush = true;
        }

        public async void SendPingResponse(string connectionKey)
        {
            await SendConnectionKey(connectionKey);
        }

        // ── Batch assembly ─────────────────────────────────────────────────────────

        /// <summary>Drains all queued helper (key/pong) records into one dedicated line.
        /// Key records never share a line with data: records dispatch at the '\n', so a
        /// key at the head of a long batch would wait out the whole line's typing time —
        /// and pong is the one message with a hard deadline.</summary>
        internal string BuildHelperLine(out int recordCount)
        {
            var sb = new StringBuilder();
            int records = 0;
            int totalBytes = 0;
            while (records < maxRecordsPerLine && messageBuffer[HELPER_CONNECTION_ID].TryPeek(out var head))
            {
                // Same budget as data lines (first record unconditional) — keys are tiny
                // today, but nothing should be able to build a line past the world gates.
                if (records > 0 && totalBytes + head.utf8ByteLen > maxBatchContainerBytes) break;
                if (!messageBuffer[HELPER_CONNECTION_ID].TryDequeue(out head)) break;
                sb.Append(head.record);
                totalBytes += head.utf8ByteLen;
                records++;
            }
            recordCount = records;
            return records > 0 ? sb.ToString() : null;
        }

        /// <summary>
        /// Fills one data line from the connection queues.
        /// Drain rules (normative, mirrors the TB2 design):
        ///  - Round-robin passes over queues 0..254 starting after the persistent pointer;
        ///    one head per non-empty queue per pass; per-connection FIFO absolute.
        ///  - Budget: maxBatchContainerBytes of framed-record UTF-8. A head that does not
        ///    fit contributes nothing more this line.
        ///  - Anti-starvation: the FIRST record of a line is taken unconditionally — an
        ///    oversized head ships as a solo line. The pointer advances to the
        ///    FIRST-taken queue (not the last-taken: that is a fixed point that can
        ///    starve a near-budget head sandwiched between chatty queues), so the
        ///    unconditional first take rotates through every non-empty queue.
        ///  - Caps: maxRecordsPerConnectionPerLine per connection (NetworkCalling relay
        ///    alignment), maxRecordsPerLine total. Close when nothing fits or queues are
        ///    empty — never time-based.
        /// </summary>
        internal string BuildDataBatchLine(out int recordCount)
        {
            var sb = new StringBuilder();
            int totalBytes = 0;
            int records = 0;
            int firstTaken = -1;
            var perConn = new byte[MAX_USABLE_CONNECTIONS];
            int scanBase = connectionIndex; // fixed for the whole line so passes enumerate cleanly

            bool progress = true;
            while (progress && records < maxRecordsPerLine)
            {
                progress = false;
                for (int step = 1; step <= MAX_USABLE_CONNECTIONS && records < maxRecordsPerLine; step++)
                {
                    int idx = (scanBase + step) % MAX_USABLE_CONNECTIONS;
                    if (perConn[idx] >= maxRecordsPerConnectionPerLine) continue;
                    // Per-connection pacing: not served again until the interval elapsed
                    // (applies to the unconditional first take too — the cooldown always
                    // expires, so anti-starvation is unaffected).
                    if (perConn[idx] == 0 && _clock.ElapsedMilliseconds - _lastServedMs[idx] < perConnectionMinIntervalMs) continue;
                    if (!messageBuffer[idx].TryPeek(out var head)) continue;

                    if (records == 0)
                    {
                        // Unconditional first take (anti-starvation / oversized-solo path)
                        if (messageBuffer[idx].TryDequeue(out head))
                        {
                            sb.Append(head.record);
                            totalBytes += head.utf8ByteLen;
                            records++;
                            perConn[idx]++;
                            _lastServedMs[idx] = _clock.ElapsedMilliseconds;
                            firstTaken = idx;
                            progress = true;
                            if (totalBytes > maxBatchContainerBytes)
                            {
                                // Oversized head ships solo
                                connectionIndex = firstTaken;
                                recordCount = records;
                                return sb.ToString();
                            }
                        }
                    }
                    else if (totalBytes + head.utf8ByteLen <= maxBatchContainerBytes)
                    {
                        if (messageBuffer[idx].TryDequeue(out head))
                        {
                            sb.Append(head.record);
                            totalBytes += head.utf8ByteLen;
                            records++;
                            perConn[idx]++;
                            _lastServedMs[idx] = _clock.ElapsedMilliseconds;
                            progress = true;
                        }
                    }
                }
            }

            if (firstTaken >= 0) connectionIndex = firstTaken;
            recordCount = records;
            return records > 0 ? sb.ToString() : null;
        }

        // ── Typing ─────────────────────────────────────────────────────────────────

        private bool PostChar(IntPtr hWnd, char c)
        {
            if (PostMessage(hWnd, WM_CHAR, (IntPtr)c, IntPtr.Zero)) return true;
            int error = Marshal.GetLastWin32Error();
            if (error == ERROR_NOT_ENOUGH_QUOTA)
            {
                // Win32 posted-message quota (10k/queue) exhausted — the char is gone.
                PrometheusMetricsNet.IncrementKeyboardCharsDroppedQuota();
            }
            else
            {
                // Window died mid-line (or other failure) — not a quota event; the
                // window-acquire loop handles recovery.
                PrometheusMetricsNet.IncrementError();
            }
            return false;
        }

        /// <summary>Types one base64 line + terminating '\n'. The Enter cooldown is
        /// stamped at the actual '\n' post. Returns false if the Win32 message quota
        /// dropped a char — the line is aborted and a residue '\n' re-frames later.</summary>
        private bool TypeLine(IntPtr hWnd, string b64Line, CancellationToken cts)
        {
            // The line is pure base64 — no '\r'/'\n' can occur, no stripping needed.
            int totalLength = b64Line.Length;

            for (int i = 0; i < totalLength; i += chunkSize)
            {
                // Observe cancellation mid-line: a solo 4 KB record types for >10 s and
                // the service's Stop() joins with a timeout — exiting between chunks
                // keeps stop fast and prevents two Run threads posting '\n' concurrently
                // (the slot wait no longer reserves, so spacing assumes ONE poster).
                if (cts.IsCancellationRequested)
                {
                    _needResidueFlush = true;
                    return false;
                }

                int len = Math.Min(chunkSize, totalLength - i);
                if (debugMode) Console.WriteLine($"[DEBUG] Sending chunk len={len}");

                // Rate-limit this chunk as a unit
                WaitForChars(len);

                for (int j = 0; j < len; j++)
                {
                    if (!PostChar(hWnd, b64Line[i + j]))
                    {
                        Console.WriteLine("[WARN] PostMessage quota exhausted mid-line; aborting line.");
                        _needResidueFlush = true;
                        return false;
                    }
                }

                // Small pause to avoid building a huge PostMessage backlog
                Thread.Sleep(intervalMs);
            }

            WaitForChars(1);
            if (!PostChar(hWnd, LINE_DELIMITER))
            {
                Console.WriteLine("[WARN] PostMessage quota exhausted at line terminator; aborting line.");
                _needResidueFlush = true;
                return false;
            }
            StampNewline();
            return true;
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
                        _needResidueFlush = true; // a half-typed line may sit in the world's accumulator
                        PrometheusMetricsNet.SetWindowFound(true);
                        PrometheusMetricsNet.SetVrchatStarted(true);
                    }
                    else
                    {
                        Thread.Sleep(1000);
                        continue;
                    }
                }

                // Residue flush: a bare '\n' clears any partial line left in the world's
                // keyboard accumulator (bridge restart, window loss, quota abort, reset).
                // The world treats an empty line as a no-op, so this is always safe.
                if (_needResidueFlush)
                {
                    // Benign check-then-act race: a Reset() setting the flag between the
                    // successful post and the clear below is wiped — safe, because while
                    // this branch runs no line is being typed, so no partial line can
                    // exist that the wiped flag was needed for.
                    WaitForNewlineSlot();
                    WaitForChars(1);
                    if (PostChar(hWnd, LINE_DELIMITER))
                    {
                        StampNewline();
                        _needResidueFlush = false;
                    }
                    else
                    {
                        Thread.Sleep(intervalMs);
                    }
                    continue;
                }

                bool helperPending = messageBuffer[HELPER_CONNECTION_ID].Count > 0;
                bool dataPending = messageBuffer.Take(MAX_USABLE_CONNECTIONS).Sum(queue => queue?.Count ?? 0) > 0;

                if (!helperPending && !dataPending)
                {
                    // No messages to send, just wait a bit
                    Thread.Sleep(intervalMs);
                    continue;
                }

                // Slot-first: the full Enter-cooldown window feeds the batch, so batching
                // never adds latency — anything arriving during the wait joins this line.
                WaitForNewlineSlot();

                // Capture the generation AFTER the slot wait: a reset landing during the
                // (up to 800 ms) wait must not condemn a batch that will be assembled
                // entirely from the NEW session's queues — that batch is typically the
                // new session's first pong.
                int gen = Volatile.Read(ref _resetGeneration);

                // Helper messages have absolute priority — re-check AFTER the slot wait
                // so a pong that arrived during it does not lose its slot.
                string container;
                int recordCount;
                if (messageBuffer[HELPER_CONNECTION_ID].Count > 0)
                {
                    container = BuildHelperLine(out recordCount);
                }
                else
                {
                    container = BuildDataBatchLine(out recordCount);
                }

                if (string.IsNullOrEmpty(container))
                    continue; // queues drained concurrently (reset/unsub race)

                if (Volatile.Read(ref _resetGeneration) != gen)
                {
                    // Reset raced batch assembly — the records belong to a dead session.
                    if (debugMode) Console.WriteLine("[DEBUG] Discarding batch assembled across a reset.");
                    continue;
                }

                if (debugMode) Console.WriteLine($"[DEBUG] Typing line: {container}");

                if (TypeLine(hWnd, Convert.ToBase64String(Encoding.UTF8.GetBytes(container)), cts))
                {
                    PrometheusMetricsNet.IncrementKeyboardStringsSent();
                    PrometheusMetricsNet.IncrementKeyboardRecordsSent(recordCount);
                    if (debugMode) Console.WriteLine("[DEBUG] Line sent!");
                }
            }
        }
    }
}
