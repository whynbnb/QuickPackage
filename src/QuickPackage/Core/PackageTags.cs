using System.Text.Json;

namespace QuickPackage.Core;

/// <summary>
/// User-defined tags for packages, keyed by the same stable identity as the
/// software-history catalogue. Favourite is stored as a reserved tag so a
/// starred package behaves exactly like any other tagged package and keeps
/// its tags after it is uninstalled.
/// </summary>
public sealed class PackageTagStore
{
    public const int CurrentSchema = 1;

    /// <summary>Reserved tag value used by the favourite toggle.</summary>
    public const string Favorite = "\u2605";

    /// <summary>
    /// Reserved tag for GUI desktop applications. It is derived from the
    /// system's menu entries on every refresh and is never written to the tag
    /// file, so it cannot go stale after the package is removed.
    /// </summary>
    public const string DesktopApp = "\u0000desktop";

    public int SchemaVersion { get; set; } = CurrentSchema;

    public List<PackageTagEntry> Entries { get; set; } = [];

    private readonly Dictionary<(Backend Backend, string Identity), PackageTagEntry> _index = [];

    public static string FilePath
        => Path.Combine(AppInfo.DataDirectory, "package-tags.json");

    public static PackageTagStore Load()
    {
        var store = new PackageTagStore();
        try
        {
            if (File.Exists(FilePath))
                store = Deserialize(File.ReadAllText(FilePath));
        }
        catch
        {
            // A corrupt tag file must never keep the application from starting.
            store = new PackageTagStore();
        }
        store.RebuildIndex();
        return store;
    }

    public static PackageTagStore Deserialize(string json)
    {
        var store = JsonSerializer.Deserialize(json, AppJsonContext.Default.PackageTagStore)
            ?? new PackageTagStore();
        store.Entries ??= [];
        store.Entries.RemoveAll(entry => entry is null);
        foreach (var entry in store.Entries)
        {
            entry.Name ??= string.Empty;
            entry.PackageId ??= string.Empty;
            entry.Tags ??= [];
            entry.Tags = NormalizeAll(entry.Tags);
        }
        store.RebuildIndex();
        if (store.SchemaVersion < CurrentSchema)
            store.SchemaVersion = CurrentSchema;
        return store;
    }

