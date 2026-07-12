using System.Text;
using UdonMQTT;
using Xunit;

namespace UdonMQTT_Bridge.Tests
{
    /// <summary>
    /// TB2 encoder golden vectors — the shared contract between the bridge encoder,
    /// the UdonMQTT Editor Driver framing helpers, and the world-side parser (whose
    /// vector suite lives in the Unity project: TB2GoldenVectorRunner). If any of
    /// these change shape, all three implementations must change together.
    /// </summary>
    public class FramingGoldenVectorTests
    {
        [Fact]
        public void Ex1_MultiRecordContainer_IsByteExact()
        {
            string container =
                KeyboardManager.FrameData(88, "hello world") +
                KeyboardManager.FrameData(3, "up") +
                KeyboardManager.FrameAck('s', 7);

            Assert.Equal("m88,11:hello world;m3,2:up;s7;", container);

            // The published EX1 base64 from the TB2 design — byte-exact wire form.
            Assert.Equal("bTg4LDExOmhlbGxvIHdvcmxkO20zLDI6dXA7czc7",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(container)));
        }

        [Fact]
        public void Ex2_PayloadContainingFakeHeader_IsLengthPrefixedVerbatim()
        {
            Assert.Equal("m42,10:a;m5,3:x,y;", KeyboardManager.FrameData(42, "a;m5,3:x,y"));
        }

        [Fact]
        public void EmptyPayload_IsLegal()
        {
            Assert.Equal("m12,0:;", KeyboardManager.FrameData(12, ""));
        }

        [Fact]
        public void Ex4_SurrogatePair_LenCountsUtf16CodeUnits()
        {
            // "Tür offen 🚪" = 10 BMP chars + 1 astral char (2 UTF-16 units) = 12 units
            Assert.Equal("m7,12:Tür offen \U0001F6AA;", KeyboardManager.FrameData(7, "Tür offen \U0001F6AA"));
        }

        [Fact]
        public void KeyRecord_MatchesGrammar()
        {
            Assert.Equal("k9:123456789;", KeyboardManager.FrameKey("123456789"));
        }

        [Fact]
        public void AckRecords_MatchGrammar()
        {
            Assert.Equal("s210;", KeyboardManager.FrameAck('s', 210));
            Assert.Equal("r211;", KeyboardManager.FrameAck('r', 211));
            Assert.Equal("u212;", KeyboardManager.FrameAck('u', 212));
        }
    }
}
