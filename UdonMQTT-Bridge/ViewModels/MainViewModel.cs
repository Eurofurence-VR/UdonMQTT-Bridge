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

        // ── Ingress transport (switchable while running, keeps the world session) ──
        public IReadOnlyList<string> IngressModes { get; } =
            UdonMQTT.BuildFeatures.KeyboardIngress ? new[] { "keyboard", "midi" } : new[] { "midi" };

        /// <summary>False in the default build: no keyboard ingress, the header shows MIDI without a selector.</summary>
        public bool KeyboardIngressBuilt => UdonMQTT.BuildFeatures.KeyboardIngress;

        private string _ingressMode = "midi";
        public string IngressMode
        {
            get => _ingressMode;
            set
            {
                if (value == null || !SetField(ref _ingressMode, value)) return;
                if (_service.IsRunning) _service.SetIngressMode(value);
                PersistIngressMode(value);
            }
        }

        // Saves only IngressMode to disk, so pending edits in the settings tab stay unsaved.
        private void PersistIngressMode(string mode)
        {
            try
            {
                var disk = new UdonMQTT.Config().LoadOrCreateConfig(ConfigService.ConfigFilePath);
                if (disk.IngressMode == mode) return;
                disk.IngressMode = mode;
                disk.SaveConfig(disk, ConfigService.ConfigFilePath);
                Settings.SyncIngressMode(mode);
            }
            catch (Exception ex)
            {
                BridgeStatus = $"Could not save the ingress mode: {ex.Message}";
            }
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

            // Wire service events
            _service.LogLine += line => Debug.AddLogLine(line);
            _ingressMode = config.UsesMidiIngress ? "midi" : "keyboard";
            _service.IngressModeChanged += (mode, automatic) => Application.Current.Dispatcher.Invoke(() =>
            {
                // a remote switch (MQTT) lands here too and is kept; the MIDI fallback is shown, not saved
                if (SetField(ref _ingressMode, mode, nameof(IngressMode)) && !automatic) PersistIngressMode(mode);
            });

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
        }
    }
}
