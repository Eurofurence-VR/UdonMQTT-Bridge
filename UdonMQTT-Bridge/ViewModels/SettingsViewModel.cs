using MQTTnet;
using System.IO;
using UdonMQTT_Bridge.Services;

namespace UdonMQTT_Bridge.ViewModels
{
    public class SettingsViewModel : ViewModelBase
    {
        private readonly ConfigService _configService;
        private UdonMQTT.Config _config;

        // ── Status ────────────────────────────────────────────────────────────
        private bool _hasUnsavedChanges;
        public bool HasUnsavedChanges
        {
            get => _hasUnsavedChanges;
            private set => SetField(ref _hasUnsavedChanges, value);
        }

        private string _statusMessage = "";
        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetField(ref _statusMessage, value);
        }

        private readonly HashSet<string> _changedProperties = new();
        public IReadOnlySet<string> ChangedProperties => _changedProperties;
        public int UnsavedCount => _changedProperties.Count;
        public string ChangedSummary => _changedProperties.Count == 0 ? "" :
            $"Unsaved changes ({_changedProperties.Count}):\n" +
            string.Join("\n", _changedProperties.OrderBy(p => p).Select(p => $"  \u2022 {p}"));

        // ── MQTT Connection ───────────────────────────────────────────────────
        public string BrokerAddress
        {
            get => _config.BrokerAddress;
            set { _config.BrokerAddress = value; OnPropertyChanged(); Dirty(); }
        }
        public int Port
        {
            get => _config.Port;
            set { _config.Port = value; OnPropertyChanged(); Dirty(); }
        }
        public string Username
        {
            get => _config.Username;
            set { _config.Username = value; OnPropertyChanged(); Dirty(); }
        }
        public string Password
        {
            get => _config.Password;
            set { _config.Password = value; OnPropertyChanged(); Dirty(); }
        }
        public bool UseTLS
        {
            get => _config.UseTLS;
            set { _config.UseTLS = value; OnPropertyChanged(); Dirty(); }
        }
        public bool AllowUntrustedCert
        {
            get => _config.AllowUntrustedCert;
            set { _config.AllowUntrustedCert = value; OnPropertyChanged(); Dirty(); }
        }
        public bool IgnoreCertErrors
        {
            get => _config.IgnoreCertErrors;
            set { _config.IgnoreCertErrors = value; OnPropertyChanged(); Dirty(); }
        }

        // ── Topics ────────────────────────────────────────────────────────────
        public string BaseTopic
        {
            get => _config.BaseTopic;
            set { _config.BaseTopic = value; OnPropertyChanged(); Dirty(); }
        }
        public string JoinWorldTopic
        {
            get => _config.JoinWorldTopic;
            set { _config.JoinWorldTopic = value; OnPropertyChanged(); Dirty(); }
        }

        // ── Rate Limiting ─────────────────────────────────────────────────────
        public int MaxCharsPerSecond
        {
            get => _config.MaxCharsPerSecond;
            set { _config.MaxCharsPerSecond = value; OnPropertyChanged(); Dirty(); NotifyThroughputWarning(); }
        }
        public int MinLineIntervalMs
        {
            get => _config.MinLineIntervalMs;
            set { _config.MinLineIntervalMs = value; OnPropertyChanged(); Dirty(); NotifyThroughputWarning(); }
        }
        public int MaxBurstChars
        {
            get => _config.MaxBurstChars;
            set { _config.MaxBurstChars = value; OnPropertyChanged(); Dirty(); }
        }
        public int ChunkSize
        {
            get => _config.ChunkSize;
            set { _config.ChunkSize = value; OnPropertyChanged(); Dirty(); }
        }
        public int ChunkIntervalMS
        {
            get => _config.ChunkIntervalMS;
            set { _config.ChunkIntervalMS = value; OnPropertyChanged(); Dirty(); }
        }

        // ── Timing ────────────────────────────────────────────────────────────
        public int LogparserIntervalMS
        {
            get => _config.LogparserIntervalMS;
            set { _config.LogparserIntervalMS = value; OnPropertyChanged(); Dirty(); }
        }
        public int KeyUpdateIntervalMinutes
        {
            get => _config.KeyUpdateIntervalMinutes;
            set { _config.KeyUpdateIntervalMinutes = value; OnPropertyChanged(); Dirty(); }
        }
        public int KeyGracePeriodMinutes
        {
            get => _config.KeyGracePeriodMinutes;
            set { _config.KeyGracePeriodMinutes = value; OnPropertyChanged(); Dirty(); }
        }
        public int PingTimeoutSeconds
        {
            get => _config.PingTimeoutSeconds;
            set { _config.PingTimeoutSeconds = value; OnPropertyChanged(); Dirty(); }
        }
        public int MinVrcProcessSeconds
        {
            get => _config.MinVrcProcessSeconds;
            set { _config.MinVrcProcessSeconds = value; OnPropertyChanged(); Dirty(); }
        }

