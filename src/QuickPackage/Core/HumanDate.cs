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
    /// Localizes a raw timestamp. Values that are not a recognizable date are
    /// returned unchanged so an unknown backend format is never hidden.
    /// </summary>
    public static string Format(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return value;

        var text = value.Trim();
        if (!DateTime.TryParseExact(text, KnownFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out var date)
            && !DateTime.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out date))
        {
            return value;
        }

        return date.ToString("G", CultureInfo.CurrentCulture);
    }
}
