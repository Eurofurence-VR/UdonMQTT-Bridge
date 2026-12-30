using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using UdonMQTT_Bridge.ViewModels;

namespace UdonMQTT_Bridge
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm;
        private readonly Services.TrayIcon _tray;

        public MainWindow()
        {
            InitializeComponent();

            _vm = new MainViewModel();
            DataContext = _vm;

            // Initialise PasswordBox from loaded config (unhook handler to avoid spurious Dirty() call)
            SettingsPasswordBox.PasswordChanged -= SettingsPasswordBox_PasswordChanged;
            SettingsPasswordBox.Password = _vm.Settings.Password;
            SettingsPasswordBox.PasswordChanged += SettingsPasswordBox_PasswordChanged;

            // Pull PasswordBox value back from VM when settings are reloaded or reset. Setting the box
            // raises PasswordChanged even for the same text, so both directions only pass on a different value.
            _vm.Settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(_vm.Settings.Password) && SettingsPasswordBox.Password != _vm.Settings.Password)
                    SettingsPasswordBox.Password = _vm.Settings.Password;
            };

            // Wire auto-scroll: whenever a batch of log lines lands, scroll to the bottom
            _vm.Debug.LogLines.CollectionChanged += OnLogLinesChanged;

            _tray = new Services.TrayIcon(this, _vm);
        }

        private ScrollViewer? _logScrollViewer;

        private ScrollViewer? LogScrollViewer
        {
            get
            {
                if (_logScrollViewer == null)
                {
                    LogItemsControl.ApplyTemplate();
                    _logScrollViewer = LogItemsControl.Template?.FindName("LogScrollViewer", LogItemsControl) as ScrollViewer;
                }
                return _logScrollViewer;
            }
        }

        private void OnLogLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (!_vm.Debug.AutoScroll) return;
            // batches arrive as one Reset; Add covers single appends
            if (e.Action != NotifyCollectionChangedAction.Add && e.Action != NotifyCollectionChangedAction.Reset) return;
            var scroll = LogScrollViewer;
            if (scroll == null) return;

            // Scroll to the bottom on the next render pass
            scroll.Dispatcher.InvokeAsync(
                () => scroll.ScrollToBottom(),
                System.Windows.Threading.DispatcherPriority.Background);
        }

        private void SettingsPasswordBox_PasswordChanged(object _, RoutedEventArgs __)
        {
            if (_vm.Settings.Password != SettingsPasswordBox.Password)
                _vm.Settings.Password = SettingsPasswordBox.Password;
        }

        // ── Title bar ─────────────────────────────────────────────────────────
        private const int DwmWindowCornerPreference = 33;
        private const int DwmDoNotRound = 1;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private void Window_SourceInitialized(object sender, EventArgs e)
        {
            int corners = DwmDoNotRound;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DwmWindowCornerPreference, ref corners, sizeof(int));
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            bool maximized = WindowState == WindowState.Maximized;
            // a maximized window with its own frame reaches over the screen edge by the resize border
            Frame.Margin = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness();
            // Marlett: 1 = maximize, 2 = restore
            MaximizeButton.Content = maximized ? "2" : "1";
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Maximize_Click(object sender, RoutedEventArgs e)
            => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_Closed(object sender, EventArgs e)
        {
            _tray.Dispose();
            _vm.Dispose();
        }
    }
}
