using System.Windows;
using ZipFlash.App.Models;
using ZipFlash.App.Views.Dialogs;
using ZipFlash.Core;

namespace ZipFlash.App.Services;

/// <summary>Shows the custom ZipFlash dialogs, owned by the main window.</summary>
public sealed class DialogService
{
    private static Window? Owner
    {
        get
        {
            var main = Application.Current?.MainWindow;
            return main is { IsLoaded: true, IsVisible: true } ? main : null;
        }
    }

    public string? PromptPassword(string archiveName, bool retry = false, string? errorMessage = null)
    {
        var dialog = new PasswordDialog(archiveName, retry, errorMessage) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Password : null;
    }

    public ExtractDialogResult? PromptExtract(ExtractDialogRequest request)
    {
        var dialog = new ExtractDialog(request) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    public bool Confirm(string title, string message, string confirmText, bool danger = false, string? detail = null)
    {
        var dialog = new ConfirmDialog(title, message, detail, confirmText, danger) { Owner = Owner };
        return dialog.ShowDialog() == true;
    }

    public void ShowMessage(string title, string message, MessageKind kind = MessageKind.Info)
    {
        // Messages coming from ZipFlash.Core exceptions are authored in English; translate the known ones.
        var dialog = new MessageDialog(title, Loc.Core(message) ?? message, kind) { Owner = Owner };
        dialog.ShowDialog();
    }

    /// <summary>Shows the interactive update dialog. Returns true when the user chose to install and restart.</summary>
    public bool ShowUpdate(UpdateInfo update, UpdateService service, bool isPortable, string currentVersion)
    {
        var dialog = new UpdateDialog(update, service, isPortable, currentVersion) { Owner = Owner };
        dialog.ShowDialog();
        return dialog.InstallRequested;
    }
}
