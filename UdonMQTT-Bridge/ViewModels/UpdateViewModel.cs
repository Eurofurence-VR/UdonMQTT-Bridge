using System.Diagnostics;
using UdonMQTT_Bridge.Services;

namespace UdonMQTT_Bridge.ViewModels
{
    /// <summary>
    /// Looks for a newer release when the app starts and once a day after that, as long as the
    /// setting is on. The result is shown in the window without a dialog, because the app also
    /// runs on computers nobody sits at.
    /// </summary>
    public sealed class UpdateViewModel : ViewModelBase, IDisposable
    {
        private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);
        // for an app that starts together with Windows, before the network is up
        private static readonly TimeSpan RetryInterval = TimeSpan.FromHours(1);

        private readonly Func<bool> _enabled;
        private readonly CancellationTokenSource _stop = new();
        private bool _checking;

        private string _notice = "";
        /// <summary>Text of the header while a newer version exists, otherwise empty.</summary>
        public string Notice
        {
            get => _notice;
            private set { if (SetField(ref _notice, value)) OnPropertyChanged(nameof(HasUpdate)); }
        }
        public bool HasUpdate => _notice.Length > 0;

        private string _result = $"Version {UpdateChecker.Installed} is installed.";
        /// <summary>Result of the last check.</summary>
        public string Result
        {
            get => _result;
            private set => SetField(ref _result, value);
        }

        public RelayCommand CheckCommand { get; }
        public RelayCommand DownloadCommand { get; }

        public UpdateViewModel(Func<bool> enabled)
        {
            _enabled = enabled;
            CheckCommand = new RelayCommand(async () => await CheckAsync(), () => !_checking);
            DownloadCommand = new RelayCommand(OpenDownloadPage);
            _ = CheckPeriodicallyAsync();
        }

        /// <summary>Checks at once when the setting is turned on, clears the notice when it is turned off.</summary>
        public void OnSettingChanged()
        {
            if (_enabled()) _ = CheckAsync();
            else Notice = "";
        }

        private async Task CheckPeriodicallyAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                bool failed = _enabled() && !await CheckAsync();
                try { await Task.Delay(failed ? RetryInterval : CheckInterval, _stop.Token); }
                catch (OperationCanceledException) { }
            }
        }

        /// <summary>Returns false when GitHub could not be asked.</summary>
        private async Task<bool> CheckAsync()
        {
            if (_checking) return true;
            _checking = true;
            CheckCommand.RaiseCanExecuteChanged();
            Result = "Checking…";
            try
            {
                // off the UI thread: looking up the proxy of the system can block
                var latest = await Task.Run(() => UpdateChecker.GetLatestAsync(_stop.Token));
                bool newer = latest > UpdateChecker.Installed;
                Notice = newer ? $"Version {latest} is available." : "";
                Result = newer
                    ? $"Version {latest} is available, {UpdateChecker.Installed} is installed."
                    : $"Version {UpdateChecker.Installed} is up to date.";
                return true;
            }
            catch (Exception ex)
            {
                Result = $"The check failed: {ex.Message}";
                return false;
            }
            finally
            {
                _checking = false;
                CheckCommand.RaiseCanExecuteChanged();
            }
        }

        private void OpenDownloadPage()
        {
            try
            {
                Process.Start(new ProcessStartInfo(UpdateChecker.DownloadPage) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Result = $"No browser opened ({ex.Message}). The address is {UpdateChecker.DownloadPage}";
            }
        }

        public void Dispose() => _stop.Cancel();
    }
}
