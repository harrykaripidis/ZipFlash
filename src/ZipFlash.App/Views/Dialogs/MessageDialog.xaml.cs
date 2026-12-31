using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ZipFlash.App.Models;

namespace ZipFlash.App.Views.Dialogs;

public partial class MessageDialog : Window
{
    public MessageDialog(string title, string message, MessageKind kind)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;

        var (glyph, colorKey, softKey) = kind switch
        {
            MessageKind.Success => ("\uE930", "Success", "SuccessSoft"),
            MessageKind.Warning => ("\uE7BA", "Warning", "WarningSoft"),
            MessageKind.Error => ("\uE783", "Danger", "DangerSoft"),
            _ => ("\uE946", "Accent", "AccentSoft"),
        };

        KindIcon.Text = glyph;
        KindIcon.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
        IconTile.SetResourceReference(Border.BackgroundProperty, softKey);
        Loaded += (_, _) => OkButton.Focus();
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); } catch (InvalidOperationException) { /* ignore */ }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnOkClick(object sender, RoutedEventArgs e) => Close();
}
