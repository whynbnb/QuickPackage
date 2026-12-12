using System.Text;

namespace QuickPackage.Core;

/// <summary>
/// Locates and copies application icons for a snapshot. Icons are optional:
/// a missing or unsupported icon is simply skipped, and the package still
/// appears in the snapshot without one.
/// </summary>
public static class SnapshotIconStore
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp"];
    private const long MaxIconBytes = 2 * 1024 * 1024;

    public static async Task<int> CaptureAsync(
        PackageSnapshot snapshot,
        IReadOnlyList<SnapshotEntry> entries,
        CancellationToken cancellationToken)
    {
        var directory = SnapshotStore.IconDirectory(snapshot.Id);
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch
        {
            // Saving icons is optional; the snapshot itself still succeeds.
            return 0;
        }
        var count = await Task.Run(() =>
        {
            var lookup = new IconLookup();
            var captured = 0;
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var source = entry.IconSourcePath.Length > 0
                        && File.Exists(entry.IconSourcePath)
                        ? entry.IconSourcePath
                        : lookup.Find(entry.Backend, entry.Name);
                    if (source is null)
                        continue;
                    var info = new FileInfo(source);
                    if (!info.Exists || info.Length == 0 || info.Length > MaxIconBytes)
                        continue;
                    var extension = Path.GetExtension(source).ToLowerInvariant();
                    if (!Extensions.Contains(extension))
                        continue;

                    var fileName = MakeFileName(entry, extension);
                    var target = Path.Combine(directory, fileName);
                    for (var suffix = 2; File.Exists(target); ++suffix)
                    {
                        fileName = MakeFileName(entry, extension, suffix);
                        target = Path.Combine(directory, fileName);
                    }
                    File.Copy(source, target);
                    entry.IconFile = fileName;
                    ++captured;
                }
                catch
                {
                    // An unreadable icon must never fail the snapshot.
                }
            }
            snapshot.IconsSaved = captured > 0;
            return captured;
        }, cancellationToken).ConfigureAwait(false);

        if (count == 0)
            SnapshotStore.DeleteIcons(snapshot.Id);
        return count;
    }

    private static string MakeFileName(SnapshotEntry entry, string extension, int suffix = 0)
    {
        var name = entry.Backend.ToString().ToLowerInvariant()
            + "-"
            + Sanitize(entry.Name)
            + (suffix > 1 ? "-" + suffix.ToString() : string.Empty)
            + extension;
        return name;
    }

    private static string Sanitize(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')
            {
                builder.Append(character);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }
        var name = builder.ToString().Trim('-', '.');
        if (name.Length == 0)
            name = "package";
        return name.Length > 80 ? name[..80] : name;
    }

    /// <summary>
    /// One-shot index of the icons and desktop entries installed on the
    /// system. Building it once keeps a snapshot with hundreds of packages
    /// from rescanning the same directories for every entry.
    /// </summary>
    private sealed class IconLookup
    {
        private readonly Dictionary<string, (string Path, int Score)> _icons =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _desktopIcons =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _execIcons =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _flatpakThemeRoots = [];
        private readonly List<string> _flatpakAppRoots = [];

        public IconLookup()
        {
            Build();
        }

        public string? Find(Backend backend, string name)
        {
            if (backend == Backend.Flatpak)
            {
                var flatpak = FindFlatpak(name);
                if (flatpak is not null)
                    return flatpak;
            }

            foreach (var stem in Stems(name))
            {
                if (_desktopIcons.TryGetValue(stem, out var reference)
                    && Resolve(reference) is { } desktopIcon)
                {
                    return desktopIcon;
                }
            }

            foreach (var stem in Stems(name))
            {
                if (_icons.TryGetValue(stem, out var indexed))
                    return indexed.Path;
            }

            foreach (var stem in Stems(name))
            {
                if (_execIcons.TryGetValue(stem, out var reference)
                    && Resolve(reference) is { } execIcon)
                {
                    return execIcon;
                }
            }

            return null;
        }

        private void Build()
        {
            var dataHome = AppImageManager.DataHome;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            AddIconTree("/usr/share/icons/hicolor", 1000);
            AddIconTree(Path.Combine(dataHome, "icons", "hicolor"), 1100);
            AddIconTree("/usr/share/pixmaps", 500, flat: true);
            AddIconTree(Path.Combine(dataHome, "pixmaps"), 550, flat: true);

            _flatpakThemeRoots.Add("/var/lib/flatpak/exports/share/icons/hicolor");
            _flatpakThemeRoots.Add(
                Path.Combine(dataHome, "flatpak", "exports", "share", "icons", "hicolor"));
            foreach (var root in _flatpakThemeRoots)
                AddIconTree(root, 2000);
            AddIconTree(Path.Combine(home, ".local", "share", "flatpak", "exports",
                "share", "icons", "hicolor"), 2000);

            AddDesktopTree("/usr/share/applications");
            AddDesktopTree(Path.Combine(dataHome, "applications"));
            AddDesktopTree("/var/lib/flatpak/exports/share/applications");
            AddDesktopTree(Path.Combine(dataHome, "flatpak", "exports", "share", "applications"));
        }

        private string? FindFlatpak(string appId)
        {
            // App-specific icon exports are the most reliable source and may
            // not be present in the shared hicolor directory.
            var roots = new List<string>();
            foreach (var prefix in new[]
                     {
                         "/var/lib/flatpak/app",
                         Path.Combine(AppImageManager.DataHome, "flatpak", "app"),
                     })
            {
                roots.Add(Path.Combine(prefix, appId, "current", "active", "files",
                    "share", "icons", "hicolor"));
            }
            roots.AddRange(_flatpakThemeRoots);
            foreach (var root in roots)
            {
                var icon = FindInTheme(root, appId);
                if (icon is not null)
                    return icon;
            }

            if (_icons.TryGetValue(appId, out var indexed))
                return indexed.Path;
            return null;
        }

        private static string? FindInTheme(string hicolorRoot, string name)
        {
            if (!Directory.Exists(hicolorRoot))
                return null;
            string? best = null;
            var bestScore = -1;
            try
            {
                foreach (var sizeDirectory in Directory.EnumerateDirectories(hicolorRoot))
                {
                    var apps = Path.Combine(sizeDirectory, "apps");
                    if (!Directory.Exists(apps))
                        continue;
                    var score = SizeScore(Path.GetFileName(sizeDirectory));
                    foreach (var extension in Extensions)
                    {
                        var candidate = Path.Combine(apps, name + extension);
                        if (!File.Exists(candidate) || score <= bestScore)
                            continue;
                        best = candidate;
                        bestScore = score;
                    }
                }
            }
            catch
            {
                return best;
            }
            return best;
        }

        private void AddIconTree(string root, int baseScore, bool flat = false)
        {
            if (!Directory.Exists(root))
                return;
            try
            {
                if (flat)
                {
                    AddIconsIn(root, baseScore);
                    return;
                }

                AddIconsIn(root, baseScore);
                foreach (var sizeDirectory in Directory.EnumerateDirectories(root))
                {
                    var apps = Path.Combine(sizeDirectory, "apps");
                    if (!Directory.Exists(apps))
                        continue;
                    AddIconsIn(apps, baseScore + SizeScore(Path.GetFileName(sizeDirectory)));
                }
            }
            catch
            {
                // A half-readable icon theme is not fatal.
            }
        }

        private void AddIconsIn(string directory, int score)
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(directory))
                {
                    var extension = Path.GetExtension(path).ToLowerInvariant();
                    if (!Extensions.Contains(extension))
                        continue;
                    var stem = Path.GetFileNameWithoutExtension(path);
                    if (stem.Length == 0
                        || stem.EndsWith("-symbolic", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (!_icons.TryGetValue(stem, out var existing) || score > existing.Score)
                        _icons[stem] = (path, score);
                }
            }
            catch
            {
                // Ignore unreadable directories.
            }
        }

        private void AddDesktopTree(string root)
        {
            if (!Directory.Exists(root))
                return;
            try
            {
                foreach (var path in Directory.EnumerateFiles(root, "*.desktop"))
                {
                    var values = ParseDesktopEntry(path);
                    if (!values.TryGetValue("Icon", out var icon) || icon.Length == 0)
                        continue;
                    var stem = Path.GetFileNameWithoutExtension(path);
                    _desktopIcons.TryAdd(stem, icon);

                    if (values.TryGetValue("Exec", out var exec))
                    {
                        var executable = ExecutableName(exec);
                        if (executable.Length > 0)
                            _execIcons.TryAdd(executable, icon);
                    }
                }
            }
            catch
            {
                // Ignore unreadable desktop-entry directories.
            }
        }

        private static Dictionary<string, string> ParseDesktopEntry(string path)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var inEntry = false;
                foreach (var rawLine in File.ReadLines(path))
                {
                    var line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith('#'))
                        continue;
                    if (line.StartsWith('[') && line.EndsWith(']'))
                    {
                        inEntry = line.Equals("[Desktop Entry]", StringComparison.Ordinal);
                        continue;
                    }
                    if (!inEntry)
                        continue;
                    var equals = line.IndexOf('=');
                    if (equals <= 0)
                        continue;
                    values.TryAdd(line[..equals].Trim(), line[(equals + 1)..].Trim());
                }
            }
            catch
            {
                // Skip a malformed desktop file.
            }
            return values;
        }

        private static string ExecutableName(string exec)
        {
            var value = exec.Trim();
            if (value.Length == 0)
                return string.Empty;
            var token = value.Split(' ', '\t')[0].Trim('"', '\'');
            if (token.Length == 0 || token.StartsWith('%'))
                return string.Empty;
            var name = Path.GetFileName(token);
            return name.Length > 0 ? name : string.Empty;
        }

        private static IEnumerable<string> Stems(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                yield break;
            yield return name;
            foreach (var suffix in new[] { "-bin", "-git", "-nightly", "-stable", "-beta" })
            {
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                    && name.Length > suffix.Length)
                {
                    yield return name[..^suffix.Length];
                }
            }

            var dot = name.LastIndexOf('.');
            if (dot > 0 && dot < name.Length - 1)
                yield return name[(dot + 1)..];
        }

        private string? Resolve(string reference)
        {
            var value = reference.Trim();
            if (value.Length == 0)
                return null;
            if (Path.IsPathRooted(value))
            {
                if (File.Exists(value) && IsRaster(value))
                    return value;
                foreach (var extension in Extensions)
                {
                    var candidate = value + extension;
                    if (File.Exists(candidate))
                        return candidate;
                }
                return null;
            }

            var stem = Path.GetFileNameWithoutExtension(value);
            return _icons.TryGetValue(stem, out var indexed) ? indexed.Path : null;
        }

        private static bool IsRaster(string path)
            => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        private static int SizeScore(string directoryName)
        {
            var digits = new string(directoryName.TakeWhile(char.IsAsciiDigit).ToArray());
            return int.TryParse(digits, out var size) ? size : 48;
        }
    }
}
