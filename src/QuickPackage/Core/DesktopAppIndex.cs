namespace QuickPackage.Core;

/// <summary>
/// Identifies GUI desktop applications from the <c>.desktop</c> entries that
/// the system exposes to application menus.
///
/// Only installed packages are considered: their file lists come from the
/// package database, so an entry is mapped to its owner exactly. There is no
/// reliable local file list for uninstalled repository or AUR packages (the
/// optional files database can be missing or stale), and matching them by
/// name tags unrelated packages, so those rows are never given this tag.
///
/// Entries that launch in a terminal are ignored: btop, nvtop and nvim have
/// menu entries but are not GUI applications.
/// </summary>
public sealed class DesktopAppIndex
{
    private readonly HashSet<string> _packageNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flatpakApps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>An index that tags nothing.</summary>
    public static DesktopAppIndex Empty { get; } = new();

    private DesktopAppIndex()
    {
    }

    /// <summary>
    /// Scans the menu entries and the local package databases. The scan is
    /// best effort and never throws: a missing backend or unreadable
    /// directory only lowers coverage, it must not break the package list.
    /// </summary>
    public static async Task<DesktopAppIndex> DetectAsync(CancellationToken cancellationToken)
    {
        var index = new DesktopAppIndex();
        var entryPaths = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var (directory, flatpak) in ApplicationDirectories())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!Directory.Exists(directory))
                        continue;
                    foreach (var path in Directory.EnumerateFiles(directory, "*.desktop"))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!TryReadEntry(path))
                            continue;
                        entryPaths.Add(path);
                        if (flatpak)
                            index._flatpakApps.Add(Path.GetFileNameWithoutExtension(path));
                    }
                }
                catch (IOException)
                {
                    // A half-readable directory is not fatal.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Malformed environment variables or an unexpected file system
            // error leave the index empty instead of failing the refresh.
        }

        if (entryPaths.Count > 0)
        {
            try
            {
                if (CommandRunner.HasExecutable("pacman"))
                    await index.AddPacmanOwnersAsync(entryPaths, cancellationToken)
                        .ConfigureAwait(false);
                if (CommandRunner.HasExecutable("dpkg-query"))
                    await index.AddDpkgOwnersAsync(entryPaths, cancellationToken)
                        .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Ownership is optional; packages without an owner are simply
                // not tagged instead of being guessed from their name.
            }
        }
        return index;
    }

    /// <summary>
    /// True when the installed package owns a visible GUI entry. Uninstalled
    /// packages never match: their files are unknown locally and a leftover
    /// entry must not keep the tag alive after removal.
    /// </summary>
    public bool IsDesktopApp(
        Backend backend, string packageId, string name, bool installed)
    {
        if (!installed)
            return false;
        if (backend == Backend.AppImage)
            return true;

        var id = packageId.Length > 0 ? packageId : name;
        if (backend == Backend.Flatpak)
            return _flatpakApps.Contains(id) || _flatpakApps.Contains(name);

        if (backend is Backend.Pacman or Backend.Aur or Backend.Apt)
        {
            var baseName = BaseName(backend, id);
            return _packageNames.Contains(baseName) || _packageNames.Contains(name);
        }
        return false;
    }

    private static string BaseName(Backend backend, string value)
    {
        if (backend == Backend.Apt)
        {
            var colon = value.IndexOf(':');
            if (colon > 0)
                return value[..colon];
        }
        return value;
    }

    private static IEnumerable<(string Path, bool Flatpak)> ApplicationDirectories()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(string, bool)>();
        var dataHome = AppImageManager.DataHome;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var flatpakRoots = new HashSet<string>(StringComparer.Ordinal)
        {
            Trim(Path.Combine(dataHome, "flatpak", "exports", "share", "applications")),
            Trim("/var/lib/flatpak/exports/share/applications"),
            Trim(Path.Combine(home, ".local", "share", "flatpak",
                "exports", "share", "applications")),
        };

        void Add(string path)
        {
            var full = Trim(path);
            if (full.Length == 0 || !seen.Add(full))
                return;
            result.Add((full, flatpakRoots.Contains(full)));
        }

        Add(Path.Combine(dataHome, "applications"));

        var dataDirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS");
        if (string.IsNullOrWhiteSpace(dataDirs))
        {
            Add("/usr/local/share/applications");
            Add("/usr/share/applications");
        }
        else
        {
            foreach (var directory in dataDirs.Split(
                         ':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                Add(Path.Combine(directory, "applications"));
            }
        }

        // Export directories are normally part of XDG_DATA_DIRS, but not
        // every session exports them; add them explicitly anyway.
        Add("/var/lib/flatpak/exports/share/applications");
        Add(Path.Combine(dataHome, "flatpak", "exports", "share", "applications"));
        Add("/var/lib/snapd/desktop/applications");
        return result;

        static string Trim(string path)
            => Path.TrimEndingDirectorySeparator(path);
    }

    private async Task AddPacmanOwnersAsync(
        HashSet<string> paths, CancellationToken cancellationToken)
    {
        // One "pacman -Ql" call lists every installed file. Parsing it here
        // is far cheaper than one "pacman -Qo" process per entry.
        var run = await CommandRunner.RunAsync(
            "pacman", ["-Ql"], 15_000, null, cancellationToken, logOutput: false)
            .ConfigureAwait(false);
        if (!run.Ok)
            return;
        foreach (var raw in run.Output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var separator = line.IndexOf(' ');
            if (separator <= 0)
                continue;
            if (!paths.Contains(line[(separator + 1)..]))
                continue;
            _packageNames.Add(line[..separator]);
        }
    }

    private async Task AddDpkgOwnersAsync(
        HashSet<string> paths, CancellationToken cancellationToken)
    {
        // dpkg-query records the package that owns each installed path. Query
        // in batches to stay well below the command line limit.
        var environment = new Dictionary<string, string?>
        {
            ["LANG"] = "C",
            ["LC_ALL"] = "C",
        };
        var batch = new List<string>(64);
        foreach (var path in paths)
        {
            batch.Add(path);
            if (batch.Count < 64)
                continue;
            await QueryDpkgBatchAsync(batch, paths, environment, cancellationToken)
                .ConfigureAwait(false);
            batch.Clear();
        }
        if (batch.Count > 0)
        {
            await QueryDpkgBatchAsync(batch, paths, environment, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task QueryDpkgBatchAsync(
        List<string> batch,
        HashSet<string> paths,
        IReadOnlyDictionary<string, string?> environment,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string>(batch.Count + 1) { "-S" };
        arguments.AddRange(batch);
        var run = await CommandRunner.RunAsync(
            "dpkg-query", arguments, 15_000, environment, cancellationToken,
            logOutput: false).ConfigureAwait(false);
        if (run.ExitCode < 0)
            return;
        foreach (var raw in run.Output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var separator = line.IndexOf(": ", StringComparison.Ordinal);
            if (separator <= 0)
                continue;
            var owners = line[..separator];
            // Diversion notices contain spaces; they are not ownership rows.
            if (owners.Contains(' '))
                continue;
            if (!paths.Contains(line[(separator + 2)..]))
                continue;
            foreach (var owner in owners.Split(
                         ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var colon = owner.IndexOf(':');
                _packageNames.Add(colon > 0 ? owner[..colon] : owner);
            }
        }
    }

    private static bool TryReadEntry(string path)
    {
        var type = string.Empty;
        var noDisplay = false;
        var hidden = false;
        var terminal = false;
        var inMainSection = false;
        try
        {
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;
                if (line[0] == '[')
                {
                    inMainSection = line.Equals(
                        "[Desktop Entry]", StringComparison.Ordinal);
                    continue;
                }
                if (!inMainSection)
                    continue;
                var separator = line.IndexOf('=');
                if (separator <= 0)
                    continue;
                var key = line[..separator].Trim();
                var value = line[(separator + 1)..].Trim();
                switch (key)
                {
                    case "Type": type = value; break;
                    case "NoDisplay": noDisplay = IsTrue(value); break;
                    case "Hidden": hidden = IsTrue(value); break;
                    case "Terminal": terminal = IsTrue(value); break;
                }
            }
        }
        catch
        {
            return false;
        }
        return !noDisplay
            && !hidden
            && !terminal
            && (type.Length == 0
                || type.Equals("Application", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTrue(string value)
        => value.Equals("true", StringComparison.OrdinalIgnoreCase);
}
