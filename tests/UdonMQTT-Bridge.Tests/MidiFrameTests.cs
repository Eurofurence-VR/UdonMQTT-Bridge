using System;
using System.Collections.Generic;
using System.Linq;
using UdonMQTT;
using Xunit;

namespace UdonMQTT_Bridge.Tests
{
    /// <summary>
    /// MIDI frame encoder against a line-by-line C# port of the world-side decoder (UdonMQTTMidiIngress in the
    /// UdonMQTT package). Any change to the frame layout must change both.
    /// </summary>
    public class MidiFrameTests
    {
        // Port of UdonMQTTMidiIngress: header / data / trailer handling and the checksum.
        sealed class WorldDecoder
        {
            readonly byte[] _frame = new byte[255];
            bool _inFrame;
            int _seq, _flags, _len, _count, _events, _acc, _accBits;
            public int Seq => _seq;
            public int Flags => _flags;

            public bool? Feed(int status, int d1, int d2, out byte[] payload)
            {
                payload = null;
                int channel = status & 15;
                switch (status & 0xF0)
                {
                    case 0x90: Data(channel, d1, d2, 0); return null;
                    case 0x80: Data(channel, d1, d2, 1); return null;
                }
                if ((channel & 8) != 0)
                {
                    _inFrame = true;
                    _seq = d1;
                    _flags = (channel >> 1) & 3;
                    _len = ((channel & 1) << 7) | d2;
                    _count = _events = _acc = _accBits = 0;
                    return null;
                }
                if (!_inFrame) return null;
                _inFrame = false;
                int received = d1 | (d2 << 7) | ((channel & 3) << 14);
                int expectedEvents = (_len * 8 + 18) / 19;
                if (_events != expectedEvents || received != Checksum()) return false;
                payload = _frame.Take(_len).ToArray();
                return true;
            }

            void Data(int channel, int number, int velocity, int noteOff)
            {
                if (!_inFrame) return;
                _events++;
                _acc |= (number | (velocity << 7) | (channel << 14) | (noteOff << 18)) << _accBits;
                _accBits += 19;
                while (_accBits >= 8)
                {
                    if (_count < _len) _frame[_count] = (byte)(_acc & 0xFF);
                    _count++;
                    _acc >>= 8;
                    _accBits -= 8;
                }
            }

            int Checksum()
            {
                int s1 = _seq % 255, s2 = s1;
                s1 = (s1 + _flags) % 255; s2 = (s2 + s1) % 255;
                s1 = (s1 + _len) % 255; s2 = (s2 + s1) % 255;
                for (int i = 0; i < _len; i++) { s1 = (s1 + _frame[i]) % 255; s2 = (s2 + s1) % 255; }
                return (s2 << 8) | s1;
            }
        }

        static bool? Decode(List<(int status, int d1, int d2)> frame, out byte[] payload, out WorldDecoder decoder)
        {
            decoder = new WorldDecoder();
            bool? result = null;
            payload = null;
            foreach (var (s, a, b) in frame)
            {
                var r = decoder.Feed(s, a, b, out var p);
                if (r.HasValue) { result = r; payload = p; }
            }
            return result;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(19)]
        [InlineData(146)]
        [InlineData(147)]
        [InlineData(255)]
        public void RoundTrip_AllLengths(int len)
        {
            var rnd = new Random(len + 7);
            var data = new byte[len + 5];
            rnd.NextBytes(data);
            for (int seq = 0; seq < 128; seq += 37)
            {
                foreach (var (sol, eol) in new[] { (false, false), (true, false), (false, true), (true, true) })
                {
                    var frame = MidiIngress.EncodeFrame(seq, sol, eol, data, 3, len);
                    Assert.Equal(2 + (len * 8 + 18) / 19, frame.Count);
                    Assert.All(frame, e => { Assert.InRange(e.d1, 0, 127); Assert.InRange(e.d2, 0, 127); });

                    Assert.True(Decode(frame, out var payload, out var dec));
                    Assert.Equal(seq, dec.Seq);
                    Assert.Equal((sol ? 2 : 0) | (eol ? 1 : 0), dec.Flags);
                    Assert.Equal(data.Skip(3).Take(len), payload);
                }
            }
        }

        [Fact]
        public void PortExists_IsFalseForUnknownPort()
        {
            Assert.False(MidiIngress.PortExists("no MIDI port has this name"));
        }

        [Fact]
        public void MaxFrame_FitsSixtyFourEvents()
        {
            int payload = MidiIngress.MaxPayloadForEvents(MidiIngress.MaxEventsPerFrame);
            Assert.Equal(147, payload);
            var frame = MidiIngress.EncodeFrame(5, true, true, new byte[payload], 0, payload);
            Assert.True(frame.Count <= MidiIngress.MaxEventsPerFrame);
        }

        [Fact]
        public void CorruptedEvent_FailsChecksum()
        {
            var data = Enumerable.Range(0, 100).Select(i => (byte)(i * 7)).ToArray();
            var frame = MidiIngress.EncodeFrame(9, true, true, data, 0, data.Length);
            var (s, a, b) = frame[10];
            frame[10] = (s, a ^ 1, b);
            Assert.False(Decode(frame, out _, out _));
        }

        [Fact]
        public void MissingEvent_FailsEventCount()
        {
            var data = new byte[40];
            new Random(3).NextBytes(data);
            var frame = MidiIngress.EncodeFrame(9, true, true, data, 0, data.Length);
            frame.RemoveAt(5);
            Assert.False(Decode(frame, out _, out _));
        }

        [Fact]
        public void Header_UsesControlChangeWithMarkerBit_TrailerWithout()
        {
            var frame = MidiIngress.EncodeFrame(3, true, false, new byte[200], 0, 200);
            Assert.Equal(0xB0, frame[0].status & 0xF0);
            Assert.Equal(8 | 4 | 1, frame[0].status & 15); // marker, SOL, len bit 7
            Assert.Equal(0xB0, frame[^1].status & 0xF0);
            Assert.Equal(0, frame[^1].status & 8);
            Assert.All(frame.Skip(1).Take(frame.Count - 2), e => Assert.Contains(e.status & 0xF0, new[] { 0x80, 0x90 }));
        }
    }
}
