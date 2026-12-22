using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Multimedia;

namespace UdonMQTT
{
    /// <summary>
    /// MIDI ingress: sends TB2 containers to VRChat over a virtual MIDI port (loopMIDI; VRChat started with
    /// --midi=&lt;port&gt;). The frame layout mirrors UdonMQTTMidiIngress in the UdonMQTT
    /// package:
    /// <list type="bullet">
    ///   <item>header CC: channel = 8 | SOL&lt;&lt;2 | EOL&lt;&lt;1 | len&gt;&gt;7, number = seq, value = len &amp; 127</item>
    ///   <item>data Note On / Note Off: 19 payload bits each (number, velocity, channel, Note Off = bit 18)</item>
    ///   <item>trailer CC: channel = checksum&gt;&gt;14, number = checksum &amp; 127, value = (checksum&gt;&gt;7) &amp; 127</item>
    ///   <item>query CC: channel 0, outside a frame, value = query id; the world answers MRDY &lt;last accepted seq&gt; &lt;id&gt;</item>
    /// </list>
    /// Flow control: exactly one frame is in flight and the world logs MACK or MNAK for it. A frame without an
    /// answer for QueryAfterMs gets a query. MIDI keeps the order of events, so the MRDY answer covers every
    /// frame sent before the query: a frame it reports missing is lost and is resent at once. The world writes
    /// nothing to its log while no frame is under way. VRChat's PortMidi adapter overruns its read buffer
    /// beyond 128 events per frame, so a frame holds at most 64 events: a late frame and its resend together
    /// stay within the limit.
    /// </summary>
    internal sealed class MidiIngress : IDisposable
    {
        public const int MaxEventsPerFrame = 64;
        public const int MinEventsPerFrame = 3;
        const int BitsPerEvent = 19;
        const int MaxNaksPerFrame = 3;

        // A query that stays unanswered this long is asked again (the world may sit in a long frame).
        const int MinQueryRetryMs = 2000;
        // The world pings every 10 s while its logic runs: a PING this recent means the world runs.
        const int WorldAliveMs = 15000;

        readonly string _deviceName;
        readonly int _maxPayload;
        readonly int _queryAfterMs;
        readonly int _queryRetryMs;
        readonly int _ackTimeoutMs;
        readonly bool _debug;
        readonly Stopwatch _clock = Stopwatch.StartNew();

        OutputDevice _device;
        long _nextOpenAttemptMs;

        // Looks for the port all the time: the device itself is opened with the first line only.
        const int PortCheckMs = 5000;
        readonly Timer _portCheck;
        readonly object _portLock = new object();
        bool? _portFound;
        bool _disposed;

        readonly object _sync = new object();
        readonly AutoResetEvent _feedback = new AutoResetEvent(false);
        int _ackSeq = -1;
        bool _ackPending;
        int _nakSeq = -1;
        bool _nakPending;
        int _readySeq;
        int _readyQueryId = -1;
        bool _readyPending;
        // The id of the last query sent. An answer carries its query's id, so the answer to a query that was
        // still under way when its frame got its MACK never counts for the next frame.
        int _queryId = -1;
        long _lastWorldPingMs = -1;

        int _nextSeq;
        bool _seqSynced;
        volatile bool _awaitingAck;

        // Statistics, reported every 10 s while there is traffic
        long _statFrames, _statBytes, _statLines, _statResends, _statNaks, _statQueries, _statFailures, _statRttSum, _statRttMax;
        long _statWindowStartMs;

        public MidiIngress(Config config)
        {
            _deviceName = config.MidiDeviceName;
            int events = Math.Clamp(config.MidiEventsPerFrame, MinEventsPerFrame, MaxEventsPerFrame);
            _maxPayload = MaxPayloadForEvents(events);
            _queryAfterMs = config.MidiQueryAfterMs;
            _queryRetryMs = Math.Max(MinQueryRetryMs, 2 * _queryAfterMs);
            _ackTimeoutMs = config.MidiAckTimeoutSeconds * 1000;
            _debug = config.DebugMode;
            _nextSeq = Random.Shared.Next(128);
            Console.WriteLine($"MIDI ingress on port '{_deviceName}': {events} events per frame, {_maxPayload} payload bytes.");
            _portCheck = new Timer(_ => CheckPort(), null, 0, PortCheckMs);
        }

        /// <summary>True while a sent frame waits for its acknowledgement; the log parser tails fast then.</summary>
        public bool AwaitingAck => _awaitingAck;

        /// <summary>Set by the log parser when VRChat logged an exception in its MIDI reader: a line whose frames
        /// do not get through is dropped instead of waiting for MIDI to work again.</summary>
        public bool ReaderFailed { get; set; }

