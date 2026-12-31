using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using WinZip.App.Models;
using WinZip.Core;

namespace WinZip.App.Views.Dialogs;

public partial class ExtractDialog : Window
{
    private readonly ExtractDialogRequest _request;

    public ExtractDialog(ExtractDialogRequest request)
    {
        _request = request;
        InitializeComponent();

        TitleText.Text = request.IsSelection ? "Extract selected items" : "Extract archive";
        SubtitleText.Text = request.IsSelection
            ? $"{Formatting.FormatCount(request.ItemCount, "item")} selected in {request.ArchiveName}"
            : request.ArchiveName;

        DestinationBox.Text = request.DefaultDestination;

        OverwriteCombo.ItemsSource = new List<ChoiceItem>
        {
            new("overwrite", "Overwrite existing files"),
            new("skip", "Skip existing files"),
            new("rename", "Auto-rename extracted files"),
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
            PasswordHint.Text = "This archive is encrypted. Enter its password to extract the files.";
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
        var dialog = new OpenFolderDialog { Title = "Choose destination folder" };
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
            ShowError("Choose a destination folder.");
            DestinationBox.Focus();
            return;
        }

        try
        {
            if (!Path.IsPathFullyQualified(destination))
            {
                ShowError("Enter a full folder path, for example C:\\Users\\You\\Downloads\\Archive.");
                DestinationBox.Focus();
                return;
            }
            destination = Path.GetFullPath(destination);
        }
        catch (Exception)
        {
            ShowError("The destination path isn't valid.");
            DestinationBox.Focus();
            return;
        }

        if (File.Exists(destination))
        {
            ShowError("The destination is a file, not a folder. Choose a folder instead.");
            return;
        }

        string? password = null;
        if (_request.IsEncrypted)
        {
            password = PasswordInput.Password;
            if (string.IsNullOrEmpty(password))
            {
                ShowError("Enter the password for this archive.");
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
