using System.IO;
using System.Threading;
using System.Windows;

namespace UdonMQTT_Bridge.Services
{
    /// <summary>
    /// Manages the UdonMQTT bridge workers (KeyboardManager, MQTTManager, LogParser)
    /// in-process, mirroring the startup/shutdown logic from UdonMQTT.Main().
    /// </summary>
    public sealed class UdonMQTTService : IDisposable
    {
        private const string LogFilePrefix = "UdonMQTT_";
        private const string LogFileSuffix = ".log";
        private const int MaxSavedLogFiles = 5;

        private CancellationTokenSource? _cts;
        private Thread? _logParserThread;
        private Thread? _keyboardThread;
        private UdonMQTT.MQTTManager? _mqttManager;
        private UdonMQTT.KeyboardManager? _keyboardManager;
        private GuiConsoleCopy? _consoleCopy;

        public bool IsRunning => _cts is { IsCancellationRequested: false };

        public event EventHandler? Started;
        public event EventHandler? Stopped;

        /// <summary>Fired on any thread for every console line produced by the workers.</summary>
        public event Action<string>? LogLine;

        /// <summary>Fired on any thread when the running bridge switched its ingress ("keyboard" / "midi");
        /// the flag is true for the bridge's own MIDI fallback and its end.</summary>
        public event Action<string, bool>? IngressModeChanged;

        /// <summary>Current ingress of the running bridge, null while stopped.</summary>
        public string? IngressMode => _keyboardManager?.IngressMode;

        /// <summary>Switches the running bridge's ingress live; false when stopped or the mode is unknown.</summary>
        public bool SetIngressMode(string mode) => _keyboardManager?.SetIngressMode(mode) ?? false;

        // ── Start ──────────────────────────────────────────────────────────────
        public void Start(UdonMQTT.Config config)
        {
            if (IsRunning) return;

            string storageFolder = ConfigService.DataDir;
            Directory.CreateDirectory(storageFolder);

            // Rotate old log files
            RotateLogFiles(storageFolder);

            // Set up console capture → log file + GUI log view
            string ts = DateTime.Now.ToString("dd-MM-yyyy_HH-mm-ss");
            string logPath = Path.Combine(storageFolder, $"{LogFilePrefix}{ts}{LogFileSuffix}");
            _consoleCopy = new GuiConsoleCopy(logPath);
            _consoleCopy.LineWritten += line => LogLine?.Invoke(line);

            // Surface any command-line overrides in the log (they take precedence, but aren't saved)
            if (ConfigService.Overrides.Count > 0)
            {
                Console.WriteLine($"Applying {ConfigService.Overrides.Count} command-line override(s) (not persisted):");
                foreach (var line in ConfigOverrides.Describe(ConfigService.Overrides))
                    Console.WriteLine("  " + line);
            }

            // Start Prometheus metrics
            UdonMQTT.PrometheusMetricsNet.StartServer(config);

            // Initialise workers
            _keyboardManager = new UdonMQTT.KeyboardManager(config);
            _keyboardManager.IngressModeChanged += (mode, automatic) => IngressModeChanged?.Invoke(mode, automatic);
            _mqttManager = new UdonMQTT.MQTTManager(_keyboardManager, config);
            _mqttManager.Connect();

            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            _logParserThread = new Thread(
                () => new UdonMQTT.LogParser(_keyboardManager, _mqttManager, config).Run(token))
            {
                Name = "UdonMQTT-LogParser",
                IsBackground = true
            };

            _keyboardThread = new Thread(
                () => _keyboardManager.Run(token))
            {
                Name = "UdonMQTT-Keyboard",
                IsBackground = true
            };

            _logParserThread.Start();
            _keyboardThread.Start();

            Console.WriteLine("UdonMQTT started.");
            Application.Current.Dispatcher.Invoke(() => Started?.Invoke(this, EventArgs.Empty));
        }

        // ── Stop ───────────────────────────────────────────────────────────────
        public void Stop()
        {
            if (_cts == null) return;

            Console.WriteLine("UdonMQTT stopping…");
            _cts.Cancel();

            _logParserThread?.Join(TimeSpan.FromSeconds(5));
            _keyboardThread?.Join(TimeSpan.FromSeconds(5));

            _mqttManager?.Disconnect();
            _keyboardManager?.Shutdown();
            UdonMQTT.PrometheusMetricsNet.StopServer();

            _cts.Dispose();
            _cts = null;
            _mqttManager = null;
            _keyboardManager = null;

            // Dispose console capture last so "stopped" message is captured
            _consoleCopy?.Dispose();
            _consoleCopy = null;

            Application.Current?.Dispatcher.Invoke(() => Stopped?.Invoke(this, EventArgs.Empty));
        }

        public void Dispose() => Stop();

        // ── Helpers ────────────────────────────────────────────────────────────
        private static void RotateLogFiles(string folder)
        {
            try
            {
                string[] files = Directory.GetFiles(folder, "*.log");
                if (files.Length >= MaxSavedLogFiles)
                {
                    Array.Sort(files.Select(File.GetCreationTime).ToArray(), files);
                    for (int i = 0; i <= files.Length - MaxSavedLogFiles; i++)
                        File.Delete(files[i]);
                }
            }
            catch { /* non-fatal */ }
        }
    }
}
