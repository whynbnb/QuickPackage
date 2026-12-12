using System.Globalization;
using System.Text.RegularExpressions;

namespace QuickPackage.Core;

/// <summary>
/// Reads /var/log/apt/history.log. Each stanza starts with a Start-Date and
/// contains one of Install/Upgrade/Remove/Purge with a comma-separated list of
/// "package:arch (details)" entries.
/// </summary>
public static partial class AptHistory
{
    private const string LogPath = "/var/log/apt/history.log";

    public static List<HistoryEntry> Load(int limit = 5000)
    {
        var entries = new List<HistoryEntry>();
        try
        {
            if (!File.Exists(LogPath))
                return entries;

            DateTimeOffset time = default;
            var reinstall = false;
            foreach (var rawLine in File.ReadLines(LogPath))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.StartsWith("Start-Date:", StringComparison.Ordinal))
                {
                    var value = line["Start-Date:".Length..].Trim();
                    DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeLocal, out time);
                    reinstall = false;
                    continue;
                }
                if (line.StartsWith("Commandline:", StringComparison.Ordinal))
                {
                    reinstall = line.Contains("--reinstall", StringComparison.Ordinal);
                    continue;
                }

                var action = ActionOf(line);
                if (action is null)
                    continue;
                var separator = line.IndexOf(':');
                if (separator < 0)
                    continue;
                var valueText = line[(separator + 1)..];
                foreach (Match match in PackageRegex().Matches(valueText))
                {
                    var name = match.Groups["name"].Value;
                    var detail = match.Groups["detail"].Value.Trim();
                    var comma = detail.IndexOf(',');
                    var oldVersion = string.Empty;
                    var newVersion = detail;
                    switch (action.Value)
                    {
                        case HistoryAction.Removed:
                            oldVersion = detail;
                            newVersion = string.Empty;
                            break;
                        case HistoryAction.Upgraded when comma >= 0:
                            oldVersion = detail[..comma].Trim();
                            newVersion = detail[(comma + 1)..].Trim();
                            break;
                        case HistoryAction.Installed when comma >= 0:
                            // "1.2, automatic"
                            newVersion = detail[..comma].Trim();
                            break;
                        case HistoryAction.Upgraded when reinstall:
                            oldVersion = detail;
                            newVersion = detail;
                            break;
                    }

                    entries.Add(new HistoryEntry(
                        time,
                        action.Value == HistoryAction.Upgraded && reinstall
                            ? HistoryAction.Reinstalled
                            : action.Value,
                        BaseName(name), oldVersion, newVersion));
                }
            }
        }
        catch
        {
            // An unreadable or rotated log simply yields no history.
        }

        if (entries.Count > limit)
            entries.RemoveRange(0, entries.Count - limit);
        entries.Reverse();
        return entries;
    }

    private static HistoryAction? ActionOf(string line)
    {
        if (line.StartsWith("Install:", StringComparison.Ordinal))
            return HistoryAction.Installed;
        if (line.StartsWith("Upgrade:", StringComparison.Ordinal))
            return HistoryAction.Upgraded;
        if (line.StartsWith("Remove:", StringComparison.Ordinal)
            || line.StartsWith("Purge:", StringComparison.Ordinal))
            return HistoryAction.Removed;
        return null;
    }

    private static string BaseName(string id)
    {
        var colon = id.IndexOf(':');
        return colon > 0 ? id[..colon] : id;
    }

    [GeneratedRegex(@"(?<name>[^\s,()]+)\s+\((?<detail>[^)]*)\)")]
    private static partial Regex PackageRegex();
}
