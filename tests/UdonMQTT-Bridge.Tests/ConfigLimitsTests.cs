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
