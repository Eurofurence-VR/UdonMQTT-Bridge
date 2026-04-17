using System.Windows;
using UdonMQTT_Bridge.Services;

namespace UdonMQTT_Bridge.ViewModels
{
    public class MainViewModel : ViewModelBase, IDisposable
    {
        private readonly ConfigService _configService;
        private readonly UdonMQTTService _service;

        public SettingsViewModel Settings { get; }
        public DebugViewModel Debug { get; }

        // ── Process control ───────────────────────────────────────────────────
        private bool _isRunning;
        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (SetField(ref _isRunning, value))
                {
                    StartCommand.RaiseCanExecuteChanged();
                    StopCommand.RaiseCanExecuteChanged();
                }
            }
        }

        private string _bridgeStatus = "Stopped";
        public string BridgeStatus
        {
            get => _bridgeStatus;
            private set => SetField(ref _bridgeStatus, value);
        }

        // ── Commands ──────────────────────────────────────────────────────────
        public RelayCommand StartCommand { get; }
        public RelayCommand StopCommand { get; }

        public MainViewModel()
        {
            _configService = new ConfigService();
            Settings = new SettingsViewModel(_configService);
            var config = Settings.GetConfig();
            Debug = new DebugViewModel(new MetricsService(),
                config.PrometheusMetricsHost, config.PrometheusMetricsPort);

            // Keep Debug endpoint in sync when settings change
            Settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(SettingsViewModel.PrometheusMetricsHost)
                    or nameof(SettingsViewModel.PrometheusMetricsPort))
                {
                    Debug.UpdateEndpoint(Settings.PrometheusMetricsHost, Settings.PrometheusMetricsPort);
                }
            };

            _service = new UdonMQTTService();

            // Wire service events
            _service.LogLine += line => Debug.AddLogLine(line);

            _service.Started += (_, _) => Application.Current.Dispatcher.Invoke(() =>
            {
                IsRunning = true;
                BridgeStatus = "Running";
            });

            _service.Stopped += (_, _) => Application.Current.Dispatcher.Invoke(() =>
            {
                IsRunning = false;
                BridgeStatus = "Stopped";
            });

            StartCommand = new RelayCommand(Start, () => !IsRunning);
            StopCommand  = new RelayCommand(Stop,  () => IsRunning);

            if (config.AutoStartOnLaunch)
                Start();
        }

        private void Start()
        {
            try
            {
                BridgeStatus = "Starting…";
                _service.Start(Settings.GetConfig());
            }
            catch (Exception ex)
            {
                BridgeStatus = $"Failed: {ex.Message}";
            }
        }

        private void Stop()
        {
            BridgeStatus = "Stopping…";
            Task.Run(_service.Stop); // run off the UI thread so Join doesn't block it
        }

        public void Dispose()
        {
            _service.Dispose();
            Debug.Dispose();
        }
    }
}
