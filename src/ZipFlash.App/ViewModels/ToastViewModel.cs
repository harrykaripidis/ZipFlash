using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.Models;

namespace ZipFlash.App.ViewModels;

/// <summary>A transient notification shown in the bottom-right corner.</summary>
public sealed class ToastViewModel : ObservableObject
{
    private readonly DispatcherTimer _timer;
    private bool _isVisible;
    private string _message = string.Empty;
    private string _detail = string.Empty;
    private string _glyph = string.Empty;
    private Brush _accentBrush = Brushes.DodgerBlue;
    private string _actionText = string.Empty;
    private bool _hasAction;

    public ToastViewModel()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => Hide();
        CloseCommand = new RelayCommand(Hide);
        RunActionCommand = new RelayCommand(RunAction);
    }

    public bool IsVisible { get => _isVisible; private set => SetProperty(ref _isVisible, value); }
    public string Message { get => _message; private set => SetProperty(ref _message, value); }
    public string Detail { get => _detail; private set => SetProperty(ref _detail, value); }
    public string Glyph { get => _glyph; private set => SetProperty(ref _glyph, value); }
    public Brush AccentBrush { get => _accentBrush; private set => SetProperty(ref _accentBrush, value); }
    public string ActionText { get => _actionText; private set => SetProperty(ref _actionText, value); }
    public bool HasAction { get => _hasAction; private set => SetProperty(ref _hasAction, value); }

    public ICommand CloseCommand { get; }
    public ICommand RunActionCommand { get; }

    private Action? _action;

    public void Show(MessageKind kind, string message, string? detail = null, string? actionText = null, Action? action = null)
    {
        var (glyph, key) = kind switch
        {
            MessageKind.Success => ("\uE930", "Success"),
            MessageKind.Warning => ("\uE7BA", "Warning"),
            MessageKind.Error => ("\uE783", "Danger"),
            _ => ("\uE946", "Accent"),
        };

        _action = action;
        Message = message;
        Detail = detail ?? string.Empty;
        Glyph = glyph;
        AccentBrush = Application.Current?.TryFindResource(key) as Brush ?? Brushes.DodgerBlue;
        ActionText = actionText ?? string.Empty;
        HasAction = action is not null && !string.IsNullOrEmpty(actionText);
        IsVisible = true;

        _timer.Stop();
        _timer.Interval = TimeSpan.FromSeconds(HasAction ? 9 : 4.5);
        _timer.Start();
    }

    public void Hide()
    {
        _timer.Stop();
        IsVisible = false;
        _action = null;
    }

    private void RunAction()
    {
        var action = _action;
        Hide();
        action?.Invoke();
    }
}
