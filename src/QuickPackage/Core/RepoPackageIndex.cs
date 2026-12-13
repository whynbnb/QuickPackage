using System.Globalization;

namespace QuickPackage.Core;

/// <summary>
/// Remembers when each repository package name was first observed in the
/// sync database. pacman does not record when a package was added to a
/// repository, so the app keeps its own index. The first observation is
/// seeded with the package build date: a brand-new package is built shortly
/// before it is uploaded, while later rebuilds keep the original timestamp.
/// </summary>
public sealed class RepoPackageIndex
{
    private const string Header = "quickpackage-repo-first-seen-v1";

    private readonly Dictionary<string, DateTimeOffset> _firstSeen =
        new(StringComparer.OrdinalIgnoreCase);

    public static string FilePath
        => Path.Combine(AppInfo.DataDirectory, "repo-package-first-seen.tsv");

    public static RepoPackageIndex Load()
    {
        var index = new RepoPackageIndex();
        try
        {
            if (!File.Exists(FilePath))
                return index;
            using var reader = new StreamReader(FilePath);
            if (reader.ReadLine() != Header)
                return index;
            while (reader.ReadLine() is { } line)
            {
                var separator = line.LastIndexOf('\t');
                if (separator <= 0)
                    continue;
                var name = line[..separator];
                if (!long.TryParse(line[(separator + 1)..], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var seconds))
                {
                    continue;
                }
                index._firstSeen[name] = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }
        catch
        {
            // A corrupt or unreadable index only disables the new-package view.
        }
        return index;
    }

    public bool TryGetFirstSeen(string name, out DateTimeOffset firstSeen)
        => _firstSeen.TryGetValue(name, out firstSeen);

    /// <summary>
    /// Adds repository packages that were never seen before. Returns true when
    /// the index changed and should be persisted.
    /// </summary>
    public bool Observe(IEnumerable<Package> packages, DateTimeOffset now)
    {
        var changed = false;
        foreach (var package in packages)
        {
            if (package.Backend != Backend.Pacman
                || package.RemoteSearch
                || string.IsNullOrWhiteSpace(package.Name)
                || !RepoBaseline.IsSupportedRepository(package.Origin)
                || _firstSeen.ContainsKey(package.Name))
            {
                continue;
            }

            var firstSeen = now;
            if (HumanDate.TryParse(package.BuildDate, out var built))
            {
                var builtAt = new DateTimeOffset(built);
                if (builtAt <= now)
                    firstSeen = builtAt;
            }
            _firstSeen[package.Name] = firstSeen;
            changed = true;
        }
        return changed;
    }

    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var temporary = FilePath + ".tmp";
            using (var writer = new StreamWriter(temporary))
            {
                writer.WriteLine(Header);
                foreach (var pair in _firstSeen.OrderBy(
                             pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    writer.Write(pair.Key);
                    writer.Write('\t');
                    writer.WriteLine(pair.Value.ToUnixTimeSeconds()
                        .ToString(CultureInfo.InvariantCulture));
                }
            }
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch
        {
            // Tracking is best effort; the filter simply stays empty.
        }
    }
}
