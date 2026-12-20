using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using UdonMQTT_Bridge.Services;

namespace UdonMQTT_Bridge.ViewModels
{
    public class DebugViewModel : ViewModelBase, IDisposable
    {
        private readonly Func<bool> _isBridgeRunning;
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _logTimer;
        private const int MaxLogLines = 500;

        // Console lines arrive on worker threads at message rate (two per forwarded message with
        // DebugMode on); the UI takes them in batches so the dispatcher sees a few operations per
        // second instead of one per line.
        private readonly ConcurrentQueue<string> _pendingLog = new();
        private static readonly TimeSpan LogFlushInterval = TimeSpan.FromMilliseconds(250);

        // Text layout of a multi-KB line costs the UI thread on every rebuild of the view; the
        // log file keeps the full line.
        private const int MaxDisplayChars = 400;

        // Last-PING staleness threshold for the UI highlight only — the engine-side
        // disconnect decision uses Config.PingTimeoutSeconds.
        private const int LastPingStaleSeconds = 35;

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

        private long _worldBadlines;
        public long WorldBadlines { get => _worldBadlines; private set => SetField(ref _worldBadlines, value); }

        private long _charsDroppedQuota;
        public long CharsDroppedQuota { get => _charsDroppedQuota; private set => SetField(ref _charsDroppedQuota, value); }

        private int _queueDepth;
        public int QueueDepth { get => _queueDepth; private set => SetField(ref _queueDepth, value); }

        private string _lastPingDisplay = "—";
        public string LastPingDisplay { get => _lastPingDisplay; private set => SetField(ref _lastPingDisplay, value); }

        private bool _lastPingStale;
        public bool LastPingStale { get => _lastPingStale; private set => SetField(ref _lastPingStale, value); }

        private double _uptimeSeconds;
        public double UptimeSeconds { get => _uptimeSeconds; private set => SetField(ref _uptimeSeconds, value); }

        // ── World subscriptions ───────────────────────────────────────────────
        public ObservableCollection<WorldSubscription> WorldSubscriptions { get; } = new();
        private string _worldSubscriptionsFingerprint = "";

        private bool _hasSubscriptions;
        public bool HasSubscriptions { get => _hasSubscriptions; private set => SetField(ref _hasSubscriptions, value); }

        // ── Log ───────────────────────────────────────────────────────────────
        public LogLineCollection LogLines { get; } = new();
        public ICollectionView LogLinesView { get; }

        private string _logFilter = "";
        public string LogFilter
        {
            get => _logFilter;
            set
            {
                if (SetField(ref _logFilter, value))
                    LogLinesView.Refresh();
            }
        }

        private bool _autoScroll = true;
        public bool AutoScroll { get => _autoScroll; set => SetField(ref _autoScroll, value); }

        // ── Commands ──────────────────────────────────────────────────────────
        public RelayCommand ClearLogCommand { get; }
        public RelayCommand RefreshNowCommand { get; }
        public RelayCommand CopyLogCommand { get; }
        public RelayCommand OpenLogFolderCommand { get; }

        public DebugViewModel(Func<bool> isBridgeRunning)
        {
            _isBridgeRunning = isBridgeRunning;

            LogLinesView = CollectionViewSource.GetDefaultView(LogLines);
            LogLinesView.Filter = o =>
                string.IsNullOrEmpty(_logFilter) ||
                (o as string)?.Contains(_logFilter, StringComparison.OrdinalIgnoreCase) == true;

            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            _timer.Tick += (_, _) => RefreshMetrics();
            _timer.Start();

            _logTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = LogFlushInterval };
            _logTimer.Tick += (_, _) => FlushLog();
            _logTimer.Start();

            ClearLogCommand = new RelayCommand(() => LogLines.Clear());
            RefreshNowCommand = new RelayCommand(RefreshMetrics);
            CopyLogCommand = new RelayCommand(CopyLog);
            OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        }

