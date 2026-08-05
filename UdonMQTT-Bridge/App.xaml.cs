using System.Windows;
using UdonMQTT_Bridge.Services;

namespace UdonMQTT_Bridge
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            var options = CommandLineOptions.Parse(e.Args);

            if (options.Error != null)
            {
                CommandLineOptions.ShowMessage(
                    options.Error + Environment.NewLine + Environment.NewLine + CommandLineOptions.BuildUsage());
                ExitImmediately(1);
            }

            if (options.ShowHelp)
            {
                CommandLineOptions.ShowMessage(CommandLineOptions.BuildUsage());
                ExitImmediately(0);
            }

            if (options.ShowVersion)
            {
                CommandLineOptions.ShowMessage(CommandLineOptions.VersionString);
                ExitImmediately(0);
            }

            if (options.ConfigDir != null)
            {
                try
                {
                    ConfigService.SetConfigDir(options.ConfigDir);
                }
                catch (Exception ex)
                {
                    CommandLineOptions.ShowMessage($"Cannot use config dir '{options.ConfigDir}': {ex.Message}");
                    ExitImmediately(1);
                }
            }

            ConfigService.SetOverrides(options.Overrides);

            base.OnStartup(e);
        }

        /// <summary>
        /// Terminates before the main window is created. WPF's <see cref="Application.Run"/> still
        /// loads <c>StartupUri</c> (which would construct the view-model and, if configured, auto-start
        /// the bridge) after <see cref="OnStartup"/> returns, so <see cref="Application.Shutdown()"/>
        /// alone is not enough for a CLI-style early exit.
        /// </summary>
        private static void ExitImmediately(int exitCode) => Environment.Exit(exitCode);
    }
}
