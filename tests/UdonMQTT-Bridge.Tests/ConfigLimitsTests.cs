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
                MaxMessageSizeBytes = 8192,            // > world payload gate 4096
                MaxBatchContainerBytes = 20000,        // saturated lines would exceed the world line gate
                MaxRecordsPerLine = 200,               // > world armor 64
                MaxRecordsPerConnectionPerLine = 300,  // > per-line cap, would overflow byte[] counters
            };

            bool changed = Config.ApplyLimits(config);

            Assert.True(changed);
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
                MaxRecordsPerLine = 16,
                MaxRecordsPerConnectionPerLine = 2,
                MidiEventsPerFrame = 128,      // a frame plus its resend would exceed VRChat's 128-event read
                MidiQueryAfterMs = 100,
                MidiAckTimeoutSeconds = 1,
            };

            Assert.True(Config.ApplyLimits(config));
            Assert.Equal(MidiIngress.MaxEventsPerFrame, config.MidiEventsPerFrame);
            Assert.Equal(250, config.MidiQueryAfterMs);
            Assert.Equal(5, config.MidiAckTimeoutSeconds);

            config.MidiEventsPerFrame = 1;
            Assert.True(Config.ApplyLimits(config));
            Assert.Equal(MidiIngress.MinEventsPerFrame, config.MidiEventsPerFrame);
        }

        [Fact]
        public void LoadOrCreate_OldFileWithRemovedFields_LoadsAndFillsMidiDefaults()
        {
            string path = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(path, "{\"BrokerAddress\":\"b\",\"Port\":1883,\"IngressMode\":\"x\",\"ChunkSize\":16,\"MaxCharsPerSecond\":256}");
                var config = new Config().LoadOrCreateConfig(path);
                Assert.Equal("b", config.BrokerAddress);
                Assert.Equal("UdonMQTT", config.MidiDeviceName);
                Assert.Equal(64, config.MidiEventsPerFrame);
                Assert.Equal(1000, config.MidiQueryAfterMs);
                Assert.Equal(30, config.MidiAckTimeoutSeconds);
                string saved = System.IO.File.ReadAllText(path);
                Assert.DoesNotContain("IngressMode", saved);
                Assert.DoesNotContain("ChunkSize", saved);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void LoadOrCreate_NewConfig_WritesMidiDefaults()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"udonmqtt-{System.Guid.NewGuid():N}.json");
            try
            {
                var config = new Config().LoadOrCreateConfig(path);
                Assert.Equal("UdonMQTT", config.MidiDeviceName);
                var reread = new Config().LoadOrCreateConfig(path);
                Assert.Equal("UdonMQTT", reread.MidiDeviceName);
                Assert.Equal(64, reread.MidiEventsPerFrame);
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
                MaxMessageSizeBytes = 4096,
                MaxBatchContainerBytes = 1200,
                MaxRecordsPerLine = 16,
                MaxRecordsPerConnectionPerLine = 2,
            };

            Assert.False(Config.ApplyLimits(config));
        }
    }
}