        /// <summary>Called after every transmission, so the log parser switches to fast tailing at once.</summary>
        public Action FrameSent { get; set; }

        public string DeviceName => _deviceName;

        public static int MaxPayloadForEvents(int events) =>(events - 2) * BitsPerEvent / 8;

        // ── Feedback from the log parser ────────────────────────────────────────

        public void OnAck(int seq)
        {
            lock (_sync) { _ackSeq = seq; _ackPending = true; }
            _feedback.Set();
        }

        public void OnNak(int seq)
        {
            lock (_sync) { _nakSeq = seq; _nakPending = true; }
            _feedback.Set();
        }

        public void OnReady(int seq, int queryId)
        {
            lock (_sync)
            {
                _readySeq = seq;
                _readyQueryId = queryId;
                _readyPending = true;
            }
            _feedback.Set();
        }

        /// <summary>The world logged a PING: its logic runs, whatever happens to MIDI.</summary>
        public void OnWorldPing()
        {
            lock (_sync) _lastWorldPingMs = _clock.ElapsedMilliseconds;
        }

        /// <summary>The world session ended: relearn its last accepted seq before the next frame.</summary>
        public void Reset()
        {
            _seqSynced = false;
            ReaderFailed = false;
        }

        // ── Sending ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Sends one container as consecutive frames, each acknowledged before the next. Returns false when the
        /// port is unavailable, the world stops answering, a frame keeps arriving corrupt, or
        /// <paramref name="stillValid"/> turns false (session reset).
        /// </summary>
        public bool SendLine(byte[] data, CancellationToken ct, Func<bool> stillValid)
        {
            if (data.Length == 0) return true;
            if (!EnsureDevice()) return false;
            if (!_seqSynced && !SyncSeq(ct, stillValid))
            {
                _statFailures++;
                PrometheusMetricsNet.IncrementMidiFrames("failed");
                return false;
            }

            int offset = 0;
            bool first = true;
            while (offset < data.Length)
            {
                int len = Math.Min(_maxPayload, data.Length - offset);
                bool eol = offset + len >= data.Length;
                var frame = EncodeFrame(_nextSeq, first, eol, data, offset, len);
                if (!SendFrame(frame, _nextSeq, len, ct, stillValid))
                {
                    _statFailures++;
                    PrometheusMetricsNet.IncrementMidiFrames("failed");
                    return false;
                }
                _nextSeq = (_nextSeq + 1) & 127;
                offset += len;
                first = false;
            }
            _statLines++;
            ReportStats();
            return true;
        }

        // Learns the world's last accepted seq from the answer to a query, so the first frame is never mistaken
        // for a duplicate.
        bool SyncSeq(CancellationToken ct, Func<bool> stillValid)
        {
            long startMs = _clock.ElapsedMilliseconds;
            int unanswered = 0;
            while (true)
            {
                long askedMs = _clock.ElapsedMilliseconds;
                int asked = SendQuery();
                long deadline = askedMs + _queryRetryMs;
                while (true)
                {
                    if (ct.IsCancellationRequested || !stillValid()) return false;
                    lock (_sync)
                    {
                        if (_readyPending && _readyQueryId == asked)
                        {
                            _nextSeq = (_readySeq + 1) & 127;
                            _seqSynced = true;
                            _readyPending = false;
                            if (_debug) Console.WriteLine($"[DEBUG] MIDI seq synced: world last={_readySeq}, next={_nextSeq}");
                            return true;
                        }
                        _readyPending = false;
                    }
                    long left = deadline - _clock.ElapsedMilliseconds;
                    if (left <= 0) break;
                    _feedback.WaitOne((int)Math.Min(left, 250));
                }
                long now = _clock.ElapsedMilliseconds;
                if (GiveUp(++unanswered, now)) return false;
                if (now - Math.Max(startMs, WorldPingMs()) >= _ackTimeoutMs)
                {
                    Console.WriteLine($"[WARN] No answer from the world's MIDI ingress in {_ackTimeoutMs / 1000} s - dropping the line.");
                    return false;
                }
            }
        }

