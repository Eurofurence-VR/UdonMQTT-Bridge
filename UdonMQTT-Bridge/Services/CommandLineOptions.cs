using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace UdonMQTT_Bridge.Services
{
    /// <summary>
    /// Parses the bridge command line. Explicit switches:
    /// <list type="bullet">
    ///   <item><c>-c, --config-dir &lt;dir&gt;</c> — data directory for config + logs</item>
    ///   <item><c>-h, --help</c> — show usage and exit</item>
    ///   <item><c>-v, --version</c> — show version and exit</item>
    /// </list>
    /// In addition, every scalar config setting can be overridden, e.g.
    /// <c>--broker-address 10.0.0.5 --port 8883 --debug-mode</c>. Such overrides take precedence
    /// over the saved config but are never persisted.
    /// </summary>
    public sealed class CommandLineOptions
    {
        public const string ProductName = "UdonMQTT-Bridge";

        public string? ConfigDir { get; private set; }
        public bool ShowHelp { get; private set; }
        public bool ShowVersion { get; private set; }
        /// <summary>Set when parsing failed; a human-readable message.</summary>
        public string? Error { get; private set; }
        /// <summary>Config overrides, keyed by the actual config property name.</summary>
        public Dictionary<string, object?> Overrides { get; } = new();

        public static CommandLineOptions Parse(string[] args)
        {
            var o = new CommandLineOptions();

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string key = arg;
                string? inlineValue = null;

                if (arg.StartsWith("--"))
                {
                    int eq = arg.IndexOf('=');
                    if (eq >= 0)
                    {
                        key = arg.Substring(0, eq);
                        inlineValue = arg.Substring(eq + 1);
                    }
                }

                switch (key.ToLowerInvariant())
                {
                    case "-h":
                    case "--help":
                    case "/?":
                        o.ShowHelp = true;
                        continue;

                    case "-v":
                    case "--version":
                        o.ShowVersion = true;
                        continue;

                    case "-c":
                    case "--config-dir":
                    case "--configdir":
                    case "--data-dir":
                    case "--datadir":
                    {
                        string? val = inlineValue ?? Next(args, ref i);
                        if (val == null) { o.Error = $"Option '{key}' requires a directory path."; return o; }
                        o.ConfigDir = val;
                        continue;
                    }
                }

                // ---- Anything else must be a "--<config-setting>" override ----
                if (!key.StartsWith("--"))
                {
                    o.Error = $"Unknown option '{arg}'.";
                    return o;
                }

                var prop = ConfigOverrides.Resolve(key.Substring(2));
                if (prop == null)
                {
                    o.Error = $"Unknown option '{arg}'.";
                    return o;
                }

                string? raw = inlineValue;
                if (raw == null)
                {
                    if (prop.IsBool)
                    {
                        // value is optional for booleans; consume the next token only if it looks boolean
                        string? peek = (i + 1 < args.Length) ? args[i + 1] : null;
                        if (peek != null && IsBoolLiteral(peek)) { raw = peek; i++; }
                        else raw = "true";
                    }
                    else
                    {
                        raw = Next(args, ref i);
                        if (raw == null) { o.Error = $"Option '{key}' requires a value."; return o; }
                    }
                }

                try
                {
                    o.Overrides[prop.Name] = ConfigOverrides.ConvertValue(prop, raw);
                }
                catch (Exception ex)
                {
                    o.Error = $"Invalid value for '{key}': {ex.Message}";
                    return o;
                }
            }

            return o;
        }

        private static string? Next(string[] args, ref int i) => (i + 1 < args.Length) ? args[++i] : null;

        private static bool IsBoolLiteral(string s) => s.ToLowerInvariant() is
            "true" or "false" or "1" or "0" or "yes" or "no" or "on" or "off";

        // ── Version / usage ─────────────────────────────────────────────────────
        public static string VersionString
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return $"{ProductName} {(v?.ToString() ?? "?")}";
            }
        }

        public static string BuildUsage()
        {
            var sb = new StringBuilder();
            sb.AppendLine(VersionString);
            sb.AppendLine();
            sb.AppendLine($"Usage: {ProductName} [options]");
            sb.AppendLine();
            sb.AppendLine("Options:");
            sb.AppendLine("  -c, --config-dir <dir>   Directory for config + log files");
            sb.AppendLine("                           (default: %LocalAppData%\\UdonMQTT)");
            sb.AppendLine("  -h, --help               Show this help and exit");
            sb.AppendLine("  -v, --version            Show version and exit");
            sb.AppendLine();
            sb.AppendLine("Config overrides (take precedence over the saved config, not persisted):");
            foreach (var p in ConfigOverrides.Schema)
            {
                string type = p.IsBool ? "bool"
                    : p.ValueType == typeof(string) ? "string"
                    : (p.ValueType == typeof(float) || p.ValueType == typeof(double)) ? "number"
                    : "int";
                sb.AppendLine($"  --{ConfigOverrides.ToKebab(p.Name).PadRight(28)} <{type}>");
            }
            return sb.ToString();
        }

        // ── Console / dialog output for a windowed (WinExe) app ─────────────────
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);
        private const int ATTACH_PARENT_PROCESS = -1;

        /// <summary>
        /// Writes a CLI message. If launched from a console it is printed there; otherwise it
        /// falls back to a dialog box (a WinExe has no console of its own).
        /// </summary>
        public static void ShowMessage(string message)
        {
            if (AttachConsole(ATTACH_PARENT_PROCESS))
            {
                try
                {
                    var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
                    stdout.WriteLine();
                    stdout.WriteLine(message);
                    return;
                }
                catch { /* fall back to dialog */ }
            }
            MessageBox.Show(message, ProductName, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
