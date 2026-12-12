using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickPackage.Core;

/// <summary>
/// Persistent catalogue of software QuickPackage has seen installed. Entries
/// are kept after uninstalling so the remembered name, description, source,
/// versions and timestamps remain available in the history centre.
/// </summary>
public sealed class PackageCatalog
{
    public const int CurrentSchema = 1;

    public int SchemaVersion { get; set; } = CurrentSchema;

    public List<PackageCatalogEntry> Packages { get; set; } = [];
}

public sealed class PackageCatalogEntry
{
    public Backend Backend { get; set; }
    public string Name { get; set; } = string.Empty;
    public string PackageId { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Origin { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Licenses { get; set; } = string.Empty;
    public string Groups { get; set; } = string.Empty;
    public string Size { get; set; } = string.Empty;
    public string DownloadSize { get; set; } = string.Empty;
    public string InstallDate { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string InstalledVersion { get; set; } = string.Empty;
    public bool Installed { get; set; }
    public bool Explicit { get; set; }
    public bool Orphan { get; set; }
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset? LastInstalled { get; set; }
    public DateTimeOffset? LastRemoved { get; set; }
    public List<PackageCatalogVersion> Versions { get; set; } = [];
}

public sealed class PackageCatalogVersion
{
    public string Version { get; set; } = string.Empty;
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
}

public static class PackageCatalogStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string FilePath
        => Path.Combine(AppImageManager.DataHome, "quickpackage", "package-catalog.json");

    public static PackageCatalog Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new PackageCatalog();
            return Deserialize(File.ReadAllText(FilePath));
        }
        catch
        {
            // A corrupt catalogue must never block the UI.
            return new PackageCatalog();
        }
    }

    public static PackageCatalog Deserialize(string json)
    {
        var catalog = JsonSerializer.Deserialize<PackageCatalog>(json, Options)
            ?? new PackageCatalog();
        catalog.Packages ??= [];
        var seen = new HashSet<(Backend, string)>();
        catalog.Packages.RemoveAll(entry =>
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name))
                return true;
            entry.Versions ??= [];
            return !seen.Add((entry.Backend, entry.Name));
        });
        if (catalog.SchemaVersion < PackageCatalog.CurrentSchema)
            catalog.SchemaVersion = PackageCatalog.CurrentSchema;
        return catalog;
    }

    public static string Serialize(PackageCatalog catalog)
        => JsonSerializer.Serialize(catalog, Options);

    public static void Save(PackageCatalog catalog)
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, Serialize(catalog));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch
        {
            // History persistence is best effort; the in-memory view still works.
        }
    }
}

