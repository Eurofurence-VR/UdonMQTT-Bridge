using System.Text;
using UdonMQTT;
using Xunit;

namespace UdonMQTT_Bridge.Tests
{
    /// <summary>
    /// TB2 batch-fill drain rules (BuildDataBatchLine / BuildHelperLine).
    /// KeyboardManager keeps its knobs in static fields, so every test class that constructs one
    /// sits in the same xunit collection and runs sequentially.
    /// </summary>
    [Collection("KeyboardManager statics")]
    public class BatchSchedulerTests
    {
        private static KeyboardManager NewManager(
            int containerBytes = 600, int recordsPerLine = 16, int perConn = 2, int perConnIntervalMs = 0)
        {
            var config = new Config
            {
                ChunkIntervalMS = 1,
                ChunkSize = 128,
                DebugMode = false,
                MaxCharsPerSecond = 800,
                MinLineIntervalMs = 100,
                MaxBurstChars = 1600,
                MaxMessageSizeBytes = 4096,
                MaxBatchContainerBytes = containerBytes,
                MaxRecordsPerLine = recordsPerLine,
                MaxRecordsPerConnectionPerLine = perConn,
                PerConnectionMinIntervalMs = perConnIntervalMs, // 0 in most tests so builds run back-to-back
            };
            return new KeyboardManager(config);
        }

        private static void EnqueueData(KeyboardManager km, int id, string payload)
        {
            _ = km.SendMQTTData(id, Encoding.UTF8.GetBytes(payload));
        }

        [Fact]
        public void PerConnectionFifo_AndPerConnectionCap()
        {
            var km = NewManager(perConn: 2);
            EnqueueData(km, 5, "one");
            EnqueueData(km, 5, "two");
            EnqueueData(km, 5, "three");

            string line1 = km.BuildDataBatchLine(out int count1);
            Assert.Equal(2, count1);
            Assert.Equal("m5,3:one;m5,3:two;", line1);

            string line2 = km.BuildDataBatchLine(out int count2);
            Assert.Equal(1, count2);
            Assert.Equal("m5,5:three;", line2);
        }

        [Fact]
        public void RoundRobin_TakesOneHeadPerQueuePerPass()
        {
            var km = NewManager();
            EnqueueData(km, 1, "a1");
            EnqueueData(km, 1, "a2");
            EnqueueData(km, 2, "b1");
            EnqueueData(km, 3, "c1");

            string line = km.BuildDataBatchLine(out int count);
            Assert.Equal(4, count);
            // Pass 1 takes one head per non-empty queue (1,2,3), pass 2 takes 1's second record.
            Assert.Equal("m1,2:a1;m2,2:b1;m3,2:c1;m1,2:a2;", line);
        }

        [Fact]
        public void Budget_ClosesLine_HeadThatDoesNotFitWaits()
        {
            // Budget fits exactly one 100-byte payload record (framed 108 B) plus one small one.
            var km = NewManager(containerBytes: 130);
            EnqueueData(km, 1, new string('x', 100)); // framed "m1,100:"+100+";" = 108 bytes
            EnqueueData(km, 2, new string('y', 100)); // does not fit after the first
            EnqueueData(km, 3, "z");                  // 7 bytes framed — fits

            string line1 = km.BuildDataBatchLine(out int count1);
            Assert.Equal(2, count1);
            Assert.StartsWith("m1,100:", line1);
            Assert.Contains("m3,1:z;", line1);
            Assert.DoesNotContain("m2,100:", line1);

            string line2 = km.BuildDataBatchLine(out int count2);
            Assert.Equal(1, count2);
            Assert.StartsWith("m2,100:", line2);
        }

        [Fact]
        public void AntiStarvation_OversizedFirstHead_ShipsSolo()
        {
            var km = NewManager(containerBytes: 600);
            EnqueueData(km, 1, new string('x', 700)); // framed > budget

            string line = km.BuildDataBatchLine(out int count);
            Assert.Equal(1, count);
            Assert.StartsWith("m1,700:", line);
        }

        [Fact]
        public void AntiStarvation_OversizedHead_IsFirstVisitedAfterPointerRotation()
        {
            var km = NewManager(containerBytes: 600);
            // Small traffic on conn 2, oversized head on conn 1.
            EnqueueData(km, 1, new string('x', 700));
            EnqueueData(km, 2, "small");

            // First line: scan starts at conn 1 (pointer at 0 → step 1 = conn 1):
            // the oversized head is FIRST-VISITED and ships solo immediately.
            string line1 = km.BuildDataBatchLine(out int c1);
            Assert.StartsWith("m1,700:", line1);
            Assert.Equal(1, c1);

            string line2 = km.BuildDataBatchLine(out int c2);
            Assert.Equal("m2,5:small;", line2);
            Assert.Equal(1, c2);
        }

