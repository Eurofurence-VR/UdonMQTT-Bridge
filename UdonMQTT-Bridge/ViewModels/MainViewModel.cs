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
        public UpdateViewModel Update { get; }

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
                    SaveAndRestartCommand.RaiseCanExecuteChanged();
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
        public RelayCommand SaveAndRestartCommand { get; }

        public MainViewModel()
        {
            _configService = new ConfigService();
            Settings = new SettingsViewModel(_configService);
            var config = Settings.GetConfig();

            _service = new UdonMQTTService();
            Debug = new DebugViewModel(() => _service.IsRunning);
            Update = new UpdateViewModel(() => Settings.CheckForUpdates);
            Settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SettingsViewModel.CheckForUpdates)) Update.OnSettingChanged();
            };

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
            SaveAndRestartCommand = new RelayCommand(SaveAndRestart, () => IsRunning);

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

        private async void SaveAndRestart()
        {
            Settings.Save();
            BridgeStatus = "Restarting…";
            await Task.Run(_service.Stop);
            Start();
        }

        public void Dispose()
        {
            _service.Dispose();
            Debug.Dispose();
            Update.Dispose();
        }
    }
}
