using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ZipFlash.App.Views.Dialogs;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string? detail, string confirmText, bool danger)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        if (string.IsNullOrWhiteSpace(detail))
        {
            DetailText.Visibility = Visibility.Collapsed;
        }
        else
        {
            DetailText.Text = detail;
        }

        if (danger)
        {
            KindIcon.Text = "\uE7BA";
            KindIcon.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            IconTile.SetResourceReference(Border.BackgroundProperty, "DangerSoft");
            ConfirmButton.Style = (Style)FindResource("DangerButton");
        }
        else
        {
            KindIcon.Text = "\uE946";
            KindIcon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            IconTile.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
        }

        ConfirmButton.Content = confirmText;
        Loaded += (_, _) => ConfirmButton.Focus();
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); } catch (InvalidOperationException) { /* ignore */ }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
