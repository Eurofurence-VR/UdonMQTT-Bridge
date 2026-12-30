using UdonMQTT;
using UdonMQTT_Bridge.Services;
using Xunit;

namespace UdonMQTT_Bridge.Tests
{
    public class UpdateCheckerTests
    {
        [Theory]
        [InlineData("v1.9.2", "1.9.2")]
        [InlineData("1.10.0", "1.10.0")]
        [InlineData("v1.9.2.0", "1.9.2")]
        public void ParseRelease_ReadsTheVersionFromTheTag(string tag, string version)
            => Assert.Equal(new Version(version), UpdateChecker.ParseRelease($"{{\"tag_name\":\"{tag}\"}}"));

        [Theory]
        [InlineData("TB2")]
        [InlineData("v1.9")]
        [InlineData("")]
        public void ParseRelease_RejectsATagWithoutAVersion(string tag)
            => Assert.Throws<FormatException>(() => UpdateChecker.ParseRelease($"{{\"tag_name\":\"{tag}\"}}"));

        [Fact]
        public void Installed_ComparesEqualToItsOwnRelease()
            => Assert.Equal(UpdateChecker.Installed, UpdateChecker.ParseRelease($"{{\"tag_name\":\"v{UpdateChecker.Installed}\"}}"));

        [Theory]
        [InlineData("{\"BrokerAddress\":\"a\"}", true)]
        [InlineData("{\"BrokerAddress\":\"a\",\"CheckForUpdates\":false}", false)]
        public void CheckForUpdates_IsOnUnlessTheFileTurnsItOff(string json, bool expected)
        {
            string path = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(path, json);
                Assert.Equal(expected, new Config().LoadOrCreateConfig(path).CheckForUpdates);
                // the value written back by the first load
                Assert.Equal(expected, new Config().LoadOrCreateConfig(path).CheckForUpdates);
            }
            finally { System.IO.File.Delete(path); }
        }
    }
}
