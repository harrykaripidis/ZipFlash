using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.ViewModels;

namespace ZipFlash.App.Views;

public partial class ArchiveView : UserControl
{
    private ArchiveViewModel? _vm;
    private readonly Dictionary<string, TextBlock> _arrows = new();
    private readonly Dictionary<GridViewColumn, (string Key, string TitleKey, bool RightAligned)> _columns = new();
    private bool _headersBuilt;

    public ArchiveView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += (_, _) => Attach(DataContext as ArchiveViewModel);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_headersBuilt) BuildHeaders();
        Attach(DataContext as ArchiveViewModel);
        UpdateArrows();
        PlayListEntrance();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateNameColumnWidth));
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Attach(null);

    private void Attach(ArchiveViewModel? vm)
    {
        if (ReferenceEquals(_vm, vm)) return;

        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.SortChanged -= UpdateArrows;
        }

        _vm = vm;

        if (_vm is not null)
        {
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.SortChanged += UpdateArrows;
        }

        if (FilesList.ContextMenu is not null) FilesList.ContextMenu.DataContext = _vm;
        UpdateArrows();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ArchiveViewModel.CurrentFolder) or nameof(ArchiveViewModel.VisibleEntries))
            ScrollListToTop();
        if (e.PropertyName is nameof(ArchiveViewModel.VisibleEntries) or nameof(ArchiveViewModel.IsEmpty))
            PlayListEntrance();
    }

    /// <summary>
    /// Whole-list entrance (fade + 8px rise, 200 ms) when the archive or folder changes, and a matching
    /// fade for the empty state. Base values are the resting state, so interrupting a running entrance
    /// simply restarts it – the list (or empty state) can never stay hidden.
    /// </summary>
    private void PlayListEntrance()
    {
        if (!Motion.Enabled) return;
        if (_vm?.IsEmpty == true)
            Motion.PlaySlideFade(EmptyState, EmptyStateShift, fromY: 6, durationMs: 200, ease: Motion.CubicOut);
        else
            Motion.PlaySlideFade(FilesList, FilesShift, fromY: 8, durationMs: 200, ease: Motion.CubicOut);
    }

    private void ScrollListToTop()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            var viewer = FindDescendant<ScrollViewer>(FilesList);
            viewer?.ScrollToTop();
        }));
    }

    // ------------------------------------------------------------ column headers

    private void BuildHeaders()
    {
        _columns[ColName] = ("Name", "L.Archive.Column.Name", false);
        _columns[ColSize] = ("Size", "L.Archive.Column.Size", true);
        _columns[ColPacked] = ("Packed", "L.Archive.Column.Packed", true);
        _columns[ColRatio] = ("Saved", "L.Archive.Column.Saved", true);
        _columns[ColModified] = ("Modified", "L.Archive.Column.Modified", false);

        foreach (var (column, info) in _columns)
        {
            var panel = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
            // Right-aligned headers must mirror the cells' 10px right margin inside the column.
            if (info.RightAligned) panel.Width = column.Width - 20;

            var stack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = info.RightAligned ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
            stack.Children.Add(new TextBlock { Text = Loc.T(info.TitleKey), VerticalAlignment = VerticalAlignment.Center });

            var arrow = new TextBlock
            {
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 9.5,
                Margin = new Thickness(6, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Text = string.Empty,
            };
            arrow.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            stack.Children.Add(arrow);

            panel.Children.Add(stack);
            column.Header = panel;
            _arrows[info.Key] = arrow;
        }

        _headersBuilt = true;
    }

    private void UpdateArrows()
    {
        if (!_headersBuilt) return;
        foreach (var (key, arrow) in _arrows)
        {
            if (_vm is null)
            {
                arrow.Text = string.Empty;
                continue;
            }
            arrow.Text = key == _vm.SortColumn ? (_vm.SortAscending ? "\uE70E" : "\uE70D") : string.Empty;
        }
    }

    private void OnColumnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var header = FindAncestor<GridViewColumnHeader>(e.OriginalSource as DependencyObject);
        if (header?.Column is null || !_columns.TryGetValue(header.Column, out var info)) return;
        _vm.SortBy(info.Key);
        UpdateArrows();
        e.Handled = true;
    }

    private void OnListSizeChanged(object sender, SizeChangedEventArgs e) => UpdateNameColumnWidth();

    private void UpdateNameColumnWidth()
    {
        var available = FilesList.ActualWidth;
        if (double.IsNaN(available) || available <= 0) return;

        var fixedWidth = ColSize.Width + ColPacked.Width + ColRatio.Width + ColModified.Width;
        ColName.Width = Math.Max(250, available - fixedWidth - 34);
    }

    // ------------------------------------------------------------ row interaction

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm is null) return;
        _vm.UpdateSelection(FilesList.SelectedItems.OfType<ArchiveRowVm>());
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _vm is null) return;
        var item = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is ArchiveRowVm row)
        {
            _ = _vm.OpenRowAsync(row);
            e.Handled = true;
        }
    }

    private void OnListRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null) return;
        var item = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
        if (item is null) return;
        if (!item.IsSelected)
        {
            FilesList.SelectedItems.Clear();
            item.IsSelected = true;
        }
        FilesList.Focus();
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;

        switch (e.Key)
        {
            case Key.Enter:
                _ = _vm.OpenSelectedAsync();
                e.Handled = true;
                break;
            case Key.Delete:
                if (_vm.DeleteSelectedCommand.CanExecute(null))
                {
                    _vm.DeleteSelectedCommand.Execute(null);
                    e.Handled = true;
                }
                break;
            case Key.Back:
                if (_vm.UpCommand.CanExecute(null))
                {
                    _vm.UpCommand.Execute(null);
                    e.Handled = true;
                }
                break;
            case Key.F5:
                if (_vm.RefreshCommand.CanExecute(null)) _vm.RefreshCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.A when Keyboard.Modifiers == ModifierKeys.Control:
                FilesList.SelectAll();
                e.Handled = true;
                break;
        }
    }

    // ------------------------------------------------------------ context menu

    private void OnMenuOpenClick(object sender, RoutedEventArgs e)
    {
        if (_vm is not null) _ = _vm.OpenSelectedAsync();
    }

    private void OnMenuExtractClick(object sender, RoutedEventArgs e)
    {
        if (_vm?.ExtractSelectedCommand.CanExecute(null) == true) _vm.ExtractSelectedCommand.Execute(null);
    }

    private void OnMenuCopyPathClick(object sender, RoutedEventArgs e)
    {
        if (_vm?.CopyPathCommand.CanExecute(null) == true) _vm.CopyPathCommand.Execute(null);
    }

    private void OnMenuDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_vm?.DeleteSelectedCommand.CanExecute(null) == true) _vm.DeleteSelectedCommand.Execute(null);
    }

    // ------------------------------------------------------------ visual tree helpers

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = current is Visual or Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject? current) where T : DependencyObject
    {
        if (current is null) return null;
        var count = VisualTreeHelper.GetChildrenCount(current);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(current, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }
}
