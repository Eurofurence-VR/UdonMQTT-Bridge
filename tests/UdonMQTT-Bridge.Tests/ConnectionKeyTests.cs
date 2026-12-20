using UdonMQTT;
using Xunit;

namespace UdonMQTT_Bridge.Tests
{
    /// <summary>
    /// The world (UdonMQTT 2.5.1+) compares the text before the first '-' of the connection key to tell a
    /// restarted bridge from a key rotation, and older worlds take the key as an opaque string of up to
    /// 256 characters.
    /// </summary>
    public class ConnectionKeyTests
    {
        [Fact]
        public void Key_CarriesTheSessionPart_RotationsKeepIt()
        {
            string session = LogParser.NewKeySession();
            Assert.Matches("^[a-z0-9]{4}$", session);

            string first = LogParser.NewConnectionKey(session);
            string rotated = LogParser.NewConnectionKey(session);
            Assert.Matches("^[a-z0-9]{4}-[a-z0-9]{8}$", first);
            Assert.StartsWith(session + "-", rotated);
            Assert.NotEqual(first, rotated);
            Assert.InRange(first.Length, 1, 256);
            Assert.DoesNotContain(' ', first);
        }

        [Fact]
        public void NewSession_ChangesTheSessionPart()
        {
            string a = LogParser.NewKeySession();
            string b = LogParser.NewKeySession();
            for (int i = 0; i < 5 && a == b; i++) b = LogParser.NewKeySession();
            Assert.NotEqual(a, b);
        }
    }
}
