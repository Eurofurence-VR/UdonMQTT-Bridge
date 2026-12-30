using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace UdonMQTT_Bridge.Services
{
    /// <summary>
    /// Asks GitHub for the latest release of the app. Only its version is read; nothing is
    /// downloaded or installed.
    /// </summary>
    public static class UpdateChecker
    {
        private const string Repository = "Eurofurence-VR/UdonMQTT-Bridge";
        private const string LatestRelease = "https://api.github.com/repos/" + Repository + "/releases/latest";

        /// <summary>Page of the latest release, with the installer and the ZIP.</summary>
        public const string DownloadPage = "https://github.com/" + Repository + "/releases/latest";

        public static Version Installed { get; } =
            new(Assembly.GetExecutingAssembly().GetName().Version!.ToString(3));

        /// <summary>Version of the latest release. Drafts and pre-releases do not count.</summary>
        public static async Task<Version> GetLatestAsync(CancellationToken cancel)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            // GitHub refuses requests without a User-Agent
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"{CommandLineOptions.ProductName}/{Installed}");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return ParseRelease(await http.GetStringAsync(LatestRelease, cancel));
        }

        /// <summary>Reads the version out of the tag name (v1.2.3) of a release.</summary>
        internal static Version ParseRelease(string json)
        {
            using var release = JsonDocument.Parse(json);
            string tag = release.RootElement.GetProperty("tag_name").GetString() ?? "";
            return Version.TryParse(tag.TrimStart('v'), out var version) && version.Build >= 0
                ? new Version(version.ToString(3))
                : throw new FormatException($"The latest release '{tag}' has no version number.");
        }
    }
}
