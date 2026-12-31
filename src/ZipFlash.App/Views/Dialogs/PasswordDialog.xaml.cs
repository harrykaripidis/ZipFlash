using System.Windows;
using System.Windows.Input;

namespace ZipFlash.App.Views.Dialogs;

public partial class PasswordDialog : Window
{
    public PasswordDialog(string archiveName, bool retry, string? errorMessage)
    {
        InitializeComponent();
        SubtitleText.Text = retry
            ? Loc.F("L.Password.SubtitleRetry", archiveName)
            : Loc.F("L.Password.Subtitle", archiveName);

        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            ErrorText.Text = errorMessage;
            ErrorText.Visibility = Visibility.Visible;
        }

        Loaded += (_, _) => PwBox.Focus();
    }

    public string Password => PwBox.Password;

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); } catch (InvalidOperationException) { /* ignore */ }
    }

    private void OnPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TryAccept();
        }
    }

    private void OnUnlockClick(object sender, RoutedEventArgs e) => TryAccept();

    private void TryAccept()
    {
        if (string.IsNullOrEmpty(PwBox.Password))
        {
            ErrorText.Text = Loc.T("L.Password.ErrorEmpty");
            ErrorText.Visibility = Visibility.Visible;
            PwBox.Focus();
            return;
        }
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
