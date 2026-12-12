using System.Text.Json;
using System.Text.Json.Serialization;


namespace QuickPackage.Core;

/// <summary>A point-in-time export of the enabled package backends.</summary>
public sealed class PackageSnapshot
{
    public const int CurrentSchema = 5;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>Bumped when the entry shape changes so old files can migrate.</summary>
    public int SchemaVersion { get; set; } = CurrentSchema;

    /// <summary>True when at least one package icon was captured for this snapshot.</summary>
    public bool IconsSaved { get; set; }

    public List<SnapshotEntry> Packages { get; set; } = [];
}

public sealed class SnapshotEntry
{
    public Backend Backend { get; set; }
    public string Name { get; set; } = string.Empty;
    public string PackageId { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Origin { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Size { get; set; } = string.Empty;
    public string InstallDate { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;

    /// <summary>
    /// File name inside the snapshot's icon directory. Empty when no icon was
    /// captured or when the entry was imported from a JSON file.
    /// </summary>
    public string IconFile { get; set; } = string.Empty;

    /// <summary>
    /// Transient source for an icon that is not found by package name, such as
    /// an installed AppImage's extracted icon. Never serialized.
    /// </summary>
    [JsonIgnore]
    public string IconSourcePath { get; set; } = string.Empty;

    /// <summary>
    /// True/false for backends with an install reason (pacman/AUR/APT); null
    /// for backends that do not have the concept at all.
    /// </summary>
    public bool? Explicit { get; set; }

    public bool Orphan { get; set; }
}

/// <summary>Persists snapshots next to the main configuration file.</summary>
public static class SnapshotStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string FilePath
    {
        get
        {
            var directory = Path.GetDirectoryName(Config.FilePath) ?? ".";
            return Path.Combine(directory, "quickpackage-snapshots.json");
        }
    }

    /// <summary>
    /// Snapshot-window preferences live beside the snapshot file. They are
    /// intentionally separate from the main configuration so an older
    /// in-memory config instance cannot overwrite them.
    /// </summary>
    private static string PreferencesPath
    {
        get
        {
            var directory = Path.GetDirectoryName(Config.FilePath) ?? ".";
            return Path.Combine(directory, "quickpackage-snapshot-prefs.json");
        }
    }

    public static bool LoadSaveIcons()
    {
        try
        {
            if (!File.Exists(PreferencesPath))
                return false;
            return File.ReadAllText(PreferencesPath).Trim()
                .Equals("saveIcons=true", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void SaveSaveIcons(bool value)
    {
        try
        {
            var directory = Path.GetDirectoryName(PreferencesPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(PreferencesPath,
                "saveIcons=" + (value ? "true" : "false") + Environment.NewLine);
        }
        catch
        {
            // Remembering this preference is optional.
        }
    }

    /// <summary>
    /// Package icons are copied out of the system so a snapshot keeps showing
    /// them even after the package is removed. They live in the data
    /// directory, next to the AppImage store.
    /// </summary>
    public static string IconRootDirectory
        => Path.Combine(AppImageManager.DataHome, "quickpackage", "snapshot-icons");

    public static string IconDirectory(string snapshotId)
        => Path.Combine(IconRootDirectory, SafeId(snapshotId));

    /// <summary>Absolute path of an entry icon, or an empty string when none.</summary>
    public static string GetIconPath(PackageSnapshot snapshot, SnapshotEntry entry)
    {
        if (string.IsNullOrEmpty(entry.IconFile))
            return string.Empty;
        // Only a plain file name is accepted so a hand-edited manifest cannot
        // walk out of the snapshot icon directory.
        if (!string.Equals(Path.GetFileName(entry.IconFile), entry.IconFile, StringComparison.Ordinal))
            return string.Empty;
        var path = Path.Combine(IconDirectory(snapshot.Id), entry.IconFile);
        return File.Exists(path) ? path : string.Empty;
    }

    public static void DeleteIcons(string snapshotId)
    {
        try
        {
            var directory = IconDirectory(snapshotId);
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch
        {
            // A stale icon directory must never block deleting a snapshot.
        }
    }

    /// <summary>Removes icon folders whose snapshot is no longer stored.</summary>
    public static void PruneIcons(IEnumerable<string> snapshotIds)
    {
        try
        {
            if (!Directory.Exists(IconRootDirectory))
                return;
            var known = snapshotIds.Select(SafeId).ToHashSet(StringComparer.Ordinal);
            foreach (var directory in Directory.EnumerateDirectories(IconRootDirectory))
            {
                if (known.Contains(Path.GetFileName(directory)))
                    continue;
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch
                {
                    // Ignore a directory that is currently in use.
                }
            }
        }
        catch
        {
            // Icon cleanup is best effort.
        }
    }

    private static string SafeId(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'
                ? character
                : '_');
        }
        return builder.Length == 0 ? "snapshot" : builder.ToString();
    }

    public static List<PackageSnapshot> Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return [];
            return Deserialize(File.ReadAllText(FilePath));
        }
        catch
        {
            // A corrupt snapshot file must never block the UI.
            return [];
        }
    }

    public static List<PackageSnapshot> Deserialize(string json)
    {
        var snapshots = JsonSerializer.Deserialize<List<PackageSnapshot>>(json, Options) ?? [];
        snapshots.RemoveAll(snapshot => snapshot is null);
        foreach (var snapshot in snapshots)
        {
            if (string.IsNullOrEmpty(snapshot.Id))
                snapshot.Id = Guid.NewGuid().ToString("N");
            snapshot.Packages ??= [];
            snapshot.Packages.RemoveAll(entry => entry is null);
            var needsMigration = snapshot.SchemaVersion < PackageSnapshot.CurrentSchema;
            foreach (var entry in snapshot.Packages)
            {
                entry.Name ??= string.Empty;
                entry.PackageId ??= string.Empty;
                entry.Version ??= string.Empty;
                entry.Origin ??= string.Empty;
                entry.Description ??= string.Empty;
                entry.Size ??= string.Empty;
                entry.InstallDate ??= string.Empty;
                entry.Architecture ??= string.Empty;
                entry.IconFile ??= string.Empty;
                if (entry.PackageId.Length == 0)
                    entry.PackageId = entry.Name;
                if (!needsMigration)
                    continue;
                if (entry.Backend is Backend.Pacman or Backend.Aur)
                {
                    // Version 1 stored only the explicit lists.
                    if (snapshot.SchemaVersion < 2)
                        entry.Explicit = true;
                }
                else
                {
                    // Other backends have no install-reason concept.
                    entry.Explicit = null;
                }
            }
            if (needsMigration)
                snapshot.SchemaVersion = PackageSnapshot.CurrentSchema;
        }
        return snapshots;
    }

    public static string Serialize(IEnumerable<PackageSnapshot> snapshots)
        => JsonSerializer.Serialize(snapshots.ToList(), Options);

    /// <summary>
    /// Produces a copy whose icon references are removed. Exported JSON is
    /// portable; the icons themselves stay in the local data directory.
    /// </summary>
    public static PackageSnapshot ForExport(PackageSnapshot snapshot) => new()
    {
        Id = snapshot.Id,
        CreatedAt = snapshot.CreatedAt,
        SchemaVersion = snapshot.SchemaVersion,
        IconsSaved = false,
        Packages = snapshot.Packages.Select(entry => new SnapshotEntry
        {
            Backend = entry.Backend,
            Name = entry.Name,
            PackageId = entry.PackageId,
            Version = entry.Version,
            Origin = entry.Origin,
            Description = entry.Description,
            Size = entry.Size,
            InstallDate = entry.InstallDate,
            Architecture = entry.Architecture,
            Explicit = entry.Explicit,
            Orphan = entry.Orphan,
        }).ToList(),
    };

    public static void Save(IEnumerable<PackageSnapshot> snapshots)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var json = Serialize(snapshots);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, json);
        File.Move(temporary, FilePath, overwrite: true);
    }
}
