using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ZipFlash.App.Infrastructure;

/// <summary>
/// A rounded gradient tile with a glyph, short format label (ZIP, 7Z, ...) or file-type icon.
/// Used for archive rows, recents, create lists and format cards.
/// </summary>
public sealed class FileTypeBadge : Border
{
    public static readonly DependencyProperty FileNameProperty = DependencyProperty.Register(
        nameof(FileName), typeof(string), typeof(FileTypeBadge), new PropertyMetadata(null, OnVisualChanged));

    public static readonly DependencyProperty IsFolderProperty = DependencyProperty.Register(
        nameof(IsFolder), typeof(bool), typeof(FileTypeBadge), new PropertyMetadata(false, OnVisualChanged));

    public static readonly DependencyProperty BadgeSizeProperty = DependencyProperty.Register(
        nameof(BadgeSize), typeof(double), typeof(FileTypeBadge), new PropertyMetadata(30d, OnVisualChanged));

    private readonly TextBlock _content = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Brushes.White,
        TextAlignment = TextAlignment.Center,
    };

    public FileTypeBadge()
    {
        Child = _content;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        UpdateVisual();
    }

    public string? FileName
    {
        get => (string?)GetValue(FileNameProperty);
        set => SetValue(FileNameProperty, value);
    }

    public bool IsFolder
    {
        get => (bool)GetValue(IsFolderProperty);
        set => SetValue(IsFolderProperty, value);
    }

    public double BadgeSize
    {
        get => (double)GetValue(BadgeSizeProperty);
        set => SetValue(BadgeSizeProperty, value);
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((FileTypeBadge)d).UpdateVisual();

    private void UpdateVisual()
    {
        var size = BadgeSize <= 0 ? 30 : BadgeSize;
        Width = size;
        Height = size;
        CornerRadius = new CornerRadius(size * 0.3);

        var (glyphOrText, isGlyph, brush) = VisualHelpers.BadgeVisual(FileName, IsFolder, size);
        Background = brush;
        _content.Text = glyphOrText;
        if (isGlyph)
        {
            _content.FontFamily = (FontFamily)FindResource("IconFont") ?? new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            _content.FontSize = Math.Round(size * 0.5, 1);
            _content.FontWeight = FontWeights.Normal;
        }
        else
        {
            _content.FontFamily = (FontFamily)FindResource("UiFont") ?? new FontFamily("Segoe UI");
            var length = glyphOrText.Length;
            var scale = length <= 2 ? 0.34 : length == 3 ? 0.28 : 0.24;
            _content.FontSize = Math.Max(8, Math.Round(size * scale, 1));
            _content.FontWeight = FontWeights.Bold;
        }
    }
}