/// <summary>Merges freshly loaded package lists into the persistent catalogue.</summary>
public static class PackageCatalogMerger
{
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);
    private const int MaxVersions = 40;

    /// <summary>
    /// Updates entries from <paramref name="packages"/>. Only backends in
    /// <paramref name="authoritative"/> may be marked as uninstalled when they
    /// are absent, so a partial refresh never clears unrelated backends.
    /// Returns true when anything changed and should be persisted.
    /// </summary>
    public static bool Merge(
        PackageCatalog catalog,
        IReadOnlyList<Package> packages,
        IReadOnlyCollection<Backend> authoritative,
        DateTimeOffset now)
    {
        var scope = new HashSet<Backend>(authoritative);
        if (scope.Contains(Backend.Pacman) || scope.Contains(Backend.Aur))
        {
            // The pacman query reports both native and foreign packages.
            scope.Add(Backend.Pacman);
            scope.Add(Backend.Aur);
        }

        var index = new Dictionary<(Backend, string), PackageCatalogEntry>();
        foreach (var entry in catalog.Packages)
            index.TryAdd((entry.Backend, entry.Name), entry);

        var seen = new HashSet<(Backend, string)>();
        var changed = false;
        foreach (var package in packages)
        {
            if (string.IsNullOrWhiteSpace(package.Name))
                continue;
            var key = (package.Backend, package.Name);
            index.TryGetValue(key, out var entry);
            if (entry is null)
            {
                // Do not catalogue repository rows that were never installed;
                // the history centre is about software the user actually had.
                if (!package.Installed)
                    continue;
                entry = new PackageCatalogEntry
                {
                    Backend = package.Backend,
                    Name = package.Name,
                    FirstSeen = now,
                    LastSeen = now,
                };
                catalog.Packages.Add(entry);
                index[key] = entry;
                changed = true;
            }
            seen.Add(key);

            var wasInstalled = entry.Installed;
            changed |= SetIfNotEmpty(entry.PackageId, package.EffectiveId, value => entry.PackageId = value);
            changed |= SetIfNotEmpty(entry.Description, package.Description, value => entry.Description = value);
            changed |= SetIfNotEmpty(entry.Origin, package.Origin, value => entry.Origin = value);
            changed |= SetIfNotEmpty(entry.Architecture, package.Architecture, value => entry.Architecture = value);
            changed |= SetIfNotEmpty(entry.Url, package.Url, value => entry.Url = value);
            changed |= SetIfNotEmpty(entry.Licenses, package.Licenses, value => entry.Licenses = value);
            changed |= SetIfNotEmpty(entry.Groups, package.Groups, value => entry.Groups = value);
            changed |= SetIfNotEmpty(entry.Size, package.Size, value => entry.Size = value);
            changed |= SetIfNotEmpty(entry.DownloadSize, package.DownloadSize, value => entry.DownloadSize = value);
            if (package.Version.Length > 0 && entry.LatestVersion != package.Version)
            {
                entry.LatestVersion = package.Version;
                changed = true;
            }

            if (package.Installed)
            {
                if (!wasInstalled)
                {
                    entry.LastInstalled = now;
                    changed = true;
                }
                if (!entry.Installed)
                {
                    entry.Installed = true;
                    changed = true;
                }
                if (entry.InstalledVersion != package.Version)
                {
                    entry.InstalledVersion = package.Version;
                    changed = true;
                }
                changed |= SetIfNotEmpty(entry.InstallDate, package.InstallDate, value => entry.InstallDate = value);
                if (entry.Explicit != package.Explicit)
                {
                    entry.Explicit = package.Explicit;
                    changed = true;
                }
                if (entry.Orphan != package.Orphan)
                {
                    entry.Orphan = package.Orphan;
                    changed = true;
                }
            }
            else if (wasInstalled)
            {
                entry.Installed = false;
                entry.LastRemoved = now;
                changed = true;
            }

            changed |= RecordVersion(entry, package.Version, now);
            if (now - entry.LastSeen > TouchInterval)
            {
                entry.LastSeen = now;
                changed = true;
            }
        }

        foreach (var entry in catalog.Packages)
        {
            if (!scope.Contains(entry.Backend))
                continue;
            if (seen.Contains((entry.Backend, entry.Name)))
                continue;
            if (entry.Installed)
            {
                entry.Installed = false;
                entry.LastRemoved = now;
                changed = true;
            }
        }
        return changed;
    }

    private static bool SetIfNotEmpty(string current, string value, Action<string> assign)
    {
        if (string.IsNullOrWhiteSpace(value) || current == value)
            return false;
        assign(value);
        return true;
    }

    /// <summary>
    /// Seeds the catalogue from existing snapshots so packages that were
    /// installed before this feature existed still appear as remembered
    /// (currently uninstalled) software. Current refreshes later correct the
    /// installed state for packages that are still present.
    /// </summary>
    public static bool SeedFromSnapshots(
        PackageCatalog catalog, IEnumerable<PackageSnapshot> snapshots)
    {
        var index = new Dictionary<(Backend, string), PackageCatalogEntry>();
        foreach (var entry in catalog.Packages)
            index.TryAdd((entry.Backend, entry.Name), entry);

        var changed = false;
        foreach (var snapshot in snapshots.OrderBy(item => item.CreatedAt))
        {
            foreach (var snapshotEntry in snapshot.Packages)
            {
                if (string.IsNullOrWhiteSpace(snapshotEntry.Name))
                    continue;
                var key = (snapshotEntry.Backend, snapshotEntry.Name);
                index.TryGetValue(key, out var entry);
                if (entry is null)
                {
                    entry = new PackageCatalogEntry
                    {
                        Backend = snapshotEntry.Backend,
                        Name = snapshotEntry.Name,
                        FirstSeen = snapshot.CreatedAt,
                        LastSeen = snapshot.CreatedAt,
                    };
                    catalog.Packages.Add(entry);
                    index[key] = entry;
                    changed = true;
                }

                var snapshotIsNewest = entry.LastInstalled is null
                    || snapshot.CreatedAt >= entry.LastInstalled;
                if (snapshotEntry.Version.Length > 0 && snapshotIsNewest)
                {
                    if (entry.InstalledVersion != snapshotEntry.Version)
                    {
                        entry.InstalledVersion = snapshotEntry.Version;
                        changed = true;
                    }
                    if (entry.LatestVersion != snapshotEntry.Version)
                    {
                        entry.LatestVersion = snapshotEntry.Version;
                        changed = true;
                    }
                }
                changed |= FillIfEmpty(entry.Description, snapshotEntry.Description, value => entry.Description = value);
                changed |= FillIfEmpty(entry.Origin, snapshotEntry.Origin, value => entry.Origin = value);
                changed |= FillIfEmpty(entry.Architecture, snapshotEntry.Architecture, value => entry.Architecture = value);
                changed |= FillIfEmpty(entry.Size, snapshotEntry.Size, value => entry.Size = value);
                changed |= FillIfEmpty(entry.InstallDate, snapshotEntry.InstallDate, value => entry.InstallDate = value);
                if (entry.PackageId.Length == 0)
                {
                    entry.PackageId = snapshotEntry.Name;
                    changed = true;
                }
                if (snapshotEntry.Explicit.HasValue && entry.InstalledVersion.Length > 0)
                {
                    if (entry.Explicit != snapshotEntry.Explicit.Value)
                    {
                        entry.Explicit = snapshotEntry.Explicit.Value;
                        changed = true;
                    }
                }
                if (snapshotEntry.Orphan && !entry.Orphan)
                {
                    entry.Orphan = true;
                    changed = true;
                }

                if (snapshot.CreatedAt < entry.FirstSeen)
                {
                    entry.FirstSeen = snapshot.CreatedAt;
                    changed = true;
                }
                if (snapshot.CreatedAt > entry.LastSeen)
                {
                    entry.LastSeen = snapshot.CreatedAt;
                    changed = true;
                }
                if (entry.LastInstalled != snapshot.CreatedAt && snapshotIsNewest)
                {
                    entry.LastInstalled = snapshot.CreatedAt;
                    changed = true;
                }
                if (snapshotEntry.Version.Length > 0)
                {
                    changed |= AddSnapshotVersion(
                        entry, snapshotEntry.Version, snapshot.CreatedAt);
                }
            }
        }
        return changed;
    }

    private static bool FillIfEmpty(string current, string value, Action<string> assign)
    {
        if (current.Length > 0 || string.IsNullOrWhiteSpace(value))
            return false;
        assign(value);
        return true;
    }

    private static bool AddSnapshotVersion(
        PackageCatalogEntry entry, string version, DateTimeOffset time)
    {
        var existing = entry.Versions
            .FirstOrDefault(item => string.Equals(
                item.Version, version, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (time >= existing.FirstSeen && time <= existing.LastSeen)
                return false;
            existing.FirstSeen = time < existing.FirstSeen ? time : existing.FirstSeen;
            existing.LastSeen = time > existing.LastSeen ? time : existing.LastSeen;
            return true;
        }
        entry.Versions.Add(new PackageCatalogVersion
        {
            Version = version,
            FirstSeen = time,
            LastSeen = time,
        });
        if (entry.Versions.Count > MaxVersions)
            entry.Versions.RemoveRange(MaxVersions, entry.Versions.Count - MaxVersions);
        return true;
    }

    private static bool RecordVersion(
        PackageCatalogEntry entry, string version, DateTimeOffset now)
    {
        if (version.Length == 0)
            return false;
        var existing = entry.Versions
            .FirstOrDefault(item => string.Equals(
                item.Version, version, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (now - existing.LastSeen <= TouchInterval)
                return false;
            existing.LastSeen = now;
            return true;
        }
        entry.Versions.Insert(0, new PackageCatalogVersion
        {
            Version = version,
            FirstSeen = now,
            LastSeen = now,
        });
        if (entry.Versions.Count > MaxVersions)
            entry.Versions.RemoveRange(MaxVersions, entry.Versions.Count - MaxVersions);
        return true;
    }
}