        // ── Messages ──────────────────────────────────────────────────────────
        public int MaxMessageSizeBytes
        {
            get => _config.MaxMessageSizeBytes;
            set { _config.MaxMessageSizeBytes = value; OnPropertyChanged(); Dirty(); NotifyThroughputWarning(); }
        }

        // ── Monitoring ────────────────────────────────────────────────────────
        public string PrometheusMetricsHost
        {
            get => _config.PrometheusMetricsHost;
            set { _config.PrometheusMetricsHost = value; OnPropertyChanged(); Dirty(); }
        }
        public int PrometheusMetricsPort
        {
            get => _config.PrometheusMetricsPort;
            set { _config.PrometheusMetricsPort = value; OnPropertyChanged(); Dirty(); }
        }

        // ── Ingress ───────────────────────────────────────────────────────────
        public IReadOnlyList<string> IngressModes { get; } =
            UdonMQTT.BuildFeatures.KeyboardIngress ? new[] { "keyboard", "midi" } : new[] { "midi" };

        /// <summary>False in the default build: the keyboard-only settings are hidden.</summary>
        public bool KeyboardIngressBuilt => UdonMQTT.BuildFeatures.KeyboardIngress;

        public string IngressMode
        {
            get => _config.UsesMidiIngress ? "midi" : "keyboard";
            set { _config.IngressMode = value; OnPropertyChanged(); Dirty(); }
        }

        /// <summary>The header switch saved the mode itself: show it without marking the tab dirty.</summary>
        public void SyncIngressMode(string mode)
        {
            _config.IngressMode = mode;
            OnPropertyChanged(nameof(IngressMode));
        }

        public string MidiDeviceName
        {
            get => _config.MidiDeviceName;
            set { _config.MidiDeviceName = value; OnPropertyChanged(); Dirty(); }
        }

        /// <summary>MIDI output ports present on this machine.</summary>
        public IReadOnlyList<string> MidiPorts
        {
            get
            {
                var names = new List<string>();
                try
                {
                    foreach (var device in Melanchall.DryWetMidi.Multimedia.OutputDevice.GetAll())
                    {
                        names.Add(device.Name);
                        device.Dispose();
                    }
                }
                catch { /* no MIDI subsystem: free text only */ }
                return names;
            }
        }

        public int MidiEventsPerFrame
        {
            get => _config.MidiEventsPerFrame;
            set { _config.MidiEventsPerFrame = value; OnPropertyChanged(); Dirty(); }
        }

        public int MidiQueryAfterMs
        {
            get => _config.MidiQueryAfterMs;
            set { _config.MidiQueryAfterMs = value; OnPropertyChanged(); Dirty(); }
        }

        public int MidiAckTimeoutSeconds
        {
            get => _config.MidiAckTimeoutSeconds;
            set { _config.MidiAckTimeoutSeconds = value; OnPropertyChanged(); Dirty(); }
        }

        public bool MidiFallbackToKeyboard
        {
            get => _config.MidiFallbackToKeyboard;
            set { _config.MidiFallbackToKeyboard = value; OnPropertyChanged(); Dirty(); }
        }

        // ── Debug ─────────────────────────────────────────────────────────────
        public bool DebugMode
        {
            get => _config.DebugMode;
            set { _config.DebugMode = value; OnPropertyChanged(); Dirty(); }
        }

        // ── Application ───────────────────────────────────────────────────────
        public bool AutoStartOnLaunch
        {
            get => _config.AutoStartOnLaunch;
            set { _config.AutoStartOnLaunch = value; OnPropertyChanged(); Dirty(); }
        }

        // ── Throughput warning (mirrors the KeyboardManager startup check, but live) ──
        // The world's pong timeout is 15 s and derived from the default throttles; a
        // worst-case line (solo max-size record) must leave margin under it.
        private double WorstLineSeconds =>
            MaxCharsPerSecond < 1
                ? double.PositiveInfinity
                : (MaxMessageSizeBytes + 11) * 4.0 / 3.0 / MaxCharsPerSecond + MinLineIntervalMs / 1000.0;

        public bool HasThroughputWarning => UdonMQTT.BuildFeatures.KeyboardIngress && WorstLineSeconds > 12.0;
        public string ThroughputWarning =>
            $"⚠ Worst-case line occupancy ≈ {WorstLineSeconds:F1} s — the world's pong timeout is 15 s. " +
            "Raise Max Chars/sec or lower Max Message Size.";

        private void NotifyThroughputWarning()
        {
            OnPropertyChanged(nameof(HasThroughputWarning));
            OnPropertyChanged(nameof(ThroughputWarning));
        }