        [Fact]
        public void AntiStarvation_NearBudgetHead_SandwichedBetweenChattyQueues_ShipsViaPointerRotation()
        {
            // Regression for the last-taken-pointer fixed point: a 590-byte head on conn 10,
            // sandwiched between sustained small traffic on conns 5 and 15 in scan order,
            // must be first-visited (and ship) within a bounded number of lines because
            // the pointer advances to the FIRST-taken queue each line.
            var km = NewManager(containerBytes: 600, perConn: 2);

            bool bigShipped = false;
            EnqueueData(km, 10, new string('B', 583)); // framed 592 B — never fits behind a small record

            for (int line = 0; line < 6 && !bigShipped; line++)
            {
                // keep conns 5 and 15 chatty (2+ backlog each, like TTT heartbeats)
                EnqueueData(km, 5, "aa");
                EnqueueData(km, 5, "aa");
                EnqueueData(km, 15, "bb");
                EnqueueData(km, 15, "bb");

                string built = km.BuildDataBatchLine(out _);
                Assert.NotNull(built);
                if (built.Contains("m10,583:")) bigShipped = true;
            }

            Assert.True(bigShipped, "big head on conn 10 was starved by chatty neighbors");
        }

        [Fact]
        public void MaxRecordsPerLine_Caps()
        {
            var km = NewManager(recordsPerLine: 16);
            for (int i = 1; i <= 20; i++)
                EnqueueData(km, i, "p");

            km.BuildDataBatchLine(out int count1);
            Assert.Equal(16, count1);
            km.BuildDataBatchLine(out int count2);
            Assert.Equal(4, count2);
        }

        [Fact]
        public void PerConnectionPacing_ServedConnectionWaitsOutTheInterval()
        {
            var km = NewManager(perConnIntervalMs: 60_000); // effectively "never again this test"
            EnqueueData(km, 5, "one");
            EnqueueData(km, 5, "two");
            EnqueueData(km, 5, "three");
            EnqueueData(km, 6, "other");

            // First line serves conn 5 (cap 2) and conn 6.
            string line1 = km.BuildDataBatchLine(out int c1);
            Assert.Equal(3, c1);
            Assert.Contains("m5,3:one;", line1);
            Assert.Contains("m5,3:two;", line1);
            Assert.Contains("m6,5:other;", line1);

            // Both connections are now on cooldown — nothing is eligible.
            Assert.Null(km.BuildDataBatchLine(out int c2));
            Assert.Equal(0, c2);
        }

        [Fact]
        public void PerConnectionPacing_ExpiredCooldownServesAgain()
        {
            var km = NewManager(perConnIntervalMs: 30);
            EnqueueData(km, 5, "one");
            EnqueueData(km, 5, "two");
            EnqueueData(km, 5, "three");

            km.BuildDataBatchLine(out int c1);
            Assert.Equal(2, c1);
            Assert.Null(km.BuildDataBatchLine(out _)); // on cooldown

            Thread.Sleep(60);
            string line2 = km.BuildDataBatchLine(out int c2);
            Assert.Equal(1, c2);
            Assert.Equal("m5,5:three;", line2);
        }

        [Fact]
        public void HelperLine_DrainsAllQueuedKeys_NeverMixesWithData()
        {
            var km = NewManager();
            _ = km.SendConnectionKey("key1abc");
            _ = km.SendConnectionKey("key2def");
            EnqueueData(km, 1, "data");

            string helper = km.BuildHelperLine(out int hCount);
            Assert.Equal(2, hCount);
            Assert.Equal("k7:key1abc;k7:key2def;", helper);
            Assert.DoesNotContain("m1,", helper);
        }

        [Fact]
        public void SendMQTTData_RejectsHelperSlotAndOutOfRange()
        {
            var km = NewManager();
            _ = km.SendMQTTData(255, Encoding.UTF8.GetBytes("x"));
            _ = km.SendMQTTData(-1, Encoding.UTF8.GetBytes("x"));

            Assert.Null(km.BuildDataBatchLine(out int count));
            Assert.Equal(0, count);
            Assert.Null(km.BuildHelperLine(out _));
        }

        [Fact]
        public void SendMQTTData_DropsPayloadInflatedPastLimitByUtf8RoundTrip()
        {
            var km = NewManager();
            // 2000 bytes of 0xFF: each invalid byte decodes to U+FFFD (3 bytes re-encoded)
            // → 6000 bytes > MaxMessageSizeBytes 4096 → must be dropped at enqueue.
            var bytes = new byte[2000];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = 0xFF;
            _ = km.SendMQTTData(9, bytes);

            Assert.Null(km.BuildDataBatchLine(out _));
        }

        [Fact]
        public void Reset_EmptiesQueues()
        {
            var km = NewManager();
            EnqueueData(km, 1, "gone");
            _ = km.SendConnectionKey("gonekey");
            km.Reset();

            Assert.Null(km.BuildDataBatchLine(out _));
            Assert.Null(km.BuildHelperLine(out _));
        }
    }
}
