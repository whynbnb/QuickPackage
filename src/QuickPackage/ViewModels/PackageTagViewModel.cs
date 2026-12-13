using Avalonia.Media;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>A read-only tag pill shown on package rows and in history lists.</summary>
public sealed class PackageTagViewModel
{
    private static readonly Dictionary<(uint, byte), IBrush> BrushCache = [];

    public PackageTagViewModel(string tag) => Tag = tag;

    public string Tag { get; }

    public bool IsFavorite
        => string.Equals(Tag, PackageTagStore.Favorite, StringComparison.Ordinal);

    public bool IsDesktopApp
        => string.Equals(Tag, PackageTagStore.DesktopApp, StringComparison.Ordinal);

    public bool IsLanguage => PackageLanguages.IsLanguageTag(Tag);

    public string Text => PackageTagStore.DisplayTag(Tag);

    public IBrush Background
    {
        get
        {
            var (r, g, b) = TagColor;
            return Brush(r, g, b, 42);
        }
    }

    public IBrush BorderBrush
    {
        get
        {
            var (r, g, b) = TagColor;
            return Brush(r, g, b, 120);
        }
    }

    public IBrush Foreground
    {
        get
        {
            var (r, g, b) = TagColor;
            return Brush(r, g, b, 255);
        }
    }

    private (byte R, byte G, byte B) TagColor => IsFavorite
        ? ((byte)205, (byte)150, (byte)35)
        : IsDesktopApp
            ? ((byte)66, (byte)150, (byte)112)
            : IsLanguage
                ? ((byte)148, (byte)108, (byte)196)
                : ((byte)90, (byte)124, (byte)188);

    private static IBrush Brush(byte r, byte g, byte b, byte a)
    {
        var key = ((uint)(r << 16 | g << 8 | b), a);
        if (!BrushCache.TryGetValue(key, out var brush))
        {
            brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            BrushCache[key] = brush;
        }
        return brush;
    }
}
