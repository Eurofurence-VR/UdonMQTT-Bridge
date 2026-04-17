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
            set { _config.MaxCharsPerSecond = value; OnPropertyChanged(); Dirty(); }
        }
        public int MinNewlineIntervalMs
        {
            get => _config.MinNewlineIntervalMs;
            set { _config.MinNewlineIntervalMs = value; OnPropertyChanged(); Dirty(); }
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
        public int LogSearchTimeoutSeconds
        {
            get => _config.LogSearchTimeoutSeconds;
            set { _config.LogSearchTimeoutSeconds = value; OnPropertyChanged(); Dirty(); }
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
            set { _config.MaxMessageSizeBytes = value; OnPropertyChanged(); Dirty(); }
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

        // ── Commands ──────────────────────────────────────────────────────────
        public RelayCommand SaveCommand { get; }
        public RelayCommand ReloadCommand { get; }
        public RelayCommand ResetDefaultsCommand { get; }

        public SettingsViewModel(ConfigService configService)
        {
            _configService = configService;
            _config = configService.LoadConfig();

            SaveCommand = new RelayCommand(Save);
            ReloadCommand = new RelayCommand(Reload);
            ResetDefaultsCommand = new RelayCommand(ResetDefaults);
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

        private void Save()
        {
            _configService.SaveConfig(_config);
            _changedProperties.Clear();
            HasUnsavedChanges = false;
            StatusMessage = "Saved. Restart the bridge for changes to take effect.";
            OnPropertyChanged(nameof(ChangedProperties));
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