    public static string Serialize(PackageTagStore store)
        => JsonSerializer.Serialize(store, AppJsonContext.Default.PackageTagStore);

    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, Serialize(this));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch
        {
            // Tag persistence is best effort; the in-memory store stays usable.
        }
    }

    /// <summary>
    /// Trims a user-supplied tag and applies the length limit. NUL-prefixed
    /// values are reserved for derived tags and rejected from user input.
    /// </summary>
    public static string NormalizeTag(string value)
    {
        if (value.IndexOf('\0') >= 0)
            return string.Empty;
        var tag = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (tag.Length > 32)
        {
            var length = 32;
            if (char.IsHighSurrogate(tag[length - 1]))
                --length;
            tag = tag[..length].TrimEnd();
        }
        return tag;
    }

    public static string DisplayTag(string tag)
    {
        if (string.Equals(tag, Favorite, StringComparison.Ordinal))
            return "\u2605 " + Loc.T("Favorites");
        if (string.Equals(tag, DesktopApp, StringComparison.Ordinal))
            return Loc.T("Desktop app");
        if (PackageLanguages.LabelFor(tag) is { } language)
            return language;
        return tag;
    }

    public IReadOnlyList<string> TagsFor(
        Backend backend, string packageId, string name)
    {
        var key = PackageCatalogMerger.KeyOf(backend, packageId, name);
        return _index.TryGetValue(key, out var entry)
            ? entry.Tags
            : [];
    }

    public bool HasTag(Backend backend, string packageId, string name, string tag)
    {
        var key = PackageCatalogMerger.KeyOf(backend, packageId, name);
        return _index.TryGetValue(key, out var entry)
            && entry.Tags.Any(item => string.Equals(item, tag, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsFavorite(Backend backend, string packageId, string name)
        => HasTag(backend, packageId, name, Favorite);

    /// <summary>Finds tags for a history row that only knows the package name.</summary>
    public IReadOnlyList<string> TagsForName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return [];
        var tags = new List<string>();
        foreach (var entry in Entries)
        {
            if (!string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var tag in entry.Tags)
            {
                if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                    tags.Add(tag);
            }
        }
        return tags;
    }

    /// <summary>All tags in use, with the favourite tag first when present.</summary>
    public IReadOnlyList<string> AllTags()
    {
        var tags = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasFavorite = false;
        foreach (var entry in Entries)
        {
            foreach (var tag in entry.Tags)
            {
                if (string.Equals(tag, Favorite, StringComparison.Ordinal))
                    hasFavorite = true;
                else if (tag.Length > 0)
                    tags.Add(tag);
            }
        }
        var result = new List<string>(tags.Count + 1);
        if (hasFavorite)
            result.Add(Favorite);
        result.AddRange(tags);
        return result;
    }

    public bool SetFavorite(Backend backend, string packageId, string name, bool favorite)
    {
        var current = TagsFor(backend, packageId, name);
        var hasFavorite = current.Contains(Favorite, StringComparer.Ordinal);
        if (hasFavorite == favorite)
            return false;

        var tags = current
            .Where(tag => !string.Equals(tag, Favorite, StringComparison.Ordinal))
            .ToList();
        if (favorite)
            tags.Insert(0, Favorite);
        return SetTags(backend, packageId, name, tags);
    }

    /// <summary>Replaces the tag list of one package. Empty lists drop the entry.</summary>
    public bool SetTags(
        Backend backend, string packageId, string name, IEnumerable<string> tags)
    {
        var normalized = NormalizeAll(tags);
        var key = PackageCatalogMerger.KeyOf(backend, packageId, name);
        if (normalized.Count == 0)
        {
            if (!_index.Remove(key, out var removed))
                return false;
            Entries.Remove(removed);
            return true;
        }

        if (!_index.TryGetValue(key, out var entry))
        {
            entry = new PackageTagEntry
            {
                Backend = backend,
                PackageId = packageId,
                Name = name,
            };
            Entries.Add(entry);
            _index[key] = entry;
        }
        else
        {
            entry.Backend = backend;
            entry.PackageId = packageId;
            entry.Name = name;
        }

        if (entry.Tags.SequenceEqual(normalized, StringComparer.OrdinalIgnoreCase))
            return false;
        entry.Tags = normalized;
        return true;
    }

    /// <summary>Removes one tag from every package that carries it.</summary>
    public bool RemoveTagEverywhere(string tag)
    {
        var changed = false;
        for (var i = Entries.Count - 1; i >= 0; --i)
        {
            var entry = Entries[i];
            var before = entry.Tags.Count;
            entry.Tags.RemoveAll(item =>
                string.Equals(item, tag, StringComparison.OrdinalIgnoreCase));
            if (entry.Tags.Count == before)
                continue;
            changed = true;
            if (entry.Tags.Count == 0)
            {
                _index.Remove(PackageCatalogMerger.KeyOf(
                    entry.Backend, entry.PackageId, entry.Name));
                Entries.RemoveAt(i);
            }
        }
        return changed;
    }

    private static List<string> NormalizeAll(IEnumerable<string> tags)
    {
        var result = new List<string>();
        foreach (var raw in tags)
        {
            if (raw is null)
                continue;
            var tag = string.Equals(raw, Favorite, StringComparison.Ordinal)
                ? Favorite
                : NormalizeTag(raw);
            if (tag.Length == 0)
                continue;
            if (!result.Contains(tag, StringComparer.OrdinalIgnoreCase))
                result.Add(tag);
        }
        return result;
    }

    private void RebuildIndex()
    {
        _index.Clear();
        for (var i = Entries.Count - 1; i >= 0; --i)
        {
            var entry = Entries[i];
            if (entry.Tags.Count == 0 || string.IsNullOrWhiteSpace(entry.Name))
            {
                Entries.RemoveAt(i);
                continue;
            }
            var key = PackageCatalogMerger.KeyOf(
                entry.Backend, entry.PackageId, entry.Name);
            if (_index.TryGetValue(key, out var existing))
            {
                foreach (var tag in entry.Tags)
                {
                    if (!existing.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                        existing.Tags.Add(tag);
                }
                Entries.RemoveAt(i);
                continue;
            }
            _index[key] = entry;
        }
    }
}

public sealed class PackageTagEntry
{
    public Backend Backend { get; set; }
    public string PackageId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
}
