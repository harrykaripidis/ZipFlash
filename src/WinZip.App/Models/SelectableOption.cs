using WinZip.App.Infrastructure;

namespace WinZip.App.Models;

/// <summary>An option in a segmented control (theme, compression level). Two-way bound to IsSelected.</summary>
public sealed class SelectableOption : ObservableObject
{
    private bool _isSelected;

    public SelectableOption(string value, string label, string? hint = null)
    {
        Value = value;
        Label = label;
        Hint = hint ?? string.Empty;
    }

    public string Value { get; }
    public string Label { get; }
    public string Hint { get; }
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
