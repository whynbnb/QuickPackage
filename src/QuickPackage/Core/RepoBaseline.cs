using System.Globalization;

namespace QuickPackage.Core;

/// <summary>The package names present in a historical repository snapshot.</summary>
public sealed record RepoBaselineResult(
    HashSet<string> Names, HashSet<string> Repos);

/// <summary>
/// Loads and caches the package names of the Arch Linux Archive repository
/// databases. Comparing today's sync packages with a snapshot from N days ago
/// tells us which names were added since, which pacman itself cannot answer.
///
/// The cache is reused while the current official package names are all known
/// to it, i.e. pacman has not surfaced any new package. A new name, or a cache
/// older than a week, refreshes the snapshot.
/// </summary>
public static class RepoBaseline
{
    private const string Header = "quickpackage-repo-baseline-v1";
    private const string StateHeader = "quickpackage-repo-baseline-state-v1";
    private const int MaxCacheAgeDays = 7;

    public static string DirectoryPath
        => Path.Combine(AppInfo.DataDirectory, "repo-baseline");

    private static string StatePath => Path.Combine(DirectoryPath, "state.dat");

    /// <summary>
    /// Only official Arch repositories have an Arch Linux Archive snapshot.
    /// Derivative and third-party repositories (for example endeavouros or
    /// chaotic-aur) must never be compared against that baseline: their
    /// packages would all look "new".
    /// </summary>
    public static bool IsSupportedRepository(string origin)
        => origin is "core" or "extra" or "multilib"
            or "core-testing" or "extra-testing" or "multilib-testing"
            or "gnome-unstable" or "kde-unstable"
            or "community" or "community-testing";

    public static async Task<RepoBaselineResult> LoadOrFetchAsync(
        OnlineService online,
        DateOnly snapshotDate,
        IReadOnlyList<string> repositories,
        IReadOnlyCollection<string> currentNames,
        CancellationToken cancellationToken)
    {
        var requested = repositories
            .Where(IsSupportedRepository)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (requested.Count == 0)
            return new RepoBaselineResult(names, loaded);

        try
        {
            Directory.CreateDirectory(DirectoryPath);
        }
        catch
        {
            // The cache is best effort; downloads still work without it.
        }

        if (TryLoadCached(requested, currentNames, out var cached))
            return cached;

        var results = await Task.WhenAll(requested
                .Select(repo => LoadOneAsync(
                    online, snapshotDate, repo, cancellationToken)))
            .ConfigureAwait(false);

        foreach (var (repo, ok, set) in results)
        {
            if (!ok)
                continue;
            loaded.Add(repo);
            names.UnionWith(set);
        }

        if (loaded.Count > 0)
        {
            try
            {
                Prune(snapshotDate);
                WriteState(snapshotDate, loaded, currentNames);
            }
            catch
            {
                // A failed state write only means the next lookup refetches.
            }
        }
        return new RepoBaselineResult(names, loaded);
    }

    private static bool TryLoadCached(
        IReadOnlyList<string> requested,
        IReadOnlyCollection<string> currentNames,
        out RepoBaselineResult result)
    {
        result = default!;
        if (!TryReadState(
                out var fetched, out var snapshot, out var repositories,
                out var knownNames))
        {
            return false;
        }

        var age = DateOnly.FromDateTime(DateTime.UtcNow).DayNumber - fetched.DayNumber;
        if (age < 0 || age > MaxCacheAgeDays)
            return false;
        if (!requested.All(repo => repositories.Contains(repo)))
            return false;
        // Any name pacman knows that the cache does not means new packages
        // arrived, so the reference snapshot must be refreshed.
        if (!currentNames.All(name => knownNames.Contains(name)))
            return false;

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var repo in requested)
        {
            if (!TryRead(PathFor(snapshot, repo), out var repoNames))
                return false;
            names.UnionWith(repoNames);
        }

