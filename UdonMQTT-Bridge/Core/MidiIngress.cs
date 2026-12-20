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
    /// --midi=&lt;port&gt;) instead of typing them. The frame layout mirrors UdonMQTTMidiIngress in the UdonMQTT
    /// package:
    /// <list type="bullet">
    ///   <item>header CC: channel = 8 | SOL&lt;&lt;2 | EOL&lt;&lt;1 | len&gt;&gt;7, number = seq, value = len &amp; 127</item>
    ///   <item>data Note On / Note Off: 19 payload bits each (number, velocity, channel, Note Off = bit 18)</item>
    ///   <item>trailer CC: channel = checksum&gt;&gt;14, number = checksum &amp; 127, value = (checksum&gt;&gt;7) &amp; 127</item>
    /// </list>
    /// Flow control: exactly one frame is in flight. The world logs MACK/MNAK per frame and MRDY (its last
    /// accepted seq) after a second without traffic. VRChat's PortMidi adapter overruns its read buffer beyond
    /// 128 events per frame, so a frame holds at most 64 events and a resend happens only on MNAK (the corrupt
    /// frame has been consumed) or on an MRDY that arrives at least RetransmitAfterMs after the send - an MRDY
    /// written before the frame arrived can never trigger a second copy on top of an unread first one.
    /// </summary>
    internal sealed class MidiIngress : IDisposable
    {
        public const int MaxEventsPerFrame = 64;
        public const int MinEventsPerFrame = 3;
        const int BitsPerEvent = 19;
        const int MaxNaksPerFrame = 3;

        // After a frame time hike the world's MRDY tick can run before VRChat hands over the MIDI events
        // that waited during the hike, so one MRDY that reports the frame missing is often followed by
        // its MACK. A resend waits for a second report: the world logs MRDY once per idle second, so
        // two reports mean it ran a full second more without the frame. Reports read within
        // MissingReportGuardMs of a transmission may predate the frame's arrival and do not count.
        const int MissingReportsBeforeResend = 2;
        const int MissingReportGuardMs = 500;

        readonly string _deviceName;
        readonly int _maxPayload;
        readonly int _retransmitAfterMs;
        readonly int _ackTimeoutMs;
        readonly bool _debug;
        readonly Stopwatch _clock = Stopwatch.StartNew();

        OutputDevice _device;
        long _nextOpenAttemptMs;

        readonly object _sync = new object();
        readonly AutoResetEvent _feedback = new AutoResetEvent(false);
        int _ackSeq = -1;
        bool _ackPending;
        int _nakSeq = -1;
        bool _nakPending;
        int _readySeq;
        bool _readyPending;
        long _lastReadyMs = -1;
        int _lastReadySeq;

        int _nextSeq;
        bool _seqSynced;
        volatile bool _awaitingAck;

        // Statistics, reported every 10 s while there is traffic
        long _statFrames, _statBytes, _statLines, _statResends, _statNaks, _statFailures, _statRttSum, _statRttMax;
        long _statWindowStartMs;

        public MidiIngress(Config config)
        {
            _deviceName = config.MidiDeviceName;
            int events = Math.Clamp(config.MidiEventsPerFrame, MinEventsPerFrame, MaxEventsPerFrame);
            _maxPayload = MaxPayloadForEvents(events);
            _retransmitAfterMs = config.MidiRetransmitAfterMs;
            _ackTimeoutMs = config.MidiAckTimeoutSeconds * 1000;
            _debug = config.DebugMode;
            _nextSeq = Random.Shared.Next(128);
            Console.WriteLine($"MIDI ingress on port '{_deviceName}': {events} events per frame, {_maxPayload} payload bytes.");
        }

        /// <summary>True while a sent frame waits for its acknowledgement; the log parser tails fast then.</summary>
        public bool AwaitingAck => _awaitingAck;

        /// <summary>Resends of one frame (while the world answers with MRDY) after which SendLine gives up and
        /// reports <see cref="LastFailureUnreachable"/>; 0 = keep resending. One resend is enough once VRChat
        /// logged a MIDI read error.</summary>
        public int GiveUpAfterResends { get; set; }

        /// <summary>Set by the log parser when VRChat logged an exception in its MIDI reader.</summary>
        public bool ReaderFailed { get; set; }

        /// <summary>True when the last failed SendLine gave up because frames stopped reaching VRChat.</summary>
        public bool LastFailureUnreachable { get; private set; }

        /// <summary>Called after every transmitted frame, so the log parser switches to fast tailing at once.</summary>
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

        public void OnReady(int seq)
        {
            lock (_sync)
            {
                _readySeq = seq;
                _readyPending = true;
                _lastReadySeq = seq;
                _lastReadyMs = _clock.ElapsedMilliseconds;
            }
            _feedback.Set();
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
            LastFailureUnreachable = false;
            if (data.Length == 0) return true;
            if (!EnsureDevice()) return false;
            if (!_seqSynced && !SyncSeq(ct) && !SendSyncFrame(ct, stillValid)) return false;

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

        // Learns the world's last accepted seq from MRDY so the first frame is never mistaken for a duplicate.
        // An idle world logs MRDY every second. Returns false when none came; the caller then sends a sync frame.
        bool SyncSeq(CancellationToken ct)
        {
            long deadline = _clock.ElapsedMilliseconds + 2500;
            while (true)
            {
                lock (_sync)
                {
                    if (_lastReadyMs >= 0 && _clock.ElapsedMilliseconds - _lastReadyMs < 3000)
                    {
                        _nextSeq = (_lastReadySeq + 1) & 127;
                        _seqSynced = true;
                        if (_debug) Console.WriteLine($"[DEBUG] MIDI seq synced from MRDY: world last={_lastReadySeq}, next={_nextSeq}");
                        return true;
                    }
                }
                long left = deadline - _clock.ElapsedMilliseconds;
                if (left <= 0 || ct.IsCancellationRequested) break;
                _feedback.WaitOne((int)Math.Min(left, 250));
            }
            return false;
        }

        // Without an MRDY the start seq is a guess that may equal the world's last accepted one, and the world
        // would drop a data frame with that seq as a duplicate. An empty frame (no payload, neither start nor end
        // of a line) is harmless either way: accepted it becomes the last seq, as a duplicate it already was.
        // The next seq then differs from the world's last one.
        bool SendSyncFrame(CancellationToken ct, Func<bool> stillValid)
        {
            Console.WriteLine($"[WARN] No MRDY from the world - syncing the MIDI frame sequence with an empty frame (seq {_nextSeq}).");
            var frame = EncodeFrame(_nextSeq, false, false, Array.Empty<byte>(), 0, 0);
            if (!SendFrame(frame, _nextSeq, 0, ct, stillValid))
            {
                _statFailures++;
                PrometheusMetricsNet.IncrementMidiFrames("failed");
                return false;
            }
            _nextSeq = (_nextSeq + 1) & 127;
            _seqSynced = true;
            return true;
        }

        bool SendFrame(List<(int status, int d1, int d2)> frame, int seq, int len, CancellationToken ct, Func<bool> stillValid)
        {
            lock (_sync) { _ackPending = false; _nakPending = false; _readyPending = false; }
            int naks = 0;
            int resends = 0;
            int missingReports = 0;
            long firstSentMs = _clock.ElapsedMilliseconds;
            long sentMs = firstSentMs;
            long lastLifeSignMs = firstSentMs;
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
                        if (_readyPending) { ready = true; readySeq = _readySeq; _readyPending = false; }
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
                        sentMs = lastLifeSignMs = now;
                        missingReports = 0;
                        continue;
                    }
                    if (ready)
                    {
                        lastLifeSignMs = now;
                        if (now - sentMs >= MissingReportGuardMs) missingReports++;
                        if (missingReports >= MissingReportsBeforeResend && now - sentMs >= _retransmitAfterMs)
                        {
                            _statResends++;
                            PrometheusMetricsNet.IncrementMidiFrames("resent");
                            resends++;
                            if (_debug) Console.WriteLine($"[DEBUG] MIDI frame {seq} not received (world last={readySeq}) - resending.");
                            if (resends == 3)
                                Console.WriteLine($"[WARN] MIDI frame {seq} does not reach VRChat although the world answers - is the MIDI port muted (loopMIDI feedback detection) or VRChat started without --midi={_deviceName}?"
                                    + (GiveUpAfterResends > 0 ? "" : " The line waits until MIDI works again (keyboard fallback is off)."));
                            int giveUp = ReaderFailed ? 1 : GiveUpAfterResends;
                            if (giveUp > 0 && resends > giveUp)
                            {
                                LastFailureUnreachable = true;
                                return false;
                            }
                            Transmit(frame);
                            sentMs = now;
                            missingReports = 0;
                        }
                    }
                    if (now - lastLifeSignMs >= _ackTimeoutMs)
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
            Console.WriteLine($"[MIDI] {span / 1000.0:F1}s: {_statLines} lines, {_statFrames} frames, {_statBytes} B ({_statBytes * 1000.0 / span:F0} B/s), rtt avg {avgRtt:F1} ms max {_statRttMax} ms, resends {_statResends}, naks {_statNaks}, failures {_statFailures}");
            _statLines = _statFrames = _statBytes = _statResends = _statNaks = _statFailures = _statRttSum = _statRttMax = 0;
            _statWindowStartMs = now;
        }

        public void Dispose()
        {
            _device?.Dispose();
            _device = null;
            _feedback.Dispose();
        }
    }
}
