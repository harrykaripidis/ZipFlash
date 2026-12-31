using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ZipFlash.App.Models;
using ZipFlash.App.ViewModels;

namespace ZipFlash.App.Views;

public partial class SettingsView : UserControl
{
    private bool _languageReady;

    public SettingsView()
    {
        InitializeComponent();
        // Selection events raised while the page is being built and data-bound are ignored; only
        // changes made after the page has settled (a click, Space/arrow keys or UIA selection) count
        // as the user picking a language.
        Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() => _languageReady = true), DispatcherPriority.ContextIdle);
        Unloaded += (_, _) => _languageReady = false;
    }

    private void OnLanguageChecked(object sender, RoutedEventArgs e)
    {
        if (!_languageReady) return;
        if (DataContext is SettingsViewModel vm && sender is RadioButton { DataContext: SelectableOption option })
            vm.SelectLanguage(option.Value);
    }
}