        result = new RepoBaselineResult(
            names, new HashSet<string>(requested, StringComparer.OrdinalIgnoreCase));
        return true;
    }

    private static async Task<(string Repo, bool Ok, HashSet<string> Names)> LoadOneAsync(
        OnlineService online,
        DateOnly date,
        string repo,
        CancellationToken cancellationToken)
    {
        if (!IsSupportedRepository(repo))
            return (repo, false, []);
        var path = PathFor(date, repo);
        var (ok, fetched) = await online
            .GetArchivePackageNamesAsync(date, repo, cancellationToken)
            .ConfigureAwait(false);
        if (!ok || fetched.Count == 0)
            return (repo, false, []);

        var set = new HashSet<string>(fetched, StringComparer.Ordinal);
        TryWrite(path, set);
        return (repo, true, set);
    }

    private static string PathFor(DateOnly date, string repo)
    {
        var safeRepo = string.Concat(repo.Select(character =>
            char.IsLetterOrDigit(character) || character is '.' or '-' or '_'
                ? character
                : '_'));
        return Path.Combine(
            DirectoryPath,
            $"{date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{safeRepo}.txt");
    }

    private static bool TryRead(string path, out HashSet<string> names)
    {
        names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path))
                return false;
            using var reader = new StreamReader(path);
            if (reader.ReadLine() != Header)
                return false;
            while (reader.ReadLine() is { } line)
            {
                if (line.Length > 0)
                    names.Add(line);
            }
            return names.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void TryWrite(string path, HashSet<string> names)
    {
        try
        {
            var temporary = path + ".tmp";
            using (var writer = new StreamWriter(temporary))
            {
                writer.WriteLine(Header);
                foreach (var name in names.OrderBy(
                             value => value, StringComparer.Ordinal))
                {
                    writer.WriteLine(name);
                }
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            // A failed cache write only means the next lookup downloads again.
        }
    }

    private static bool TryReadState(
        out DateOnly fetched,
        out DateOnly snapshot,
        out HashSet<string> repositories,
        out HashSet<string> names)
    {
        fetched = default;
        snapshot = default;
        repositories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(StatePath))
                return false;
            using var reader = new StreamReader(StatePath);
            if (reader.ReadLine() != StateHeader)
                return false;
            if (!TryReadDate(reader.ReadLine(), "fetched=", out fetched)
                || !TryReadDate(reader.ReadLine(), "snapshot=", out snapshot))
            {
                return false;
            }
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith("repo=", StringComparison.Ordinal))
                    repositories.Add(line[5..]);
                else if (line.StartsWith("name=", StringComparison.Ordinal))
                    names.Add(line[5..]);
            }
            return repositories.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadDate(string? line, string prefix, out DateOnly date)
    {
        date = default;
        return line is not null
            && line.StartsWith(prefix, StringComparison.Ordinal)
            && DateOnly.TryParseExact(
                line[prefix.Length..], "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date);
    }

    private static void WriteState(
        DateOnly snapshot,
        IEnumerable<string> repositories,
        IEnumerable<string> currentNames)
    {
        var fetched = DateOnly.FromDateTime(DateTime.UtcNow);
        var temporary = StatePath + ".tmp";
        using (var writer = new StreamWriter(temporary))
        {
            writer.WriteLine(StateHeader);
            writer.WriteLine(
                "fetched=" + fetched.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            writer.WriteLine(
                "snapshot=" + snapshot.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            foreach (var repo in repositories.OrderBy(
                         value => value, StringComparer.OrdinalIgnoreCase))
            {
                writer.WriteLine("repo=" + repo);
            }
            foreach (var name in currentNames.OrderBy(
                         value => value, StringComparer.Ordinal))
            {
                writer.WriteLine("name=" + name);
            }
        }
        File.Move(temporary, StatePath, overwrite: true);
    }

    private static void Prune(DateOnly snapshot)
    {
        var prefix = snapshot.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "-";
        foreach (var file in Directory.EnumerateFiles(DirectoryPath, "*.txt"))
        {
            if (!Path.GetFileName(file).StartsWith(prefix, StringComparison.Ordinal))
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    // Leftovers are harmless and get retried next time.
                }
            }
        }
    }
}
