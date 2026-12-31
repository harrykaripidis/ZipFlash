using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.ViewModels;

namespace ZipFlash.App.Views;

public partial class CreateView : UserControl
{
    private CreateViewModel? _vm;
    private bool _validationShown;

    public CreateView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += (_, _) => Attach(DataContext as CreateViewModel);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Attach(DataContext as CreateViewModel);
        _validationShown = _vm?.HasValidationMessage == true;
        if (_vm is { IsEmpty: true })
        {
            ArchiveNameBox.Focus();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Attach(null);

    private void Attach(CreateViewModel? vm)
    {
        if (ReferenceEquals(_vm, vm)) return;
        if (_vm is not null)
        {
            _vm.FocusNameRequested -= FocusName;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
        }
        _vm = vm;
        if (_vm is not null)
        {
            _vm.FocusNameRequested += FocusName;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Validation banner fades in when it appears (HasValidationMessage is re-raised on every summary
        // refresh, so only a false → true transition animates); the level hint fades when it changes.
        // Opacity-only overlays on base value 1, so they always settle fully visible.
        switch (e.PropertyName)
        {
            case nameof(CreateViewModel.HasValidationMessage):
                var shown = _vm?.HasValidationMessage == true;
                if (shown && !_validationShown)
                    Motion.PlaySlideFade(ValidationPanel, null, durationMs: 200, ease: Motion.CubicOut);
                _validationShown = shown;
                break;
            case nameof(CreateViewModel.SelectedLevelHint):
                Motion.PlaySlideFade(LevelHint, null, durationMs: 180, ease: Motion.QuadOut);
                break;
        }
    }

    private void FocusName()
    {
        ArchiveNameBox.Focus();
        ArchiveNameBox.SelectAll();
    }
}
