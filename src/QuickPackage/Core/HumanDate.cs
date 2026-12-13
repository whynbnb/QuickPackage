using System.Globalization;

namespace QuickPackage.Core;

/// <summary>
/// Formats timestamps printed by the package managers with the active UI
/// culture. pacman emits C-locale dates ("Sun Dec  7 05:49:54 2025") while
/// dpkg and AppImages store ISO-like values, so both shapes are understood.
/// </summary>
public static class HumanDate
{
    private static readonly string[] KnownFormats =
    [
        "ddd MMM d HH:mm:ss yyyy",
        "ddd MMM dd HH:mm:ss yyyy",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm",
        "yyyy/MM/dd HH:mm:ss",
    ];

    /// <summary>
    /// Parses the timestamp shapes emitted by pacman, dpkg and AppImage
    /// metadata. DateTime.TryParse with the invariant culture does not accept
    /// pacman's C-locale "Sun Dec  7 05:49:54 2025" form, so the exact
    /// patterns are matched first.
    /// </summary>
    public static bool TryParse(string value, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var text = value.Trim();
        return DateTime.TryParseExact(text, KnownFormats, CultureInfo.InvariantCulture,
                   DateTimeStyles.AllowWhiteSpaces, out date)
               || DateTime.TryParse(text, CultureInfo.InvariantCulture,
                   DateTimeStyles.AllowWhiteSpaces, out date);
    }

    /// <summary>
    /// Localizes a raw timestamp. Values that are not a recognizable date are
    /// returned unchanged so an unknown backend format is never hidden.
    /// </summary>
    public static string Format(string value)
        => TryParse(value, out var date)
            ? date.ToString("G", CultureInfo.CurrentCulture)
            : value;

    /// <summary>Localizes just the date part, for compact tags.</summary>
    public static string FormatDate(string value)
        => TryParse(value, out var date)
            ? date.ToString("d", CultureInfo.CurrentCulture)
            : value;
}