        bool SendFrame(List<(int status, int d1, int d2)> frame, int seq, int len, CancellationToken ct, Func<bool> stillValid)
        {
            lock (_sync) { _ackPending = false; _nakPending = false; _readyPending = false; }
            int naks = 0;
            int resends = 0;
            int unanswered = 0;
            long sentMs = _clock.ElapsedMilliseconds;
            long lastAnswerMs = sentMs;     // the last MACK/MNAK/MRDY, or the last transmission
            long queryMs = -1;              // the query waiting for its MRDY, -1 = none
            _awaitingAck = true;
            try
            {
                Transmit(frame);
                while (true)
                {
                    if (ct.IsCancellationRequested || !stillValid()) return false;
                    _feedback.WaitOne(100);

                    bool ack = false, nak = false, ready = false;
                    int readySeq = 0;
                    lock (_sync)
                    {
                        if (_ackPending) { ack = _ackSeq == seq; _ackPending = false; }
                        if (_nakPending) { nak = _nakSeq == seq; _nakPending = false; }
                        if (_readyPending)
                        {
                            // only the answer to this frame's own query: an older query's answer was taken before the frame
                            ready = queryMs >= 0 && _readyQueryId == _queryId;
                            readySeq = _readySeq;
                            _readyPending = false;
                        }
                    }
                    long now = _clock.ElapsedMilliseconds;

                    if (ack || (ready && readySeq == seq))
                    {
                        long rtt = now - sentMs;
                        _statFrames++;
                        PrometheusMetricsNet.IncrementMidiFrames("acked");
                        _statBytes += len;
                        _statRttSum += rtt;
                        if (rtt > _statRttMax) _statRttMax = rtt;
                        return true;
                    }
                    if (nak)
                    {
                        _statNaks++;
                        PrometheusMetricsNet.IncrementMidiFrames("nak");
                        if (++naks > MaxNaksPerFrame)
                        {
                            Console.WriteLine($"[WARN] MIDI frame {seq} rejected {naks} times - dropping the line.");
                            return false;
                        }
                        Transmit(frame);
                        sentMs = lastAnswerMs = now;
                        queryMs = -1;
                        unanswered = 0;
                        continue;
                    }
                    if (ready)
                    {
                        // the answer to a query: everything sent before it has been read, the frame is lost
                        lastAnswerMs = now;
                        queryMs = -1;
                        unanswered = 0;
                        _statResends++;
                        PrometheusMetricsNet.IncrementMidiFrames("resent");
                        if (_debug) Console.WriteLine($"[DEBUG] MIDI frame {seq} lost (world last={readySeq}) - resending.");
                        if (ReaderFailed && ++resends > 1) return false;
                        Transmit(frame);
                        sentMs = now;
                        continue;
                    }
                    if ((queryMs < 0 && now - lastAnswerMs >= _queryAfterMs) || (queryMs >= 0 && now - queryMs >= _queryRetryMs))
                    {
                        if (queryMs >= 0 && GiveUp(++unanswered, now)) return false;
                        SendQuery();
                        queryMs = now;
                    }
                    if (now - Math.Max(lastAnswerMs, WorldPingMs()) >= _ackTimeoutMs)
                    {
                        Console.WriteLine($"[WARN] No MIDI acknowledgement for frame {seq} in {_ackTimeoutMs / 1000} s - dropping the line.");
                        _seqSynced = false;
                        return false;
                    }
                }
            }
            finally
            {
                _awaitingAck = false;
            }
        }

        // A query went unanswered. While the world keeps pinging, MIDI does not reach VRChat: warn once, and give
        // up only after a VRChat MIDI read error; otherwise the line waits until MIDI works again.
        bool GiveUp(int unanswered, long now)
        {
            if (now - WorldPingMs() >= WorldAliveMs) return false;
            if (unanswered == 3)
                Console.WriteLine($"[WARN] The world runs but does not answer over MIDI - is the MIDI port muted (loopMIDI feedback detection) or VRChat started without --midi={_deviceName}? The line waits until MIDI works again.");
            return ReaderFailed;
        }

        long WorldPingMs()
        {
            lock (_sync) return _lastWorldPingMs;
        }

        int SendQuery()
        {
            _queryId = (_queryId + 1) & 127;
            _statQueries++;
            Transmit(new List<(int status, int d1, int d2)> { (0xB0, 0, _queryId) });
            return _queryId;
        }

        void Transmit(List<(int status, int d1, int d2)> frame)
        {
            foreach (var (status, d1, d2) in frame)
            {
                var channel = (FourBitNumber)(status & 0x0F);
                MidiEvent e = (status & 0xF0) switch
                {
                    0x90 => new NoteOnEvent((SevenBitNumber)d1, (SevenBitNumber)d2) { Channel = channel },
                    0x80 => new NoteOffEvent((SevenBitNumber)d1, (SevenBitNumber)d2) { Channel = channel },
                    _ => new ControlChangeEvent((SevenBitNumber)d1, (SevenBitNumber)d2) { Channel = channel },
                };
                _device.SendEvent(e);
            }
            FrameSent?.Invoke();
        }

        void CheckPort()
        {
            bool found = PortExists(_deviceName);
            lock (_portLock)
            {
                if (_disposed || found == _portFound) return;
                _portFound = found;
                PrometheusMetricsNet.SetMidiPortFound(found);
                Console.WriteLine(found ? $"MIDI port '{_deviceName}' found." : $"[WARN] MIDI port '{_deviceName}' not found.");
            }
        }

