using UdonMQTT;
using UdonMQTT_Bridge.ViewModels;
using Xunit;

namespace UdonMQTT_Bridge.Tests
{
    /// <summary>
    /// The last PING shown in the UI belongs to the world session of the open VRChat log.
    /// </summary>
    public class LastPingTests
    {
        [Fact]
        public void LostLog_ClearsTheLastPing_AFoundLogDoesNotBringItBack()
        {
            PrometheusMetricsNet.SetLogfileFound(true);
            PrometheusMetricsNet.RecordWorldPing();
            Assert.True(PrometheusMetricsNet.GetSnapshot().LastPingUnixSeconds > 0);

            PrometheusMetricsNet.SetLogfileFound(false);
            Assert.Equal(0, PrometheusMetricsNet.GetSnapshot().LastPingUnixSeconds);

            PrometheusMetricsNet.SetLogfileFound(true);
            Assert.Equal(0, PrometheusMetricsNet.GetSnapshot().LastPingUnixSeconds);

            PrometheusMetricsNet.RecordWorldPing();
            Assert.True(PrometheusMetricsNet.GetSnapshot().LastPingUnixSeconds > 0);
        }

        [Fact]
        public void Display_ShowsAnAgeOnlyWhileTheBridgeRunsWithALog()
        {
            bool running = true;
            using var view = new DebugViewModel(() => running);

            PrometheusMetricsNet.SetLogfileFound(true);
            PrometheusMetricsNet.RecordWorldPing();
            view.RefreshNowCommand.Execute(null);
            Assert.EndsWith("s ago", view.LastPingDisplay);

            running = false;
            view.RefreshNowCommand.Execute(null);
            Assert.Equal("\u2014", view.LastPingDisplay);

            running = true;
            PrometheusMetricsNet.SetLogfileFound(false);
            view.RefreshNowCommand.Execute(null);
            Assert.Equal("\u2014", view.LastPingDisplay);
            Assert.False(view.LastPingStale);
        }
    }
}
