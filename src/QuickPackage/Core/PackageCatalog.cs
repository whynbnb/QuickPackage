using System.Text.Json;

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

    /// <summary>
    /// False for entries seeded from old snapshots that no live backend has
    /// confirmed yet. The UI must not call those "uninstalled" because the
    /// package may still be installed in a backend that is currently disabled.
    /// </summary>
    public bool StateConfirmed { get; set; }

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
    public static string FilePath
        => Path.Combine(AppInfo.DataDirectory, "package-catalog.json");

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
        var catalog = JsonSerializer.Deserialize(
                json, AppJsonContext.Default.PackageCatalog)
            ?? new PackageCatalog();
        catalog.Packages ??= [];
        catalog.Packages.RemoveAll(entry => entry is null);
        foreach (var entry in catalog.Packages)
        {
            entry.Name ??= string.Empty;
            entry.PackageId ??= string.Empty;
            entry.Description ??= string.Empty;
            entry.Origin ??= string.Empty;
            entry.Architecture ??= string.Empty;
            entry.Url ??= string.Empty;
            entry.Licenses ??= string.Empty;
            entry.Groups ??= string.Empty;
            entry.Size ??= string.Empty;
            entry.DownloadSize ??= string.Empty;
            entry.InstallDate ??= string.Empty;
            entry.LatestVersion ??= string.Empty;
            entry.InstalledVersion ??= string.Empty;
            entry.Versions ??= [];
            entry.Versions.RemoveAll(version => version is null);
            foreach (var version in entry.Versions)
                version.Version ??= string.Empty;
        }
        PackageCatalogMerger.Deduplicate(catalog);
        if (catalog.SchemaVersion < PackageCatalog.CurrentSchema)
            catalog.SchemaVersion = PackageCatalog.CurrentSchema;
        return catalog;
    }

    public static string Serialize(PackageCatalog catalog)
        => JsonSerializer.Serialize(catalog, AppJsonContext.Default.PackageCatalog);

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
    /// The stable catalogue identity. Flatpak needs the application id rather
    /// than the display name because snapshots historically stored the id in
    /// their Name field. Mise tools are tracked by tool name; AppImage entries
    /// only have the display name in snapshots. APT identities are reduced to
    /// the base name because dpkg may report "name:arch" while snapshots use
    /// the unqualified name.
    /// </summary>
    public static string IdentityOf(Backend backend, string packageId, string name)
    {
        if (backend is Backend.AppImage or Backend.Mise)
            return name;
        var identity = packageId.Length > 0 ? packageId : name;
        if (backend == Backend.Apt)
        {
            // dpkg reports many packages as "name:arch" but snapshots and the
            // package list display only the base name. Use the base name so a
            // snapshot-seeded entry can merge with the live package instead of
            // appearing as a second, falsely "uninstalled" history entry.
            var colon = identity.IndexOf(':');
            if (colon > 0)
                return identity[..colon];
        }
        return identity;
    }

    /// <summary>AUR packages live in pacman's database, so they share one
    /// catalogue identity with native pacman packages.</summary>
    private static Backend Family(Backend backend)
        => backend == Backend.Aur ? Backend.Pacman : backend;

    /// <summary>
    /// The shared identity for a package row. Tags use the same key as the
    /// software history so a tag survives an AUR/official-repository move.
    /// </summary>
    public static (Backend Backend, string Identity) KeyOf(
        Backend backend, string packageId, string name)
        => (Family(backend), IdentityOf(backend, packageId, name));

    private static (Backend Backend, string Identity) KeyOf(Package item)
        => KeyOf(item.Backend, item.PackageId, item.Name);

    private static (Backend Backend, string Identity) KeyOf(PackageCatalogEntry item)
        => KeyOf(item.Backend, item.PackageId, item.Name);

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
        var changed = Deduplicate(catalog);
        // "authoritative" lists the backends whose query actually succeeded
        // and covered their full package set. Do not widen pacman to AUR (or
        // back): with one of them disabled its packages are not queried and
        // must not be marked as removed.
        var scope = new HashSet<Backend>(authoritative);

        var index = new Dictionary<(Backend, string), PackageCatalogEntry>();
        foreach (var entry in catalog.Packages)
            index.TryAdd(KeyOf(entry), entry);

        var seen = new HashSet<(Backend, string)>();
        foreach (var package in packages)
        {
            if (string.IsNullOrWhiteSpace(package.Name))
                continue;
            var key = KeyOf(package);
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
                    PackageId = package.EffectiveId,
                    FirstSeen = now,
                    LastSeen = now,
                    StateConfirmed = true,
                };
                catalog.Packages.Add(entry);
                index[key] = entry;
                changed = true;
            }
            seen.Add(key);

            if (entry.Backend != package.Backend
                && entry.Backend is Backend.Pacman or Backend.Aur
                && package.Backend is Backend.Pacman or Backend.Aur)
            {
                // A package adopted from the AUR into an official repository
                // (or the reverse) keeps the same history entry.
                entry.Backend = package.Backend;
                changed = true;
            }

            var wasInstalled = entry.Installed;
            if (package.Name.Length > 0 && entry.Name != package.Name)
            {
                entry.Name = package.Name;
                changed = true;
            }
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

            if (!entry.StateConfirmed)
            {
                entry.StateConfirmed = true;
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
            var key = KeyOf(entry);
            if (seen.Contains(key))
                continue;
            if (entry.Installed)
            {
                entry.Installed = false;
                entry.LastRemoved = now;
                changed = true;
            }
            if (!entry.StateConfirmed)
            {
                entry.StateConfirmed = true;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Merges duplicate entries created by older catalogue versions, where
    /// Flatpak used the display name in one entry and the application id in
    /// another. Returns true when the collection changed.
    /// </summary>
    public static bool Deduplicate(PackageCatalog catalog)
    {
        var merged = new Dictionary<(Backend, string), PackageCatalogEntry>();
        var result = new List<PackageCatalogEntry>(catalog.Packages.Count);
        var changed = false;
        foreach (var entry in catalog.Packages)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name))
            {
                changed = true;
                continue;
            }
            entry.Versions ??= [];
            var key = KeyOf(entry);
            if (!merged.TryGetValue(key, out var target))
            {
                merged[key] = entry;
                result.Add(entry);
                continue;
            }
            changed = true;
            MergeEntry(target, entry);
        }
        if (changed)
            catalog.Packages = result;
        return changed;
    }

    private static void MergeEntry(
        PackageCatalogEntry target, PackageCatalogEntry source)
    {
        if (target.Backend != source.Backend
            && target.Backend is Backend.Pacman or Backend.Aur
            && source.Backend is Backend.Pacman or Backend.Aur)
        {
            // Prefer the source when it was installed, otherwise keep the most
            // recently observed source.
            if ((source.Installed && !target.Installed)
                || (source.Installed == target.Installed
                    && source.LastSeen > target.LastSeen))
            {
                target.Backend = source.Backend;
            }
        }

        // Keep a display name when one of the duplicates is not just the id.
        var targetIsId = string.Equals(target.Name, target.PackageId, StringComparison.Ordinal);
        var sourceIsId = string.Equals(source.Name, source.PackageId, StringComparison.Ordinal);
        if (targetIsId && !sourceIsId)
            target.Name = source.Name;

        if (target.PackageId.Length == 0)
            target.PackageId = source.PackageId;
        target.StateConfirmed |= source.StateConfirmed || target.Installed || source.Installed;
        var wasInstalled = target.Installed;
        target.Installed |= source.Installed;
        if (!wasInstalled && source.Installed)
            target.LastInstalled = source.LastInstalled;

        Fill(target.Description, source.Description, value => target.Description = value);
        Fill(target.Origin, source.Origin, value => target.Origin = value);
        Fill(target.Architecture, source.Architecture, value => target.Architecture = value);
        Fill(target.Url, source.Url, value => target.Url = value);
        Fill(target.Licenses, source.Licenses, value => target.Licenses = value);
        Fill(target.Groups, source.Groups, value => target.Groups = value);
        Fill(target.Size, source.Size, value => target.Size = value);
        Fill(target.DownloadSize, source.DownloadSize, value => target.DownloadSize = value);
        Fill(target.InstallDate, source.InstallDate, value => target.InstallDate = value);
        Fill(target.LatestVersion, source.LatestVersion, value => target.LatestVersion = value);
        if (target.InstalledVersion.Length == 0 && source.InstalledVersion.Length > 0)
            target.InstalledVersion = source.InstalledVersion;
        if (source.Installed && (target.LastInstalled is null
            || (source.LastInstalled is not null && source.LastInstalled > target.LastInstalled)))
        {
            target.InstalledVersion = source.InstalledVersion;
            target.Explicit = source.Explicit;
            target.Orphan = source.Orphan;
        }
        target.Explicit |= source.Explicit;
        target.Orphan |= source.Orphan;

        if (source.FirstSeen < target.FirstSeen)
            target.FirstSeen = source.FirstSeen;
        if (source.LastSeen > target.LastSeen)
            target.LastSeen = source.LastSeen;
        if (source.LastInstalled is not null
            && (target.LastInstalled is null || source.LastInstalled > target.LastInstalled))
        {
            target.LastInstalled = source.LastInstalled;
        }
        if (source.LastRemoved is not null
            && (target.LastRemoved is null || source.LastRemoved > target.LastRemoved))
        {
            target.LastRemoved = source.LastRemoved;
        }
        MergeVersions(target, source.Versions);
    }

    private static void MergeVersions(
        PackageCatalogEntry target, IReadOnlyList<PackageCatalogVersion> source)
    {
        foreach (var version in source)
        {
            if (version.Version.Length == 0)
                continue;
            var existing = target.Versions.FirstOrDefault(item => string.Equals(
                item.Version, version.Version, StringComparison.Ordinal));
            if (existing is null)
            {
                target.Versions.Add(new PackageCatalogVersion
                {
                    Version = version.Version,
                    FirstSeen = version.FirstSeen,
                    LastSeen = version.LastSeen,
                });
                continue;
            }
            if (version.FirstSeen < existing.FirstSeen)
                existing.FirstSeen = version.FirstSeen;
            if (version.LastSeen > existing.LastSeen)
                existing.LastSeen = version.LastSeen;
        }
        if (target.Versions.Count > MaxVersions)
        {
            target.Versions = target.Versions
                .OrderByDescending(item => item.LastSeen)
                .Take(MaxVersions)
                .ToList();
        }
    }

    /// <summary>
    /// Seeds the catalogue from existing snapshots so packages that were
    /// installed before this feature existed still appear in the history. The
    /// state stays unconfirmed until a live backend refresh can confirm it.
    /// </summary>
    public static bool SeedFromSnapshots(
        PackageCatalog catalog, IEnumerable<PackageSnapshot> snapshots)
    {
        var changed = Deduplicate(catalog);
        var index = new Dictionary<(Backend, string), PackageCatalogEntry>();
        foreach (var entry in catalog.Packages)
            index.TryAdd(KeyOf(entry), entry);

        foreach (var snapshot in snapshots.OrderBy(item => item.CreatedAt))
        {
            foreach (var snapshotEntry in snapshot.Packages)
            {
                if (string.IsNullOrWhiteSpace(snapshotEntry.Name))
                    continue;
                var packageId = snapshotEntry.PackageId.Length > 0
                    ? snapshotEntry.PackageId
                    : snapshotEntry.Name;
                var key = (Family(snapshotEntry.Backend), IdentityOf(
                    snapshotEntry.Backend, packageId, snapshotEntry.Name));
                index.TryGetValue(key, out var entry);
                if (entry is null)
                {
                    entry = new PackageCatalogEntry
                    {
                        Backend = snapshotEntry.Backend,
                        Name = snapshotEntry.Name,
                        PackageId = packageId,
                        FirstSeen = snapshot.CreatedAt,
                        LastSeen = snapshot.CreatedAt,
                        StateConfirmed = false,
                    };
                    catalog.Packages.Add(entry);
                    index[key] = entry;
                    changed = true;
                }

                var snapshotIsNewest = entry.LastInstalled is null
                    || snapshot.CreatedAt >= entry.LastInstalled;
                if (!entry.StateConfirmed
                    && snapshotIsNewest
                    && entry.Backend != snapshotEntry.Backend
                    && entry.Backend is Backend.Pacman or Backend.Aur
                    && snapshotEntry.Backend is Backend.Pacman or Backend.Aur)
                {
                    entry.Backend = snapshotEntry.Backend;
                    changed = true;
                }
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

    private static bool Fill(string current, string value, Action<string> assign)
    {
        if (current.Length > 0 || string.IsNullOrWhiteSpace(value))
            return false;
        assign(value);
        return true;
    }

    private static bool SetIfNotEmpty(string current, string value, Action<string> assign)
    {
        if (string.IsNullOrWhiteSpace(value) || current == value)
            return false;
        assign(value);
        return true;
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
        // Snapshots are seeded in ascending time order; keep the newest
        // version at the front so trimming the tail drops the oldest one.
        entry.Versions.Insert(0, new PackageCatalogVersion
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
