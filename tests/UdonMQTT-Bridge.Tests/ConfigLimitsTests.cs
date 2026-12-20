using UdonMQTT;
using Xunit;

namespace UdonMQTT_Bridge.Tests
{
    /// <summary>
    /// Config.ApplyLimits guards the wire-protocol invariants against ANY config source
    /// (file, CLI overrides, UI). Values past these limits don't degrade throughput —
    /// they make the world silently drop lines.
    /// </summary>
    public class ConfigLimitsTests
    {
        [Fact]
        public void ApplyLimits_ClampsEverythingTheWorldGatesDependOn()
        {
            var config = new Config
            {
                ChunkSize = 128,
                MaxCharsPerSecond = 0,
                MaxBurstChars = 10,                    // < ChunkSize: WaitForChars would spin forever
                MaxMessageSizeBytes = 8192,            // > world payload gate 4096
                MaxBatchContainerBytes = 20000,        // saturated lines would exceed world MAX_B64_LINE
                MaxRecordsPerLine = 200,               // > world armor 64
                MaxRecordsPerConnectionPerLine = 300,  // > per-line cap, would overflow byte[] counters
            };

            bool changed = Config.ApplyLimits(config);

            Assert.True(changed);
            Assert.Equal(1, config.MaxCharsPerSecond);
            Assert.Equal(128, config.MaxBurstChars);
            Assert.Equal(4096, config.MaxMessageSizeBytes);
            Assert.Equal(4106, config.MaxBatchContainerBytes);
            Assert.Equal(64, config.MaxRecordsPerLine);
            Assert.Equal(64, config.MaxRecordsPerConnectionPerLine);
        }

        [Fact]
        public void ApplyLimits_ClampsMidiFramesAndTiming()
        {
            var config = new Config
            {
                ChunkSize = 16,
                MaxBurstChars = 16,
                MaxCharsPerSecond = 800,
                MaxRecordsPerLine = 16,
                MaxRecordsPerConnectionPerLine = 2,
                MidiEventsPerFrame = 128,      // a frame plus its resend would exceed VRChat's 128-event read
                MidiRetransmitAfterMs = 500,   // below the world's 1 s MRDY interval
                MidiAckTimeoutSeconds = 1,
            };

            Assert.True(Config.ApplyLimits(config));
            Assert.Equal(MidiIngress.MaxEventsPerFrame, config.MidiEventsPerFrame);
            Assert.Equal(1100, config.MidiRetransmitAfterMs);
            Assert.Equal(5, config.MidiAckTimeoutSeconds);

            config.MidiEventsPerFrame = 1;
            Assert.True(Config.ApplyLimits(config));
            Assert.Equal(MidiIngress.MinEventsPerFrame, config.MidiEventsPerFrame);
        }

        [Fact]
        public void LoadOrCreate_FileFromBeforeMidi_StaysOnKeyboard()
        {
            string path = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(path, "{\"BrokerAddress\":\"b\",\"Port\":1883}");
                var config = new Config().LoadOrCreateConfig(path);
                Assert.Equal("keyboard", config.IngressMode);
                Assert.False(config.UsesMidiIngress);
                Assert.Equal("UdonMQTT", config.MidiDeviceName);
                Assert.Equal(64, config.MidiEventsPerFrame);
                Assert.Equal(1500, config.MidiRetransmitAfterMs);
                Assert.Equal(30, config.MidiAckTimeoutSeconds);
                Assert.False(config.MidiFallbackToKeyboard);
                Assert.DoesNotContain("UsesMidiIngress", System.IO.File.ReadAllText(path));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void LoadOrCreate_NewConfig_DefaultsToMidiWithoutFallback()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"udonmqtt-{System.Guid.NewGuid():N}.json");
            try
            {
                var config = new Config().LoadOrCreateConfig(path);
                Assert.Equal("midi", config.IngressMode);
                Assert.True(config.UsesMidiIngress);
                Assert.False(config.MidiFallbackToKeyboard);
                var reread = new Config().LoadOrCreateConfig(path);
                Assert.Equal("midi", reread.IngressMode);
                Assert.False(reread.MidiFallbackToKeyboard);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void LoadOrCreate_KeepsExplicitIngressAndFallback()
        {
            string path = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(path, "{\"BrokerAddress\":\"b\",\"Port\":1883,\"IngressMode\":\"keyboard\",\"MidiFallbackToKeyboard\":true}");
                var config = new Config().LoadOrCreateConfig(path);
                Assert.Equal("keyboard", config.IngressMode);
                Assert.True(config.MidiFallbackToKeyboard);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void ApplyLimits_LeavesDefaultsUntouched()
        {
            var config = new Config
            {
                ChunkSize = 128,
                MaxCharsPerSecond = 800,
                MaxBurstChars = 1600,
                MaxMessageSizeBytes = 4096,
                MaxBatchContainerBytes = 1200,
                MaxRecordsPerLine = 16,
                MaxRecordsPerConnectionPerLine = 2,
            };

            Assert.False(Config.ApplyLimits(config));
        }
    }
}