        // ── Commands ──────────────────────────────────────────────────────────
        public RelayCommand SaveCommand { get; }
        public RelayCommand ReloadCommand { get; }
        public RelayCommand ResetDefaultsCommand { get; }
        public RelayCommand TestConnectionCommand { get; }

        private bool _testingConnection;

        public SettingsViewModel(ConfigService configService)
        {
            _configService = configService;
            _config = configService.LoadConfig();

            SaveCommand = new RelayCommand(() => Save());
            ReloadCommand = new RelayCommand(Reload);
            ResetDefaultsCommand = new RelayCommand(ResetDefaults);
            TestConnectionCommand = new RelayCommand(
                async () => await TestConnectionAsync(),
                () => !_testingConnection);
        }

        /// <summary>Connects to the broker with the CURRENT (possibly unsaved) values and
        /// reports the result — no need to save and start the bridge just to find out the
        /// credentials are wrong. Uses the exact option-building the bridge uses.</summary>
        private async Task TestConnectionAsync()
        {
            _testingConnection = true;
            TestConnectionCommand.RaiseCanExecuteChanged();
            StatusMessage = $"Testing connection to {BrokerAddress}:{Port}…";
            try
            {
                var factory = new MQTTnet.MqttClientFactory();
                using var client = factory.CreateMqttClient();
                var options = UdonMQTT.MQTTManager.BuildClientOptions(_config);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var result = await client.ConnectAsync(options, cts.Token);
                await client.DisconnectAsync();
                StatusMessage = $"✓ Broker connection OK ({result.ResultCode}{(UseTLS ? ", TLS" : "")}).";
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "✗ Connection timed out after 5 s.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"✗ Connection failed: {ex.Message}";
            }
            finally
            {
                _testingConnection = false;
                TestConnectionCommand.RaiseCanExecuteChanged();
            }
        }

        public UdonMQTT.Config GetConfig() => _config;

        private void Dirty([System.Runtime.CompilerServices.CallerMemberName] string propName = "")
        {
            if (!string.IsNullOrEmpty(propName))
                _changedProperties.Add(propName);
            HasUnsavedChanges = _changedProperties.Count > 0;
            StatusMessage = "";
            OnPropertyChanged(nameof(ChangedProperties));
        }

        public void Save()
        {
            bool clamped = ValidateAndClamp();
            _configService.SaveConfig(_config);
            _changedProperties.Clear();
            HasUnsavedChanges = false;
            StatusMessage = clamped
                ? "Saved — some values were clamped to protocol limits. Restart the bridge for changes to take effect."
                : "Saved. Restart the bridge for changes to take effect.";
            if (clamped) RefreshAllBindings();
            OnPropertyChanged(nameof(ChangedProperties));
        }

        /// <summary>Applies the wire-protocol hard limits plus basic sanity clamps before
        /// saving — an out-of-range value doesn't degrade throughput, it makes the world
        /// silently drop lines. Returns true if anything was adjusted.</summary>
        private bool ValidateAndClamp()
        {
            bool changed = UdonMQTT.Config.ApplyLimits(_config);

            if (_config.Port < 1 || _config.Port > 65535)
            {
                _config.Port = Math.Clamp(_config.Port, 1, 65535);
                changed = true;
            }
            if (_config.PrometheusMetricsPort < 1 || _config.PrometheusMetricsPort > 65535)
            {
                _config.PrometheusMetricsPort = Math.Clamp(_config.PrometheusMetricsPort, 1, 65535);
                changed = true;
            }
            if (_config.PingTimeoutSeconds < 15)
            {
                // Below the world's ~10 s ping cadence + margin the state would flap
                _config.PingTimeoutSeconds = 15;
                changed = true;
            }
            return changed;
        }

        private void Reload()
        {
            _config = _configService.LoadConfig();
            _changedProperties.Clear();
            RefreshAllBindings();
            HasUnsavedChanges = false;
            StatusMessage = "Configuration reloaded from disk.";
        }

        private void ResetDefaults()
        {
            var result = System.Windows.MessageBox.Show(
                "Reset all settings to their default values?\nUnsaved changes will be lost.",
                "Reset Defaults",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (result != System.Windows.MessageBoxResult.Yes)
                return;

            // Load defaults via UdonMQTT's own path — use a disposable temp file
            string tmp = Path.GetTempFileName();
            try { _config = new UdonMQTT.Config().LoadOrCreateConfig(tmp); }
            finally { try { File.Delete(tmp); } catch { } }

            _changedProperties.Clear();
            foreach (var prop in GetType().GetProperties())
                _changedProperties.Add(prop.Name);

            RefreshAllBindings();
            HasUnsavedChanges = true;
            StatusMessage = "Defaults applied — click Save to persist.";
        }

        private void RefreshAllBindings()
        {
            foreach (var prop in GetType().GetProperties())
                OnPropertyChanged(prop.Name);
        }
    }
}
