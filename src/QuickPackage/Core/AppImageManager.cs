using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace QuickPackage.Core;

/// <summary>An AppImage integrated into the user's application menu.</summary>
public sealed class AppImageEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Categories { get; set; } = string.Empty;
    public string Exec { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string IconPath { get; set; } = string.Empty;
    public string DesktopFilePath { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTimeOffset InstalledAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>Metadata read from an AppImage before it is installed.</summary>
public sealed class AppImageInspection
{
    public string SourcePath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Categories { get; set; } = string.Empty;
    public string Exec { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public string DesktopFileName { get; set; } = string.Empty;
    public string StartupWMClass { get; set; } = string.Empty;
    public string MimeType { get; set; } = string.Empty;
    public bool Terminal { get; set; }
    public long Size { get; set; }
    public byte[]? IconBytes { get; set; }
    public string IconExtension { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;

    public bool Ok => Error.Length == 0;
}

/// <summary>
/// Reads AppImage metadata and manages the copies QuickPackage integrates into
/// the application menu. AppImages are self-contained, so this intentionally
/// stays separate from the pacman/Flatpak/cargo package managers.
/// </summary>
public sealed partial class AppImageManager
{
    private static readonly string[] IconExtensions =
        [".png", ".svg", ".jpg", ".jpeg", ".webp", ".xpm"];

    public static string DataHome => AppInfo.DataHome;

    /// <summary>Directory holding the installed AppImages and the manifest.</summary>
    public static string RootDirectory
        => Path.Combine(AppInfo.DataDirectory, "appimages");

    public static string ApplicationsDirectory
        => Path.Combine(DataHome, "applications");

    public static string ManifestPath => Path.Combine(RootDirectory, "index.json");

    public IReadOnlyList<AppImageEntry> LoadInstalled()
    {
        var entries = ReadManifest();
        var missing = entries
            .Where(entry => entry.FilePath.Length == 0 || !File.Exists(entry.FilePath))
            .ToList();
        var remaining = entries.Where(entry => !missing.Contains(entry)).ToList();
        foreach (var entry in missing)
        {
            TryDeleteOwnedDesktopEntry(entry.DesktopFilePath, entry.Id, remaining);
            if (ManagedDirectoryFor(entry) is { } directory)
                TryDeleteDirectory(directory);
            else
                TryDeleteLooseEntryFiles(entry, remaining);
        }
        if (missing.Count > 0)
        {
            entries.RemoveAll(entry => missing.Contains(entry));
            WriteManifest(entries);
            UpdateDesktopDatabase();
        }

        // Older installs may have been captured before the file-name fallback
        // understood platform suffixes such as _linux_x64. Recover the version
        // from the original download name so existing entries heal in place.
        var recovered = false;
        foreach (var entry in entries)
        {
            if (entry.Version.Length > 0 || entry.OriginalFileName.Length == 0)
                continue;
            var version = ParseFileName(entry.OriginalFileName).Version;
            if (version.Length == 0)
                continue;
            entry.Version = version;
            recovered = true;
        }
        if (recovered)
            WriteManifest(entries);

        return entries
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Version, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<AppImageInspection> InspectAsync(
        string path, CancellationToken cancellationToken)
    {
        var result = new AppImageInspection { SourcePath = path };
        string? workDirectory = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                result.Error = Loc.T("The selected file does not exist.");
                return result;
            }
            result.Size = info.Length;
            if (!HasAppImageHeader(path))
            {
                result.Error = Loc.T("This is not an AppImage file.");
                return result;
            }

            result.Architecture = ReadArchitecture(path);
            var extracted = await ExtractAsync(path, cancellationToken).ConfigureAwait(false);
            workDirectory = extracted?.WorkDirectory;
            if (extracted is null)
            {
                result.Error = Loc.T(
                    "Could not extract the AppImage. The file may be damaged or not an AppImage.");
                return result;
            }

            ParseMetadata(result, extracted.RootDirectory);
        }
        catch (OperationCanceledException)
        {
            result.Error = Loc.T("Cancelled");
        }
        catch (Exception exception)
        {
            result.Error = exception.Message;
        }
        finally
        {
            if (workDirectory is not null)
                TryDeleteDirectory(workDirectory);
        }
        return result;
    }

    public Task<AppImageEntry> InstallAsync(
        AppImageInspection inspection, CancellationToken cancellationToken)
        => Task.Run(() => Install(inspection), cancellationToken);

    private AppImageEntry Install(AppImageInspection inspection)
    {
        if (!inspection.Ok)
            throw new InvalidOperationException(inspection.Error);
        if (!File.Exists(inspection.SourcePath))
            throw new FileNotFoundException(inspection.SourcePath);

        // An id derived from the display name collides for names whose ASCII
        // slug is empty (for example Chinese-only names) or differs only by
        // punctuation. Keep the familiar id when it is free or belongs to the
        // same application, and add a stable name hash when it is occupied by
        // a different application.
        var entries = ReadManifest();
        var id = MakeId(inspection.Name);
        var previous = entries.FirstOrDefault(existing => existing.Id == id);
        if (previous is not null
            && !string.Equals(previous.Name, inspection.Name, StringComparison.Ordinal))
        {
            id += "-" + ShortHash(inspection.Name);
            previous = entries.FirstOrDefault(existing => existing.Id == id);
        }
        if (previous is not null && !IsSameApplication(previous, inspection))
        {
            // Two different AppImages can still share one display name. Keep
            // the plain id for the first and give later ones a suffix derived
            // from the application itself, so reinstalling replaces the right
            // entry instead of silently evicting the other app.
            id = UniqueId(entries, id, ApplicationIdentity(inspection), inspection);
            previous = entries.FirstOrDefault(existing => existing.Id == id);
        }

        var directory = Path.Combine(RootDirectory, id);
        Directory.CreateDirectory(directory);

        var target = Path.Combine(directory, id + ".AppImage");
        if (!string.Equals(
                Path.GetFullPath(inspection.SourcePath),
                Path.GetFullPath(target),
                StringComparison.Ordinal))
        {
            CopyFileAtomically(inspection.SourcePath, target);
        }
        SetExecutable(target);

        // Replace a previous icon even when the new file uses another format.
        foreach (var oldIcon in Directory.EnumerateFiles(directory, "icon.*"))
            TryDelete(oldIcon);

        var iconPath = string.Empty;
        if (inspection.IconBytes is { Length: > 0 } bytes
            && inspection.IconExtension.Length > 0)
        {
            iconPath = Path.Combine(directory, "icon." + inspection.IconExtension);
            File.WriteAllBytes(iconPath, bytes);
        }

        // Read the manifest before writing so a reinstall can reuse its own
        // desktop file and clean up the previous path afterwards.
        var desktopFilePath = ResolveDesktopFilePath(id, inspection, previous, entries);

        var entry = new AppImageEntry
        {
            Id = id,
            Name = inspection.Name,
            Version = inspection.Version,
            Description = inspection.Description,
            Categories = inspection.Categories,
            Exec = inspection.Exec,
            Architecture = inspection.Architecture,
            FilePath = target,
            IconPath = iconPath,
            DesktopFilePath = desktopFilePath,
            OriginalFileName = Path.GetFileName(inspection.SourcePath),
            Size = new FileInfo(target).Length,
            InstalledAt = DateTimeOffset.Now,
        };
        WriteDesktopEntry(entry, inspection);

        entries.RemoveAll(existing => existing.Id == id);
        entries.Add(entry);
        WriteManifest(entries);

        // A reinstall may move the desktop entry (for example from the old
        // quickpackage-<id> name to the embedded application id). Remove the
        // old file once the new one is safely recorded.
        if (previous is not null
            && !PathsEqual(previous.DesktopFilePath, desktopFilePath))
        {
            TryDeleteOwnedDesktopEntry(previous.DesktopFilePath, id, entries);
        }

        UpdateDesktopDatabase();
        return entry;
    }

    public void Remove(AppImageEntry entry)
    {
        var entries = ReadManifest();
        var stored = entries.FirstOrDefault(existing => existing.Id == entry.Id);
        if (stored is null)
            return;

        entries.RemoveAll(existing => existing.Id == entry.Id);
        WriteManifest(entries);

        TryDeleteOwnedDesktopEntry(stored.DesktopFilePath, stored.Id, entries);
        if (ManagedDirectoryFor(stored) is { } directory)
        {
            TryDeleteDirectory(directory);
        }
        else
        {
            TryDeleteLooseEntryFiles(stored, entries);
        }
        UpdateDesktopDatabase();
    }

    public static void Run(AppImageEntry entry)
    {
        if (!File.Exists(entry.FilePath))
            throw new FileNotFoundException(entry.FilePath);

        var startInfo = new ProcessStartInfo
        {
            FileName = entry.FilePath,
            WorkingDirectory = Path.GetDirectoryName(entry.FilePath) ?? DataHome,
            UseShellExecute = false,
        };
        if (!HasFuse())
            startInfo.Environment["APPIMAGE_EXTRACT_AND_RUN"] = "1";
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(Loc.T("Could not start the AppImage."));
    }

    public static void OpenFolder(AppImageEntry entry)
    {
        var directory = Path.GetDirectoryName(entry.FilePath);
        if (string.IsNullOrEmpty(directory))
            return;

        var startInfo = new ProcessStartInfo { UseShellExecute = false };
        if (CommandRunner.HasExecutable("xdg-open"))
        {
            startInfo.FileName = "xdg-open";
            startInfo.ArgumentList.Add(directory);
        }
        else
        {
            startInfo.FileName = "gio";
            startInfo.ArgumentList.Add("open");
            startInfo.ArgumentList.Add(directory);
        }
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(Loc.T("Could not open the folder."));
    }

    public static string MakeId(string name)
    {
        var builder = new StringBuilder();
        foreach (var character in name.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(character);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }
        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
            slug = "appimage";
        return slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
    }

    /// <summary>Short deterministic suffix that distinguishes colliding ids.</summary>
    private static string ShortHash(string value)
    {
        var hash = 2166136261u;
        foreach (var character in value)
        {
            hash ^= character;
            hash *= 16777619u;
        }
        return hash.ToString("x8");
    }

    /// <summary>
    /// Whether an installed entry is the same application as a fresh
    /// inspection. The embedded desktop Exec (or, for older entries, the
    /// original file name) survives an upgrade, while two apps that merely
    /// share a display name usually differ there.
    /// </summary>
    private static bool IsSameApplication(
        AppImageEntry existing, AppImageInspection inspection)
    {
        if (!string.Equals(existing.Name, inspection.Name, StringComparison.Ordinal))
            return false;
        if (existing.Exec.Length > 0 && inspection.Exec.Length > 0)
            return string.Equals(existing.Exec, inspection.Exec, StringComparison.Ordinal);
        var sourceName = Path.GetFileName(inspection.SourcePath);
        return sourceName.Length > 0
            && string.Equals(
                existing.OriginalFileName, sourceName, StringComparison.Ordinal);
    }

    private static string ApplicationIdentity(AppImageInspection inspection)
    {
        if (inspection.Exec.Length > 0)
            return inspection.Exec;
        if (inspection.DesktopFileName.Length > 0)
            return inspection.DesktopFileName;
        return Path.GetFileName(inspection.SourcePath);
    }

    /// <summary>
    /// Returns a stable id for an application whose plain slug is taken by a
    /// different app, reusing that id when this application already owns it.
    /// </summary>
    private static string UniqueId(
        IReadOnlyList<AppImageEntry> entries, string baseId, string identity,
        AppImageInspection inspection)
    {
        var stem = baseId + "-" + ShortHash(identity);
        var candidate = stem;
        for (var suffix = 2; ; ++suffix)
        {
            var existing = entries.FirstOrDefault(entry => entry.Id == candidate);
            if (existing is null || IsSameApplication(existing, inspection))
                return candidate;
            candidate = stem + "-" + suffix.ToString();
        }
    }

    // --------------------------------------------------------------- metadata

    private static void ParseMetadata(AppImageInspection result, string root)
    {
        var desktopFile = FindDesktopFile(root, result.SourcePath);
        var values = desktopFile is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : ParseDesktopFile(desktopFile);

        if (desktopFile is not null)
            result.DesktopFileName = Path.GetFileName(desktopFile);

        result.Name = values.GetValueOrDefault("Name", string.Empty).Trim();
        result.Description = values.GetValueOrDefault("Comment", string.Empty).Trim();
        result.Categories = values.GetValueOrDefault("Categories", string.Empty).Trim();
        result.Exec = values.GetValueOrDefault("Exec", string.Empty).Trim();
        result.Version = values.GetValueOrDefault("X-AppImage-Version", string.Empty).Trim();
        result.StartupWMClass = values.GetValueOrDefault("StartupWMClass", string.Empty).Trim();
        result.MimeType = values.GetValueOrDefault("MimeType", string.Empty).Trim();
        result.Terminal = string.Equals(
            values.GetValueOrDefault("Terminal"), "true", StringComparison.OrdinalIgnoreCase);

        var fallback = ParseFileName(result.SourcePath);
        if (result.Name.Length == 0)
            result.Name = fallback.Name;
        if (result.Name.Length == 0)
            result.Name = "AppImage";
        if (result.Version.Length == 0)
            result.Version = ReadEmbeddedVersion(root, result);
        // The release file name is only the last resort. Many AppImages omit
        // X-AppImage-Version, but the extracted tree often still ships an
        // AppStream release or an application VERSION file.
        if (result.Version.Length == 0)
            result.Version = fallback.Version;

        result.IconBytes = FindIcon(
            root, values.GetValueOrDefault("Icon", string.Empty), out var extension);
        result.IconExtension = extension;
    }

    /// <summary>
    /// AppImages have no mandatory version field. Prefer standardized or
    /// application-provided metadata inside the extracted tree over guessing
    /// from the download file name.
    /// </summary>
    private static string ReadEmbeddedVersion(string root, AppImageInspection result)
    {
        var appStream = ReadAppStreamVersion(root);
        if (appStream.Length > 0)
            return appStream;

        var rootVersion = ReadVersionValue(Path.Combine(root, "VERSION"));
        if (rootVersion.Length == 0)
            rootVersion = ReadVersionValue(Path.Combine(root, "version"));
        if (rootVersion.Length > 0)
            return rootVersion;

        var docRoot = Path.Combine(root, "usr", "share", "doc");
        if (!Directory.Exists(docRoot))
            return string.Empty;

        var stems = VersionStems(result);
        var unmatched = new List<string>();
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(docRoot))
            {
                string? versionFile;
                try
                {
                    versionFile = Directory.EnumerateFiles(directory)
                        .FirstOrDefault(file => string.Equals(
                            Path.GetFileName(file), "VERSION",
                            StringComparison.OrdinalIgnoreCase));
                }
                catch
                {
                    continue;
                }
                if (versionFile is null)
                    continue;
                var version = ReadVersionValue(versionFile);
                if (version.Length == 0)
                    continue;
                var directoryName = NormalizeIdentity(Path.GetFileName(directory));
                if (stems.Any(stem => IdentitiesMatch(directoryName, stem)))
                    return version;
                unmatched.Add(version);
            }
        }
        catch
        {
            // Metadata extraction is best effort.
        }

        // Exactly one app VERSION file is still useful when its directory name
        // differs from the desktop or executable name.
        return unmatched.Count == 1 ? unmatched[0] : string.Empty;
    }

    private static string ReadAppStreamVersion(string root)
    {
        foreach (var relative in new[] { "usr/share/metainfo", "usr/share/appdata" })
        {
            var directory = Path.Combine(root,
                relative.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(directory))
                continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.xml");
            }
            catch
            {
                continue;
            }
            foreach (var file in files)
            {
                var version = ReadAppStreamVersionFile(file);
                if (version.Length > 0)
                    return version;
            }
        }
        return string.Empty;
    }

    private static string ReadAppStreamVersionFile(string path)
    {
        try
        {
            using var reader = XmlReader.Create(path, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            var document = XDocument.Load(reader);
            // AppStream requires releases to be listed newest first.
            foreach (var release in document.Descendants()
                         .Where(element => element.Name.LocalName == "release"))
            {
                var version = NormalizeVersion(
                    (string?)release.Attribute("version") ?? string.Empty);
                if (version.Length > 0)
                    return version;
            }
        }
        catch
        {
            // A malformed metadata file must not break inspection.
        }
        return string.Empty;
    }

    private static string ReadVersionValue(string path)
    {
        try
        {
            if (!File.Exists(path))
                return string.Empty;
            using var reader = new StreamReader(path);
            for (var line = 0; line < 5; ++line)
            {
                var text = reader.ReadLine();
                if (text is null)
                    break;
                var version = NormalizeVersion(text);
                if (version.Length > 0)
                    return version;
            }
        }
        catch
        {
            // Ignore an unreadable VERSION file.
        }
        return string.Empty;
    }

    private static string NormalizeVersion(string raw)
    {
        var value = raw.Trim().Trim('"', '\'');
        if (value.Length == 0 || value.Length > 80)
            return string.Empty;
        var equals = value.LastIndexOf('=');
        if (equals >= 0 && equals < value.Length - 1)
            value = value[(equals + 1)..].Trim();
        var colon = value.LastIndexOf(':');
        if (colon >= 0 && colon < value.Length - 1)
            value = value[(colon + 1)..].Trim();
        if (value.Contains(' '))
        {
            var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            value = parts.Length > 0 ? parts[^1] : string.Empty;
        }
        if (value.Length > 1 && value[0] is 'v' or 'V'
            && char.IsAsciiDigit(value[1]))
        {
            value = value[1..];
        }
        return VersionToken().IsMatch(value) ? value : string.Empty;
    }

    private static HashSet<string> VersionStems(AppImageInspection result)
    {
        var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? value)
        {
            var normalized = NormalizeIdentity(value);
            if (normalized.Length >= 3)
                stems.Add(normalized);
        }
        Add(result.Name);
        Add(Path.GetFileNameWithoutExtension(result.DesktopFileName));
        Add(Path.GetFileNameWithoutExtension(result.SourcePath));
        Add(ExecutableStem(result.Exec));
        return stems;
    }

    private static string ExecutableStem(string exec)
    {
        var first = exec.Trim().Split(' ', '\t')[0].Trim('"', '\'');
        if (first.Length == 0)
            return string.Empty;
        var name = Path.GetFileNameWithoutExtension(Path.GetFileName(first));
        foreach (var suffix in new[] { "-native", "-bin", "-app", "-gtk", "-qt", "-cli" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && name.Length > suffix.Length)
            {
                name = name[..^suffix.Length];
                break;
            }
        }
        return name;
    }

    private static string NormalizeIdentity(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsAsciiLetterOrDigit(character))
                builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }

    private static bool IdentitiesMatch(string left, string right)
        => left.Length >= 3
           && right.Length >= 3
           && (left.Contains(right, StringComparison.Ordinal)
               || right.Contains(left, StringComparison.Ordinal));

    private static string? FindDesktopFile(string root, string sourcePath)
    {
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*.desktop", SearchOption.AllDirectories)
                .ToList();
        }
        catch
        {
            return null;
        }
        if (files.Count == 0)
            return null;

        var sourceName = Path.GetFileNameWithoutExtension(sourcePath);
        return files
            .OrderBy(file =>
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (string.Equals(name, sourceName, StringComparison.OrdinalIgnoreCase))
                    return 0;
                if (string.Equals(
                        Path.GetDirectoryName(file), root, StringComparison.Ordinal))
                    return 1;
                return 2;
            })
            .ThenBy(file => file, StringComparer.Ordinal)
            .First();
    }

    private static Dictionary<string, string> ParseDesktopFile(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var section = string.Empty;
        try
        {
            foreach (var rawLine in File.ReadAllLines(path))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    section = line[1..^1];
                    continue;
                }
                if (!string.Equals(section, "Desktop Entry", StringComparison.Ordinal))
                    continue;
                var equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                var key = line[..equals].Trim();
                var value = UnescapeDesktopValue(line[(equals + 1)..].Trim());
                values[key] = value;
            }
        }
        catch
        {
            // A malformed desktop file must not block installation.
        }
        return values;
    }

    private static string UnescapeDesktopValue(string value)
    {
        if (!value.Contains('\\'))
            return value;
        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; ++index)
        {
            if (value[index] != '\\' || index + 1 >= value.Length)
            {
                builder.Append(value[index]);
                continue;
            }
            var escaped = value[++index];
            builder.Append(escaped switch
            {
                's' => ' ',
                'n' => '\n',
                't' => '\t',
                'r' => '\r',
                '\\' => '\\',
                ';' => ';',
                _ => escaped,
            });
        }
        return builder.ToString();
    }

    private static byte[]? FindIcon(string root, string iconName, out string extension)
    {
        extension = string.Empty;
        var resolved = ResolveIconPath(root, iconName);
        if (resolved is not null)
            return ReadIcon(resolved, out extension);

        var dirIcon = Path.Combine(root, ".DirIcon");
        if (SafeIconPath(root, dirIcon) is { } safeDirIcon)
        {
            var bytes = ReadIcon(safeDirIcon, out extension);
            if (bytes is not null)
                return bytes;
        }

        var largest = FindLargestIcon(root);
        return largest is null ? null : ReadIcon(largest, out extension);
    }

    private static string? ResolveIconPath(string root, string iconName)
    {
        if (string.IsNullOrWhiteSpace(iconName))
            return null;

        var name = iconName.Trim();
        var relative = name.TrimStart('/');
        var fileName = Path.GetFileName(relative);

        foreach (var extension in IconExtensions)
        {
            foreach (var candidate in new[]
                     {
                         Path.Combine(root, relative + extension),
                         Path.Combine(root, "usr/share/pixmaps", fileName + extension),
                     })
            {
                if (SafeIconPath(root, candidate) is { } safe)
                    return safe;
            }
        }

        if (SafeIconPath(root, Path.Combine(root, relative)) is { } direct)
            return direct;

        foreach (var directory in IconDirectories(root))
        {
            foreach (var extension in IconExtensions)
            {
                var directPath = Path.Combine(directory, fileName + extension);
                if (SafeIconPath(root, directPath) is { } safe)
                    return safe;
                try
                {
                    var nested = Directory
                        .EnumerateFiles(directory, fileName + extension, SearchOption.AllDirectories)
                        .FirstOrDefault(file => SafeIconPath(root, file) is not null);
                    if (nested is not null)
                        return SafeIconPath(root, nested);
                }
                catch
                {
                    // Ignore unreadable icon directories.
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Returns the icon path only when it stays inside the extracted AppImage
    /// and its final symlink target does too. The embedded desktop file is
    /// untrusted input, so an Icon value containing ".." must not be able to
    /// read files outside the extraction directory.
    /// </summary>
    private static string? SafeIconPath(string root, string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var rootPath = Path.GetFullPath(root);
            var fullPath = Path.GetFullPath(path);
            if (!IsWithinRoot(rootPath, fullPath))
                return null;
            var canonicalRoot = ResolveCanonicalPath(rootPath, 0);
            var canonicalPath = ResolveCanonicalPath(fullPath, 0);
            if (canonicalRoot is null
                || canonicalPath is null
                || !IsWithinRoot(canonicalRoot, canonicalPath))
            {
                return null;
            }
            return canonicalPath;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves every symlink along an absolute path, including intermediate
    /// directory links. Returns null for loops, missing targets or errors.
    /// </summary>
    private static string? ResolveCanonicalPath(string fullPath, int depth)
    {
        if (depth > 40)
            return null;
        try
        {
            var normalized = Path.GetFullPath(fullPath);
            var root = Path.GetPathRoot(normalized) ?? string.Empty;
            var parts = normalized[root.Length..].Split(
                Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            for (var index = 0; index < parts.Length; ++index)
            {
                var part = parts[index];
                if (part == ".")
                    continue;
                if (part == "..")
                {
                    current = Path.GetDirectoryName(
                        current.TrimEnd(Path.DirectorySeparatorChar)) ?? root;
                    continue;
                }
                var candidate = Path.Combine(current, part);
                string? link;
                try
                {
                    link = Directory.Exists(candidate)
                        ? new DirectoryInfo(candidate).LinkTarget
                        : new FileInfo(candidate).LinkTarget;
                }
                catch
                {
                    link = null;
                }
                if (!string.IsNullOrEmpty(link))
                {
                    var target = Path.IsPathRooted(link)
                        ? link
                        : Path.Combine(current, link);
                    for (var rest = index + 1; rest < parts.Length; ++rest)
                        target = Path.Combine(target, parts[rest]);
                    return ResolveCanonicalPath(target, depth + 1);
                }
                current = candidate;
            }
            return current;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsWithinRoot(string root, string path)
    {
        try
        {
            var rootPath = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return path.StartsWith(rootPath, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static string? FindLargestIcon(string root)
    {
        string? best = null;
        long bestLength = 0;
        foreach (var directory in IconDirectories(root))
        {
            if (!Directory.Exists(directory))
                continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(
                             directory, "*.*", SearchOption.AllDirectories))
                {
                    var extension = Path.GetExtension(file);
                    if (!IconExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                        continue;
                    var safe = SafeIconPath(root, file);
                    if (safe is null)
                        continue;
                    var length = new FileInfo(safe).Length;
                    if (length <= bestLength)
                        continue;
                    best = safe;
                    bestLength = length;
                }
            }
            catch
            {
                // Ignore unreadable icon directories.
            }
        }
        return best;
    }

    private static IEnumerable<string> IconDirectories(string root)
    {
        yield return Path.Combine(root, "usr/share/icons");
        yield return Path.Combine(root, "usr/share/pixmaps");
        yield return Path.Combine(root, "icons");
        yield return root;
    }

    private static byte[]? ReadIcon(string path, out string extension)
    {
        extension = string.Empty;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > 16 * 1024 * 1024)
                return null;
            var bytes = File.ReadAllBytes(path);
            extension = DetectImageExtension(path, bytes);
            return extension.Length == 0 ? null : bytes;
        }
        catch
        {
            return null;
        }
    }

    private static string DetectImageExtension(string path, byte[] bytes)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (extension is "png" or "svg" or "jpg" or "jpeg" or "webp")
            return extension;

        if (bytes.Length >= 8
            && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return "png";
        if (bytes.Length >= 3
            && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "jpg";
        if (bytes.Length >= 12
            && bytes[0] == (byte)'R' && bytes[1] == (byte)'I'
            && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E'
            && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
            return "webp";
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 256));
        if (head.Contains("<svg", StringComparison.OrdinalIgnoreCase)
            || head.Contains("<?xml", StringComparison.OrdinalIgnoreCase))
            return "svg";
        return string.Empty;
    }

    private static (string Name, string Version) ParseFileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        // AppImage release names commonly end in _linux_x64,
        // -linux-amd64 or just -x86_64. Strip those as a unit before looking
        // for the version, otherwise the version is no longer at the end.
        name = PlatformSuffix().Replace(name, string.Empty);
        name = PlatformOnlySuffix().Replace(name, string.Empty);
        var match = VersionSuffix().Match(name);
        if (!match.Success)
            return (name, string.Empty);
        return (match.Groups["name"].Value.TrimEnd('-', '_', ' '),
            match.Groups["version"].Value);
    }

    // ---------------------------------------------------------------- desktop

    /// <summary>
    /// Picks the desktop file name for an installed AppImage. The embedded
    /// desktop basename is the Wayland app id in most AppImages, so preferring
    /// it lets KWin and the task bar match the window to the launcher. A file
    /// owned by someone else is never overwritten; in that case the stable
    /// quickpackage-&lt;id&gt; name is used instead.
    /// </summary>
    private static string ResolveDesktopFilePath(
        string id, AppImageInspection inspection, AppImageEntry? previous,
        IReadOnlyList<AppImageEntry> entries)
    {
        Directory.CreateDirectory(ApplicationsDirectory);

        var embedded = GetSafeDesktopFileName(inspection.DesktopFileName);
        if (embedded is not null)
        {
            var candidate = Path.Combine(ApplicationsDirectory, embedded);
            if (CanUseDesktopPath(candidate, id, previous, entries))
                return candidate;
        }

        var fallback = Path.Combine(ApplicationsDirectory,
            "quickpackage-" + id + ".desktop");
        if (CanUseDesktopPath(fallback, id, previous, entries))
            return fallback;

        // The fallback itself is occupied by a foreign or unknown legacy
        // file. Keep the QuickPackage prefix and pick an unused suffix rather
        // than overwriting a file we do not own.
        for (var suffix = 2; suffix < 1000; ++suffix)
        {
            var alternate = Path.Combine(ApplicationsDirectory,
                "quickpackage-" + id + "-" + suffix.ToString() + ".desktop");
            if (CanUseDesktopPath(alternate, id, previous, entries))
                return alternate;
        }
        throw new IOException("Could not find an available desktop entry file name.");
    }

    /// <summary>
    /// Validates an embedded desktop file name and strips any unsuitable
    /// characters. Only a basename is accepted; the original case is kept
    /// because Wayland app ids and Linux file names are case-sensitive.
    /// </summary>
    private static string? GetSafeDesktopFileName(string? fileName)
    {
        var stem = GetDesktopStem(fileName);
        if (stem.Length == 0)
            return null;
        var sanitized = SanitizeDesktopStem(stem);
        if (sanitized.Length == 0 || sanitized is "." or "..")
            return null;
        return sanitized + ".desktop";
    }

    /// <summary>
    /// Returns the basename minus ".desktop", or an empty string when the
    /// value is not usable as a desktop entry file name.
    /// </summary>
    private static string GetDesktopStem(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return string.Empty;
        var name = fileName.Trim();
        if (name is "." or "..")
            return string.Empty;
        if (name.Contains('/') || name.Contains('\\'))
            return string.Empty;
        if (!name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        var stem = name[..^".desktop".Length];
        if (stem.Length == 0 || stem is "." or "..")
            return string.Empty;
        return stem;
    }

    private static string SanitizeDesktopStem(string stem)
    {
        var builder = new StringBuilder(stem.Length);
        foreach (var character in stem)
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
        return builder.ToString().Trim('-');
    }

    private static bool CanUseDesktopPath(
        string path, string id, AppImageEntry? previous,
        IReadOnlyList<AppImageEntry> entries)
    {
        var fullPath = Path.GetFullPath(path);

        // A different QuickPackage entry already claims this path.
        foreach (var entry in entries)
        {
            if (entry.Id == id || string.IsNullOrEmpty(entry.DesktopFilePath))
                continue;
            if (PathsEqual(entry.DesktopFilePath, fullPath))
                return false;
        }

        if (!File.Exists(fullPath))
            return !Directory.Exists(fullPath);

        var owner = ReadDesktopEntryOwner(fullPath);
        if (owner is null)
            return false;
        if (owner.Length == 0)
        {
            // A legacy entry has no id marker; only reuse it when it is this
            // installation's previous desktop file.
            return previous is not null
                && PathsEqual(previous.DesktopFilePath, fullPath);
        }
        return string.Equals(owner, id, StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns null for a foreign desktop file, the owner id for one written
    /// by this version, or an empty string for a QuickPackage entry written
    /// before the id marker was added.
    /// </summary>
    private static string? ReadDesktopEntryOwner(string path)
    {
        var values = ParseDesktopFile(path);
        if (!values.TryGetValue("X-QuickPackage-AppImage", out var marker)
            || !string.Equals(marker, "true", StringComparison.OrdinalIgnoreCase))
            return null;
        return values.GetValueOrDefault("X-QuickPackage-AppImage-Id", string.Empty).Trim();
    }

    private static void TryDeleteOwnedDesktopEntry(
        string path, string id, IReadOnlyList<AppImageEntry> remaining)
    {
        if (string.IsNullOrEmpty(path)
            || !IsWithinDirectory(ApplicationsDirectory, path))
        {
            return;
        }
        if (remaining.Any(entry => PathsEqual(entry.DesktopFilePath, path)))
            return;

        var owner = ReadDesktopEntryOwner(path);
        if (owner is null)
            return;
        var owned = owner.Length == 0
            ? string.Equals(Path.GetFileName(path),
                "quickpackage-" + id + ".desktop", StringComparison.Ordinal)
            : string.Equals(owner, id, StringComparison.Ordinal);
        if (owned)
            TryDelete(path);
    }

    private static bool PathsEqual(string left, string right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
            return string.Equals(left, right, StringComparison.Ordinal);
        try
        {
            return string.Equals(
                Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.Ordinal);
        }
        catch
        {
            return string.Equals(left, right, StringComparison.Ordinal);
        }
    }

    private static string ResolveStartupWMClass(
        AppImageInspection inspection, AppImageEntry entry)
    {
        var explicitClass = SanitizeDesktopValue(inspection.StartupWMClass);
        if (explicitClass.Length > 0)
            return explicitClass;

        // AppImages usually use their embedded desktop basename as the
        // Wayland app id. Keep that value even when the desktop file itself
        // had to fall back to quickpackage-<id>.desktop.
        var embedded = GetDesktopStem(inspection.DesktopFileName);
        if (embedded.Length > 0)
            return embedded;

        return Path.GetFileNameWithoutExtension(entry.DesktopFilePath);
    }

    private static void WriteDesktopEntry(AppImageEntry entry, AppImageInspection inspection)
    {
        Directory.CreateDirectory(ApplicationsDirectory);
        var lines = new List<string>
        {
            "[Desktop Entry]",
            "Type=Application",
            "Version=1.0",
            "Name=" + SanitizeDesktopValue(entry.Name),
        };
        if (entry.Description.Length > 0)
            lines.Add("Comment=" + SanitizeDesktopValue(entry.Description));

        var directory = Path.GetDirectoryName(entry.FilePath);
        if (!string.IsNullOrEmpty(directory))
            lines.Add("Path=" + directory);

        var fieldCode = inspection.Exec.Contains("%F", StringComparison.Ordinal) ? "%F" : "%U";
        var exec = QuoteDesktopExec(entry.FilePath) + " " + fieldCode;
        if (!HasFuse())
            exec = "env APPIMAGE_EXTRACT_AND_RUN=1 " + exec;
        lines.Add("Exec=" + exec);
        if (entry.IconPath.Length > 0)
            lines.Add("Icon=" + entry.IconPath);
        lines.Add("Terminal=" + (inspection.Terminal ? "true" : "false"));
        if (entry.Categories.Length > 0)
            lines.Add("Categories=" + SanitizeDesktopValue(entry.Categories));
        // Wayland app ids normally equal the embedded desktop basename. Write
        // the field even when the file name had to fall back so KWin can
        // still group the window with this launcher.
        lines.Add("StartupWMClass=" + SanitizeDesktopValue(
            ResolveStartupWMClass(inspection, entry)));
        if (inspection.MimeType.Length > 0)
            lines.Add("MimeType=" + SanitizeDesktopValue(inspection.MimeType));
        if (entry.Version.Length > 0)
            lines.Add("X-AppImage-Version=" + SanitizeDesktopValue(entry.Version));
        lines.Add("X-QuickPackage-AppImage=true");
        lines.Add("X-QuickPackage-AppImage-Id=" + SanitizeDesktopValue(entry.Id));
        File.WriteAllLines(entry.DesktopFilePath, lines);
    }

    private static string SanitizeDesktopValue(string value)
        => value.Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static string QuoteDesktopExec(string path)
        => "\"" + path
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("`", "\\`")
            .Replace("$", "\\$") + "\"";

    private static void UpdateDesktopDatabase()
    {
        if (!CommandRunner.HasExecutable("update-desktop-database"))
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                await CommandRunner.RunAsync(
                    "update-desktop-database", [ApplicationsDirectory], 15_000)
                    .ConfigureAwait(false);
            }
            catch
            {
                // The menu cache is a convenience, never a requirement.
            }
        });
    }

    // -------------------------------------------------------------- extraction

    private sealed record Extraction(string WorkDirectory, string RootDirectory);

    private static async Task<Extraction?> ExtractAsync(
        string sourcePath, CancellationToken cancellationToken)
    {
        var workDirectory = Path.Combine(
            Path.GetTempPath(), "quickpackage-appimage-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDirectory);

            var copied = false;
            var executable = sourcePath;
            if (!IsExecutable(sourcePath))
            {
                executable = Path.Combine(workDirectory, "appimage");
                await CopyExecutableAsync(
                    sourcePath, executable, cancellationToken).ConfigureAwait(false);
                copied = true;
            }

            if (!await TryExtractAsync(
                    executable, workDirectory, cancellationToken).ConfigureAwait(false))
            {
                // A noexec mount or an unusual runtime can reject the original
                // location. Retry from a private executable copy before giving up.
                if (!copied)
                {
                    TryDeleteDirectory(Path.Combine(workDirectory, "squashfs-root"));
                    executable = Path.Combine(workDirectory, "appimage");
                    await CopyExecutableAsync(
                        sourcePath, executable, cancellationToken).ConfigureAwait(false);
                    if (!await TryExtractAsync(
                            executable, workDirectory, cancellationToken).ConfigureAwait(false))
                    {
                        TryDeleteDirectory(workDirectory);
                        return null;
                    }
                }
                else
                {
                    TryDeleteDirectory(workDirectory);
                    return null;
                }
            }

            return new Extraction(
                workDirectory, Path.Combine(workDirectory, "squashfs-root"));
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(workDirectory);
            throw;
        }
        catch
        {
            TryDeleteDirectory(workDirectory);
            return null;
        }
    }

    private static Task CopyExecutableAsync(
        string sourcePath, string targetPath, CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            File.Copy(sourcePath, targetPath, overwrite: true);
            SetExecutable(targetPath);
        }, cancellationToken);

    private static async Task<bool> TryExtractAsync(
        string executable, string workDirectory, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("--appimage-extract");

        var root = Path.Combine(workDirectory, "squashfs-root");
        try
        {
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
                return false;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // The process may already have exited.
                }
                timeout.Cancel();
                await DrainExtractionOutputAsync(
                    process, stdout, stderr, timeout, 500).ConfigureAwait(false);
                throw;
            }
            await DrainExtractionOutputAsync(
                process, stdout, stderr, timeout).ConfigureAwait(false);
            return Directory.Exists(root);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static async Task DrainExtractionOutputAsync(
        Process process, Task<string> stdout, Task<string> stderr,
        CancellationTokenSource timeout, int graceMilliseconds = 2000)
    {
        var all = Task.WhenAll(stdout, stderr);
        try
        {
            var completed = await Task.WhenAny(
                all, Task.Delay(graceMilliseconds)).ConfigureAwait(false);
            if (completed == all)
            {
                await all.ConfigureAwait(false);
                return;
            }
            // A detached child inherited the pipes and kept them open. Stop
            // reading and close our ends instead of waiting forever.
            timeout.Cancel();
            try
            {
                process.StandardOutput.Close();
            }
            catch
            {
                // Already closed.
            }
            try
            {
                process.StandardError.Close();
            }
            catch
            {
                // Already closed.
            }
            await Task.WhenAny(all, Task.Delay(500)).ConfigureAwait(false);
        }
        catch
        {
            // The process exited or the stream was closed; output is optional.
        }
    }

    private static bool HasAppImageHeader(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[11];
            if (stream.Read(header) < 11)
                return false;
            // AppImages are ELF runtimes with the "AI" magic at offset 8.
            // Requiring it also keeps us from executing arbitrary ELF files
            // just because the user selected the wrong path.
            return header[0] == 0x7F
                && header[1] == (byte)'E'
                && header[2] == (byte)'L'
                && header[3] == (byte)'F'
                && header[8] == (byte)'A'
                && header[9] == (byte)'I'
                && header[10] is 1 or 2;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadArchitecture(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[20];
            if (stream.Read(header) < 20)
                return string.Empty;
            if (header[0] != 0x7F || header[1] != (byte)'E'
                || header[2] != (byte)'L' || header[3] != (byte)'F')
                return string.Empty;
            var littleEndian = header[5] == 1;
            var machine = littleEndian
                ? header[18] | (header[19] << 8)
                : header[19] | (header[18] << 8);
            return machine switch
            {
                0x03 => "x86",
                0x3E => "x86_64",
                0x28 => "arm",
                0xB7 => "aarch64",
                0xF3 => "riscv64",
                0x16 => "s390x",
                0x08 => "mips",
                _ => string.Empty,
            };
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool IsExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return false;
        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherExecute)) != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Replaces a target file through a temporary file in the same directory
    /// so an interrupted copy never leaves a truncated executable in place.
    /// </summary>
    private static void CopyFileAtomically(string source, string target)
    {
        var directory = Path.GetDirectoryName(target);
        if (string.IsNullOrEmpty(directory))
            directory = ".";
        var temporary = Path.Combine(
            directory, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(source, temporary, overwrite: false);
            SetExecutable(temporary);
            File.Move(temporary, target, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void SetExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch
        {
            // A read-only or exotic file system will surface the real error on run.
        }
    }

    private static bool HasFuse()
        => File.Exists("/dev/fuse")
            && (CommandRunner.HasExecutable("fusermount3")
                || CommandRunner.HasExecutable("fusermount"));

    // ---------------------------------------------------------------- manifest

    private static List<AppImageEntry> ReadManifest()
    {
        if (!File.Exists(ManifestPath))
            return [];
        try
        {
            var entries = JsonSerializer.Deserialize(
                File.ReadAllText(ManifestPath),
                AppJsonContext.Default.ListAppImageEntry);
            if (entries is null || entries.Any(entry => entry is null))
                throw new InvalidDataException("The AppImage manifest is empty or invalid.");
            foreach (var entry in entries)
            {
                entry.Id ??= string.Empty;
                entry.Name ??= string.Empty;
                entry.Version ??= string.Empty;
                entry.Description ??= string.Empty;
                entry.Categories ??= string.Empty;
                entry.Exec ??= string.Empty;
                entry.Architecture ??= string.Empty;
                entry.FilePath ??= string.Empty;
                entry.IconPath ??= string.Empty;
                entry.DesktopFilePath ??= string.Empty;
                entry.OriginalFileName ??= string.Empty;
                if (entry.Id.Length == 0)
                    entry.Id = MakeId(entry.Name);
            }
            if (entries.Any(entry => !IsSafeAppId(entry.Id))
                || entries.Select(entry => entry.Id)
                    .Distinct(StringComparer.Ordinal).Count() != entries.Count)
            {
                throw new InvalidDataException(
                    "The AppImage manifest contains invalid or duplicate ids.");
            }
            return entries;
        }
        catch
        {
            // A damaged manifest must never prevent the window from opening,
            // but it must not be silently overwritten either. Keep a backup
            // and rebuild entries from the installed directories.
            return RecoverDamagedManifest();
        }
    }

    private static List<AppImageEntry> RecoverDamagedManifest()
    {
        try
        {
            var stamp = DateTime.UtcNow.ToString(
                "yyyyMMdd-HHmmssfff", System.Globalization.CultureInfo.InvariantCulture);
            var backup = Path.Combine(RootDirectory, "index.json.corrupt-" + stamp);
            if (File.Exists(ManifestPath))
                File.Copy(ManifestPath, backup, overwrite: false);
        }
        catch
        {
            // The original file remains untouched if it cannot be copied.
        }

        var entries = new List<AppImageEntry>();
        try
        {
            if (Directory.Exists(RootDirectory))
            {
                foreach (var directory in Directory.EnumerateDirectories(RootDirectory))
                {
                    var id = Path.GetFileName(directory);
                    if (!IsSafeAppId(id))
                        continue;
                    var preferred = Path.Combine(directory, id + ".AppImage");
                    var file = File.Exists(preferred)
                        ? preferred
                        : Directory.EnumerateFiles(directory, "*.AppImage").FirstOrDefault();
                    if (string.IsNullOrEmpty(file))
                        continue;
                    var icon = string.Empty;
                    try
                    {
                        icon = Directory.EnumerateFiles(directory, "icon.*").FirstOrDefault()
                            ?? string.Empty;
                    }
                    catch
                    {
                        // An unreadable directory still yields a usable binary entry.
                    }
                    var (name, version) = ParseFileName(file);
                    var info = new FileInfo(file);
                    entries.Add(new AppImageEntry
                    {
                        Id = id,
                        Name = string.IsNullOrWhiteSpace(name) ? id : name,
                        Version = version,
                        FilePath = file,
                        IconPath = icon,
                        DesktopFilePath = FindOwnedDesktopEntry(id),
                        OriginalFileName = Path.GetFileName(file),
                        Size = info.Exists ? info.Length : 0,
                        InstalledAt = Directory.GetLastWriteTimeUtc(directory),
                    });
                }
            }
        }
        catch
        {
            // Return whatever could be recovered.
        }

        try
        {
            Directory.CreateDirectory(RootDirectory);
            WriteManifest(entries);
        }
        catch
        {
            // Reads still work with the recovered list; the next write retries.
        }
        return entries;
    }

    private static string FindOwnedDesktopEntry(string id)
    {
        try
        {
            var legacy = Path.Combine(ApplicationsDirectory, "quickpackage-" + id + ".desktop");
            if (File.Exists(legacy)
                && ReadDesktopEntryOwner(legacy) is null or "")
            {
                return legacy;
            }
            if (!Directory.Exists(ApplicationsDirectory))
                return string.Empty;
            foreach (var file in Directory.EnumerateFiles(
                         ApplicationsDirectory, "*.desktop", SearchOption.TopDirectoryOnly))
            {
                if (string.Equals(ReadDesktopEntryOwner(file), id, StringComparison.Ordinal))
                    return file;
            }
        }
        catch
        {
            // Missing or unreadable desktop directories are harmless.
        }
        return string.Empty;
    }

    private static void WriteManifest(List<AppImageEntry> entries)
    {
        Directory.CreateDirectory(RootDirectory);
        var temporary = ManifestPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(
            entries, AppJsonContext.Default.ListAppImageEntry));
        File.Move(temporary, ManifestPath, overwrite: true);
    }

    private static bool IsSafeAppId(string id)
        => id.Length > 0
            && id is not "." and not ".."
            && id.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    /// <summary>
    /// Returns the managed directory for an entry only when its stored file
    /// path lives in the exact per-id directory created by Install.
    /// </summary>
    private static string? ManagedDirectoryFor(AppImageEntry entry)
    {
        if (!IsSafeAppId(entry.Id) || string.IsNullOrEmpty(entry.FilePath))
            return null;
        var expected = Path.Combine(RootDirectory, entry.Id);
        var directory = Path.GetDirectoryName(entry.FilePath);
        if (string.IsNullOrEmpty(directory) || !PathsEqual(directory, expected))
            return null;
        return IsWithinDirectory(RootDirectory, expected) ? expected : null;
    }

    /// <summary>
    /// Removes only files stored directly under the AppImage root for legacy
    /// entries that do not follow the per-id directory layout. Files inside
    /// another application's directory are never touched.
    /// </summary>
    private static void TryDeleteLooseEntryFiles(
        AppImageEntry entry, IReadOnlyList<AppImageEntry> remaining)
    {
        foreach (var path in new[] { entry.FilePath, entry.IconPath })
        {
            if (string.IsNullOrEmpty(path)
                || PathsEqual(path, ManifestPath)
                || !IsDirectChildOfRoot(path))
            {
                continue;
            }
            if (remaining.Any(other =>
                    PathsEqual(other.FilePath, path) || PathsEqual(other.IconPath, path)))
            {
                continue;
            }
            TryDelete(path);
        }
    }

    private static bool IsDirectChildOfRoot(string path)
    {
        try
        {
            var root = Path.GetFullPath(RootDirectory)
                .TrimEnd(Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(path);
            return string.Equals(
                Path.GetDirectoryName(full), root, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsWithinDirectory(string directory, string path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        try
        {
            var root = Path.GetFullPath(directory)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(root, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)    {
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best effort cleanup.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best effort cleanup.
        }
    }

    [GeneratedRegex(@"(?i)(?:[-_ .](?:linux|linux64|lin|unix))?(?:[-_ .](?:x86_64|x64|amd64|x86|aarch64|arm64|armhf|armel|armv7l|i[3-6]86|riscv64|universal|noarch))+$")]
    private static partial Regex PlatformSuffix();

    [GeneratedRegex(@"(?i)[-_ .](?:linux|linux64|lin|unix)$")]
    private static partial Regex PlatformOnlySuffix();

    [GeneratedRegex(@"(?i)^(?<name>.+?)[-_ ]v?(?<version>\d+(?:\.\d+){0,3}(?:[-+~][0-9A-Za-z.]+)?)$")]
    private static partial Regex VersionSuffix();

    [GeneratedRegex(@"^[0-9]+(?:[._\-+~][0-9A-Za-z]+)*$")]
    private static partial Regex VersionToken();
}