        /// <summary>Whether this machine has a MIDI output with exactly this name.</summary>
        internal static bool PortExists(string name)
        {
            try
            {
                bool found = false;
                foreach (var device in OutputDevice.GetAll())
                {
                    found |= device.Name == name;
                    device.Dispose();
                }
                return found;
            }
            catch
            {
                return false; // no MIDI subsystem
            }
        }

        bool EnsureDevice()
        {
            if (_device != null) return true;
            long now = _clock.ElapsedMilliseconds;
            if (now < _nextOpenAttemptMs) return false;
            try
            {
                _device = OutputDevice.GetByName(_deviceName);
                _device.PrepareForEventsSending();
                Console.WriteLine($"MIDI output '{_deviceName}' opened.");
                return true;
            }
            catch (Exception ex)
            {
                _device?.Dispose();
                _device = null;
                _nextOpenAttemptMs = now + 5000;
                Console.WriteLine($"[ERROR] Cannot open MIDI output '{_deviceName}': {ex.Message}");
                PrometheusMetricsNet.IncrementError();
                return false;
            }
        }

        // ── Encoding ────────────────────────────────────────────────────────────

        /// <summary>Encodes one frame as (status, data1, data2) messages: header, ceil(len*8/19) data events, trailer.</summary>
        internal static List<(int status, int d1, int d2)> EncodeFrame(int seq, bool sol, bool eol, byte[] data, int offset, int len)
        {
            if (len < 0 || len > 255) throw new ArgumentOutOfRangeException(nameof(len));
            var events = new List<(int, int, int)>(2 + (len * 8 + BitsPerEvent - 1) / BitsPerEvent);
            int flags = (sol ? 2 : 0) | (eol ? 1 : 0);
            events.Add((0xB0 | 8 | (flags << 1) | ((len >> 7) & 1), seq & 127, len & 127));

            ulong acc = 0;
            int accBits = 0;
            for (int i = 0; i < len; i++)
            {
                acc |= (ulong)data[offset + i] << accBits;
                accBits += 8;
                if (accBits >= BitsPerEvent)
                {
                    events.Add(DataEvent((int)(acc & 0x7FFFF)));
                    acc >>= BitsPerEvent;
                    accBits -= BitsPerEvent;
                }
            }
            if (accBits > 0) events.Add(DataEvent((int)(acc & 0x7FFFF)));

            int checksum = Checksum(seq & 127, flags, len, data, offset);
            events.Add((0xB0 | ((checksum >> 14) & 3), checksum & 127, (checksum >> 7) & 127));
            return events;
        }

        static (int, int, int) DataEvent(int bits)
        {
            int status = ((bits >> 18) & 1) != 0 ? 0x80 : 0x90;
            return (status | ((bits >> 14) & 15), bits & 127, (bits >> 7) & 127);
        }

        /// <summary>Fletcher-16 over seq, flags, len and the payload (the world computes the same).</summary>
        internal static int Checksum(int seq, int flags, int len, byte[] data, int offset)
        {
            int s1 = 0, s2 = 0;
            void Add(int b) { s1 = (s1 + b) % 255; s2 = (s2 + s1) % 255; }
            Add(seq);
            Add(flags);
            Add(len);
            for (int i = 0; i < len; i++) Add(data[offset + i]);
            return (s2 << 8) | s1;
        }

        void ReportStats()
        {
            long now = _clock.ElapsedMilliseconds;
            if (_statWindowStartMs == 0) _statWindowStartMs = now;
            long span = now - _statWindowStartMs;
            if (span < 10_000) return;
            double avgRtt = _statFrames > 0 ? (double)_statRttSum / _statFrames : 0;
            Console.WriteLine($"[MIDI] {span / 1000.0:F1}s: {_statLines} lines, {_statFrames} frames, {_statBytes} B ({_statBytes * 1000.0 / span:F0} B/s), rtt avg {avgRtt:F1} ms max {_statRttMax} ms, queries {_statQueries}, resends {_statResends}, naks {_statNaks}, failures {_statFailures}");
            _statLines = _statFrames = _statBytes = _statResends = _statNaks = _statQueries = _statFailures = _statRttSum = _statRttMax = 0;
            _statWindowStartMs = now;
        }

        public void Dispose()
        {
            _portCheck.Dispose();
            lock (_portLock)
            {
                _disposed = true;
                PrometheusMetricsNet.SetMidiPortFound(false);
            }
            _device?.Dispose();
            _device = null;
            _feedback.Dispose();
        }
    }
}
