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

            // Wire auto-scroll: whenever LogLines changes, scroll to the bottom
            _vm.Debug.LogLines.CollectionChanged += OnLogLinesChanged;
        }

        private void OnLogLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (!_vm.Debug.AutoScroll) return;
            if (e.Action != NotifyCollectionChangedAction.Add) return;

            // Scroll the ScrollViewer to the bottom on next render pass
            LogScrollViewer.Dispatcher.InvokeAsync(
                () => LogScrollViewer.ScrollToBottom(),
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
