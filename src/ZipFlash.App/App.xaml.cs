using System.IO;
using System.Windows;
using System.Windows.Threading;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.Models;
using ZipFlash.App.Services;
using ZipFlash.App.ViewModels;
using ZipFlash.App.Views.Dialogs;

namespace ZipFlash.App;

public partial class App : Application
{
    private bool _showingErrorDialog;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SmoothScroll.Register();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogError("AppDomain", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogError("Task", args.Exception);
            args.SetObserved();
        };

        // Headless Shell integration (used by the installer/uninstaller and by advanced users).
        if (TryRunIntegrationCli(e.Args, out var integrationExitCode))
        {
            Shutdown(integrationExitCode);
            return;
        }

        var settingsService = new SettingsService();
        settingsService.Load();

        var main = new MainViewModel(settingsService);
        var window = new MainWindow { DataContext = main };
        MainWindow = window;

        window.Loaded += async (_, _) => await main.InitializeAsync(e.Args);
        window.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        LogError("Dispatcher", e.Exception);

        // If an error dialog itself causes an error we must never recurse into another dialog:
        // that used to overflow the stack. Log it and keep the app alive instead.
        if (_showingErrorDialog) return;

        _showingErrorDialog = true;
        try
        {
            var dialog = new MessageDialog(
                Loc.T("L.Common.SomethingWentWrong"),
                Loc.F("L.App.UnexpectedErrorDetail", Loc.Core(e.Exception.Message) ?? e.Exception.Message),
                MessageKind.Error);
            if (MainWindow is { IsLoaded: true }) dialog.Owner = MainWindow;
            dialog.ShowDialog();
        }
        catch (Exception dialogError)
        {
            LogError("ErrorDialog", dialogError);
        }
        finally
        {
            _showingErrorDialog = false;
        }
    }

    /// <summary>Handles --register-integration / --unregister-integration without showing any window.</summary>
    private static bool TryRunIntegrationCli(string[] args, out int exitCode)
    {
        exitCode = 0;
        var register = args.Any(a => string.Equals(a, "--register-integration", StringComparison.OrdinalIgnoreCase));
        var unregister = args.Any(a => string.Equals(a, "--unregister-integration", StringComparison.OrdinalIgnoreCase));
        if (!register && !unregister) return false;

        try
        {
            var exePath = ShellIntegration.ResolveExecutablePath();
            if (register) ShellIntegration.Install(exePath);
            else ShellIntegration.Uninstall();

            var settingsService = new SettingsService();
            settingsService.Load();
            settingsService.Settings.IntegrationEnabled = register;
            settingsService.Save();
            return true;
        }
        catch (Exception ex)
        {
            LogError("IntegrationCli", ex);
            exitCode = 1;
            return true;
        }
    }

    /// <summary>Writes unexpected errors to %TEMP%\ZipFlash\logs\error.log so they can be reported.</summary>
    public static void LogError(string source, Exception? exception)
    {
        if (exception is null) return;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "ZipFlash", "logs");
            Directory.CreateDirectory(dir);
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {exception}\n\n";
            File.AppendAllText(Path.Combine(dir, "error.log"), line);
        }
        catch
        {
            // Logging must never throw.
        }
    }
}
