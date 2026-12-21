using System;
using System.Linq;
using UdonMQTT;
using Xunit;

namespace UdonMQTT_Bridge.Tests
{
    /// <summary>
    /// Command arguments in the world's log lines. LogArg.Encode mirrors UdonMQTTManager._u_LogArg in the
    /// UdonMQTT package; any change to the escapes must change both.
    /// </summary>
    public class LogArgTests
    {
        public static TheoryData<string> Samples => new()
        {
            "udonmqtt/apartment/state",
            "{\"state\":\"on\",\"v\":12}",
            "hello world",
            "back\\slash \\s \\e \\x41",
            "tab\tline\nbreak\rcarriage",
            "\0nul\u0001\u000B\u000C\u001F\u007F\u0085\u009F",
            "line\u2028sep\u2029para",
            "Tür offen 🚪 漢字 äöüß€",
            "~leading tilde and trailing space ",
            " ",
            "\\",
        };

        [Theory]
        [MemberData(nameof(Samples))]
        public void RoundTrip(string s)
        {
            Assert.Equal(s, LogArg.Decode(LogArg.Encode(s)));
        }

        [Theory]
        [MemberData(nameof(Samples))]
        public void Encoded_HasNoSeparatorControlOrLineBreak(string s)
        {
            string e = LogArg.Encode(s);
            Assert.NotEmpty(e);
            Assert.DoesNotContain(e, c => c == ' ' || c < 0x20 || (c >= 0x7F && c <= 0x9F) || c == '\u2028' || c == '\u2029');
        }

        [Fact]
        public void Empty_IsBackslashE()
        {
            Assert.Equal("\\e", LogArg.Encode(""));
            Assert.Equal("", LogArg.Decode("\\e"));
        }

        [Fact]
        public void MatchesTheWorldsOutput()
        {
            Assert.Equal("hello\\sworld", LogArg.Encode("hello world"));
            Assert.Equal("a\\\\b", LogArg.Encode("a\\b"));
            Assert.Equal("\\x00\\x0B\\x7F\\x85", LogArg.Encode("\0\u000B\u007F\u0085"));
            Assert.Equal("x\\u2028y", LogArg.Encode("x\u2028y"));
            Assert.Equal("{\"a\":1}", LogArg.Encode("{\"a\":1}"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("ends\\")]
        [InlineData("bad\\q")]
        [InlineData("short\\x4")]
        [InlineData("hex\\xZZ")]
        [InlineData("short\\u202")]
        public void BrokenEscape_Throws(string arg)
        {
            Assert.Throws<FormatException>(() => LogArg.Decode(arg));
        }

        [Fact]
        public void PlainAscii_CostsOneLogCharPerChar()
        {
            string json = "{\"temperature\":21.5,\"unit\":\"C\",\"room\":\"living\"}";
            Assert.Equal(json.Length, LogArg.Encode(json).Length);
        }
    }
}
