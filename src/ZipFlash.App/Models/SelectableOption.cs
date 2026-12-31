using ZipFlash.App.Infrastructure;

namespace ZipFlash.App.Models;

/// <summary>An option in a segmented control (theme, compression level). Two-way bound to IsSelected.</summary>
public sealed class SelectableOption : ObservableObject
{
    private bool _isSelected;

    public SelectableOption(string value, string label, string? hint = null, string? automationName = null)
    {
        Value = value;
        Label = label;
        Hint = hint ?? string.Empty;
        AutomationName = string.IsNullOrEmpty(automationName) ? label : automationName;
    }

    public string Value { get; }
    public string Label { get; }
    public string Hint { get; }
    /// <summary>Accessible name announced by screen readers / UIA; defaults to <see cref="Label"/>.</summary>
    public string AutomationName { get; }
    public Action<SelectableOption>? Selected { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value) Selected?.Invoke(this);
        }
    }

    public void SetSelectedSilently(bool value)
    {
        if (_isSelected == value) return;
        _isSelected = value;
        OnPropertyChanged(nameof(IsSelected));
    }
}

/// <summary>Simple value/label pair used by combo boxes.</summary>
public sealed record ChoiceItem(string Value, string Label, string? Hint = null)
{
    public override string ToString() => Label;
}
