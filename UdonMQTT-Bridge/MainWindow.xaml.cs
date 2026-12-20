using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using UdonMQTT_Bridge.ViewModels;

namespace UdonMQTT_Bridge
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm;

        public MainWindow()
        {
            InitializeComponent();

            _vm = new MainViewModel();
            DataContext = _vm;

            // Initialise PasswordBox from loaded config (unhook handler to avoid spurious Dirty() call)
            SettingsPasswordBox.PasswordChanged -= SettingsPasswordBox_PasswordChanged;
            SettingsPasswordBox.Password = _vm.Settings.Password;
            SettingsPasswordBox.PasswordChanged += SettingsPasswordBox_PasswordChanged;

            // Pull PasswordBox value back from VM when settings are reloaded or reset
            _vm.Settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(_vm.Settings.Password))
                    SettingsPasswordBox.Password = _vm.Settings.Password;
            };

            // Wire auto-scroll: whenever a batch of log lines lands, scroll to the bottom
            _vm.Debug.LogLines.CollectionChanged += OnLogLinesChanged;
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
            _vm.Settings.Password = SettingsPasswordBox.Password;
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            _vm.Dispose();
        }
    }
}