        /// <summary>Called by MainViewModel when the bridge emits a console line; any thread.</summary>
        public void AddLogLine(string line)
        {
            if (line.Length > MaxDisplayChars)
                line = line.Substring(0, MaxDisplayChars) + $"... ({line.Length} chars)";
            _pendingLog.Enqueue(line);
            // a UI thread that cannot keep up keeps only what the view would show
            while (_pendingLog.Count > MaxLogLines && _pendingLog.TryDequeue(out _)) { }
        }

        private void FlushLog()
        {
            if (_pendingLog.IsEmpty) return;
            var batch = new List<string>();
            while (_pendingLog.TryDequeue(out var line)) batch.Add(line);
            LogLines.AppendCapped(batch, MaxLogLines);
        }

        private void CopyLog()
        {
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, LogLines));
            }
            catch { /* clipboard can be locked by another process; non-fatal */ }
        }

        private void OpenLogFolder()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = ConfigService.DataDir,
                    UseShellExecute = true
                });
            }
            catch { /* non-fatal */ }
        }

        private void RefreshMetrics()
        {
            // In-process read: the bridge workers run in this process, so there is no
            // reason to scrape our own HTTP endpoint (which goes dark on a port
            // conflict even though the bridge itself is fine).
            var snap = _isBridgeRunning()
                ? MetricsService.FromInProcess()
                : new MetricsSnapshot { Available = false };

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
            WorldBadlines = snap.WorldBadlines;
            CharsDroppedQuota = snap.KeyboardCharsDroppedQuota;
            QueueDepth = snap.KeyboardQueueDepth;
            UptimeSeconds = snap.ProcessUptimeSeconds;

            if (snap.LastPingUnixSeconds > 0)
            {
                long age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - snap.LastPingUnixSeconds;
                if (age < 0) age = 0;
                LastPingDisplay = age < 120 ? $"{age} s ago" : $"{age / 60} min ago";
                LastPingStale = age > LastPingStaleSeconds;
            }
            else
            {
                LastPingDisplay = "—";
                LastPingStale = false;
            }

            // Rebuild rows only when the subscription membership changed; counter
            // columns update in place via the rows' change notifications, so the
            // table doesn't churn on every tick.
            string fingerprint = string.Join("\n",
                snap.WorldSubscriptions.Select(s => s.ConnectionId + "\t" + s.Topic));
            if (fingerprint != _worldSubscriptionsFingerprint)
            {
                _worldSubscriptionsFingerprint = fingerprint;
                WorldSubscriptions.Clear();
                foreach (var s in snap.WorldSubscriptions)
                    WorldSubscriptions.Add(s);
                HasSubscriptions = WorldSubscriptions.Count > 0;
            }
            else
            {
                // Same membership in the same order (both sides sort by connection ID).
                for (int i = 0; i < WorldSubscriptions.Count; i++)
                {
                    WorldSubscriptions[i].Queued = snap.WorldSubscriptions[i].Queued;
                    WorldSubscriptions[i].Messages = snap.WorldSubscriptions[i].Messages;
                    WorldSubscriptions[i].Bytes = snap.WorldSubscriptions[i].Bytes;
                }
            }
        }

        public void Dispose()
        {
            _timer.Stop();
            _logTimer.Stop();
        }
    }

    /// <summary>
    /// Log buffer that takes a batch of lines with one Reset notification instead of one
    /// Add (and one Remove for the trimmed head) per line.
    /// </summary>
    public sealed class LogLineCollection : ObservableCollection<string>
    {
        public void AppendCapped(IReadOnlyList<string> lines, int max)
        {
            if (lines.Count == 0) return;
            CheckReentrancy();
            int start = Math.Max(0, lines.Count - max);
            for (int i = start; i < lines.Count; i++) Items.Add(lines[i]);
            int excess = Items.Count - max;
            if (excess > 0)
            {
                if (Items is List<string> list) list.RemoveRange(0, excess);
                else for (int i = 0; i < excess; i++) Items.RemoveAt(0);
            }
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
