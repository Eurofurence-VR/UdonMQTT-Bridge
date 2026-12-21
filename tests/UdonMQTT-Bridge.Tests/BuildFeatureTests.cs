using UdonMQTT;
using Xunit;

namespace UdonMQTT_Bridge.Tests
{
    /// <summary>
    /// The default build has no keyboard ingress: every configuration sends over MIDI and nothing switches to
    /// typing. Run the suite with -p:KeyboardIngress=true for the build that includes it.
    /// </summary>
    [Collection("KeyboardManager statics")]
    public class BuildFeatureTests
    {
        private static Config KeyboardConfig() => new Config
        {
            IngressMode = "keyboard",
            MidiFallbackToKeyboard = true,
            MidiDeviceName = "UdonMQTT",
            MidiEventsPerFrame = 64,
            MidiQueryAfterMs = 1000,
            MidiAckTimeoutSeconds = 30,
            ChunkIntervalMS = 16,
            ChunkSize = 16,
            MaxCharsPerSecond = 800,
            MinLineIntervalMs = 100,
            MaxBurstChars = 1600,
            MaxMessageSizeBytes = 4096,
            MaxBatchContainerBytes = 1200,
            MaxRecordsPerLine = 16,
            MaxRecordsPerConnectionPerLine = 2,
        };

        [Fact]
        public void KeyboardConfig_EffectiveTransportFollowsTheBuild()
        {
            var config = KeyboardConfig();
            Assert.Equal(!BuildFeatures.KeyboardIngress, config.UsesMidiIngress);
            Assert.Equal(BuildFeatures.KeyboardIngress, config.FallsBackToKeyboard);
            Assert.Equal("keyboard", config.IngressMode);
        }

        [Fact]
        public void SwitchToKeyboard_OnlyInTheKeyboardBuild()
        {
            var km = new KeyboardManager(KeyboardConfig());
            try
            {
                string expected = BuildFeatures.KeyboardIngress ? "keyboard" : "midi";
                Assert.Equal(expected, km.IngressMode);
                Assert.True(km.SetIngressMode("midi"));
                Assert.Equal("midi", km.IngressMode);
                Assert.Equal(BuildFeatures.KeyboardIngress, km.SetIngressMode("keyboard"));
                Assert.Equal(expected, km.IngressMode);
                Assert.False(km.SetIngressMode("serial"));
            }
            finally
            {
                km.Shutdown();
            }
        }
    }
}
