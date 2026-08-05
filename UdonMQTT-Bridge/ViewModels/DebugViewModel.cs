using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using UdonMQTT_Bridge.Services;

namespace UdonMQTT_Bridge.ViewModels
{
    public class DebugViewModel : ViewModelBase, IDisposable
    {
        private readonly MetricsService _metricsService;
        private readonly DispatcherTimer _timer;
        private string _metricsHost;
        private int _metricsPort;
        private const int MaxLogLines = 500;

        // ── Availability ──────────────────────────────────────────────────────
        private bool _metricsAvailable;
        public bool MetricsAvailable
        {
            get => _metricsAvailable;
            private set => SetField(ref _metricsAvailable, value);
        }

        // ── Status gauges ─────────────────────────────────────────────────────
        private bool _mqttConnected;
        public bool MqttConnected { get => _mqttConnected; private set => SetField(ref _mqttConnected, value); }

        private bool _vrchatStarted;
        public bool VrchatStarted { get => _vrchatStarted; private set => SetField(ref _vrchatStarted, value); }

        private bool _windowFound;
        public bool WindowFound { get => _windowFound; private set => SetField(ref _windowFound, value); }

        private bool _logfileFound;
        public bool LogfileFound { get => _logfileFound; private set => SetField(ref _logfileFound, value); }

        private bool _worldConnected;
        public bool WorldConnected { get => _worldConnected; private set => SetField(ref _worldConnected, value); }

        // ── Counters ──────────────────────────────────────────────────────────
        private long _messagesPublished;
        public long MessagesPublished { get => _messagesPublished; private set => SetField(ref _messagesPublished, value); }

        private long _messagesReceived;
        public long MessagesReceived { get => _messagesReceived; private set => SetField(ref _messagesReceived, value); }

        private long _connectionChanges;
        public long ConnectionChanges { get => _connectionChanges; private set => SetField(ref _connectionChanges, value); }

        private int _subscriptions;
        public int Subscriptions { get => _subscriptions; private set => SetField(ref _subscriptions, value); }

        private long _keyboardStringsSent;
        public long KeyboardStringsSent { get => _keyboardStringsSent; private set => SetField(ref _keyboardStringsSent, value); }

        private long _logLinesProcessed;
        public long LogLinesProcessed { get => _logLinesProcessed; private set => SetField(ref _logLinesProcessed, value); }

        private long _errors;
        public long Errors { get => _errors; private set => SetField(ref _errors, value); }

        private long _dropped;
        public long MessagesDropped { get => _dropped; private set => SetField(ref _dropped, value); }

        private double _uptimeSeconds;
        public double UptimeSeconds { get => _uptimeSeconds; private set => SetField(ref _uptimeSeconds, value); }

        // ── World subscriptions ───────────────────────────────────────────────
        public ObservableCollection<WorldSubscription> WorldSubscriptions { get; } = new();
        private string _worldSubscriptionsFingerprint = "";

        private bool _hasSubscriptions;
        public bool HasSubscriptions { get => _hasSubscriptions; private set => SetField(ref _hasSubscriptions, value); }

        // ── Log ───────────────────────────────────────────────────────────────
        public ObservableCollection<string> LogLines { get; } = new();

        private bool _autoScroll = true;
        public bool AutoScroll { get => _autoScroll; set => SetField(ref _autoScroll, value); }

        // ── Commands ──────────────────────────────────────────────────────────
        public RelayCommand ClearLogCommand { get; }
        public RelayCommand RefreshNowCommand { get; }

        public DebugViewModel(MetricsService metricsService, string metricsHost, int metricsPort)
        {
            _metricsService = metricsService;
            _metricsHost = metricsHost;
            _metricsPort = metricsPort;

            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            _timer.Tick += async (_, _) => await RefreshMetricsAsync();
            _timer.Start();

            ClearLogCommand = new RelayCommand(() => LogLines.Clear());
            RefreshNowCommand = new RelayCommand(async () => await RefreshMetricsAsync());
        }

        /// <summary>Called by MainViewModel when the bridge emits a console line.</summary>
        public void AddLogLine(string line)
        {
            Application.Current.Dispatcher.InvokeAsync(() =>
            {
                LogLines.Add(line);
                while (LogLines.Count > MaxLogLines)
                    LogLines.RemoveAt(0);
            });
        }

        /// <summary>Updates the Prometheus endpoint when settings are saved.</summary>
        public void UpdateEndpoint(string host, int port)
        {
            _metricsHost = host;
            _metricsPort = port;
        }

        private async Task RefreshMetricsAsync()
        {
            var snap = await _metricsService.FetchAsync(_metricsHost, _metricsPort).ConfigureAwait(false);

            Application.Current.Dispatcher.Invoke(() =>
            {
                MetricsAvailable = snap.Available;
                if (!snap.Available) return;

                MqttConnected = snap.MqttConnected;
                VrchatStarted = snap.VrchatStarted;
                WindowFound = snap.WindowFound;
                LogfileFound = snap.LogfileFound;
                WorldConnected = snap.WorldConnected;
                MessagesPublished = snap.MqttMessagesPublished;
                MessagesReceived = snap.MqttMessagesReceived;
                ConnectionChanges = snap.MqttConnectionChanges;
                Subscriptions = snap.MqttSubscriptions;
                KeyboardStringsSent = snap.KeyboardStringsSent;
                LogLinesProcessed = snap.LogLinesProcessed;
                Errors = snap.Errors;
                MessagesDropped = snap.MessagesDroppedOversized;
                UptimeSeconds = snap.ProcessUptimeSeconds;

                // Only rebuild the subscription list when it actually changed (avoids flicker)
                string fingerprint = string.Join("\n", snap.WorldSubscriptions.Select(s => s.ConnectionId + "\t" + s.Topic));
                if (fingerprint != _worldSubscriptionsFingerprint)
                {
                    _worldSubscriptionsFingerprint = fingerprint;
                    WorldSubscriptions.Clear();
                    foreach (var s in snap.WorldSubscriptions)
                        WorldSubscriptions.Add(s);
                    HasSubscriptions = WorldSubscriptions.Count > 0;
                }
            });
        }

        public void Dispose() => _timer.Stop();
    }
}
