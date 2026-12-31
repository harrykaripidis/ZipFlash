using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using ZipFlash.App.Models;
using ZipFlash.Core;

namespace ZipFlash.App.Views.Dialogs;

public partial class ExtractDialog : Window
{
    private readonly ExtractDialogRequest _request;

    public ExtractDialog(ExtractDialogRequest request)
    {
        _request = request;
        InitializeComponent();

        TitleText.Text = request.IsSelection ? Loc.T("L.Extract.TitleSelection") : Loc.T("L.Extract.TitleArchive");
        SubtitleText.Text = request.IsSelection
            ? Loc.F("L.Extract.SubtitleSelection", Loc.Count(request.ItemCount, "Item"), request.ArchiveName)
            : request.ArchiveName;

        DestinationBox.Text = request.DefaultDestination;

        OverwriteCombo.ItemsSource = new List<ChoiceItem>
        {
            new("overwrite", Loc.T("L.Overwrite.Overwrite")),
            new("skip", Loc.T("L.Overwrite.Skip")),
            new("rename", Loc.T("L.Overwrite.Rename")),
        };
        OverwriteCombo.SelectedValue = request.DefaultOverwrite switch
        {
            OverwriteMode.Skip => "skip",
            OverwriteMode.AutoRename => "rename",
            _ => "overwrite",
        };

        if (request.IsEncrypted)
        {
            PasswordInput.Password = request.KnownPassword ?? string.Empty;
            PasswordHint.Visibility = Visibility.Visible;
            PasswordHint.Text = Loc.T("L.Extract.PasswordHint");
        }
        else
        {
            PasswordPanel.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(request.ErrorMessage))
            ShowError(request.ErrorMessage);

        Loaded += (_, _) =>
        {
            DestinationBox.Focus();
            DestinationBox.SelectAll();
        };
    }

    public ExtractDialogResult? Result { get; private set; }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); } catch (InvalidOperationException) { /* ignore */ }
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Loc.T("L.Dialog.ChooseDestinationFolder") };
        try
        {
            var current = DestinationBox.Text.Trim();
            if (Directory.Exists(current)) dialog.InitialDirectory = current;
        }
        catch { /* ignore */ }

        if (dialog.ShowDialog(this) == true)
        {
            DestinationBox.Text = dialog.FolderName;
            HideError();
        }
    }

    private void OnExtractClick(object sender, RoutedEventArgs e)
    {
        var destination = DestinationBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(destination))
        {
            ShowError(Loc.T("L.Extract.ErrorNoDestination"));
            DestinationBox.Focus();
            return;
        }

        try
        {
            if (!Path.IsPathFullyQualified(destination))
            {
                ShowError(Loc.T("L.Extract.ErrorNotFullPath"));
                DestinationBox.Focus();
                return;
            }
            destination = Path.GetFullPath(destination);
        }
        catch (Exception)
        {
            ShowError(Loc.T("L.Extract.ErrorInvalidPath"));
            DestinationBox.Focus();
            return;
        }

        if (File.Exists(destination))
        {
            ShowError(Loc.T("L.Extract.ErrorDestinationIsFile"));
            return;
        }

        string? password = null;
        if (_request.IsEncrypted)
        {
            password = PasswordInput.Password;
            if (string.IsNullOrEmpty(password))
            {
                ShowError(Loc.T("L.Extract.ErrorEnterPassword"));
                PasswordInput.Focus();
                return;
            }
        }

        Result = new ExtractDialogResult
        {
            Destination = destination,
            Overwrite = (OverwriteCombo.SelectedValue as string) switch
            {
                "skip" => OverwriteMode.Skip,
                "rename" => OverwriteMode.AutoRename,
                _ => OverwriteMode.Overwrite,
            },
            Password = password,
            OpenFolderAfter = OpenAfterCheck.IsChecked == true,
        };

        DialogResult = true;
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void HideError()
    {
        ErrorPanel.Visibility = Visibility.Collapsed;
        ErrorText.Text = string.Empty;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
        Close();
    }
}
