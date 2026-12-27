using System.Text.RegularExpressions;

namespace QuickPackage.Core;

/// <summary>
/// APT / dpkg support. APT is a system package manager like pacman: the two
/// describe the same role and a normal installation uses one of them. The
/// parsers intentionally use the machine-readable dpkg-query format and the
/// stable "Package: value" control-file layout so localized output cannot
/// change the result.
/// </summary>
public sealed partial class PackageManager
{
    private const string AptFieldSeparator = "\t";
    private const string AptRecordSeparator = "\n";

    private static readonly string AptInstalledFormat = string.Join(AptFieldSeparator,
    [
        "${binary:Package}",
        "${Version}",
        "${Architecture}",
        "${db:Status-Abbrev}",
        "${Installed-Size}",
        "${binary:Summary}",
        "${Maintainer}",
        "${Homepage}",
        "${Section}",
        "${Priority}",
        "${Depends}",
        "${Pre-Depends}",
        "${Provides}",
        "${Conflicts}",
        "${Breaks}",
        "${Replaces}",
    ]) + AptRecordSeparator;

    /// <summary>
    /// Environment shared by every APT/dpkg call. The C locale keeps the
    /// parser-independent fields stable and noninteractive prevents a maintainer
    /// script from stopping on a terminal prompt inside the app.
    /// </summary>
    private IReadOnlyDictionary<string, string?>? AptEnvironment()
        => EnvironmentWith(
            Backend.Apt,
            ("LANG", "C"),
            ("LC_ALL", "C"),
            ("DEBIAN_FRONTEND", "noninteractive"),
            ("APT_LISTCHANGES_FRONTEND", "none"),
            ("NEEDRESTART_MODE", "a"));

    /// <summary>
    /// Command line for a privileged APT call. sudo's default env_reset drops
    /// DEBIAN_FRONTEND and the proxy variables, so they are re-applied through
    /// env(1) inside the privileged command. Unlike "sudo VAR=value" this does
    /// not require SETENV privileges in sudoers.
    /// </summary>
    private List<string> AptSudo(params string[] command)
        => AptSudoWith(null, command);

    private List<string> AptSudoWith(string? sudoPath, params string[] command)
    {
        var arguments = new List<string>
        {
            string.IsNullOrEmpty(sudoPath) ? "sudo" : sudoPath,
            "env",
        };
        if (AptEnvironment() is { } environment)
        {
            foreach (var (key, value) in environment)
            {
                if (value is not null)
                    arguments.Add($"{key}={value}");
            }
        }
        arguments.AddRange(command);
        return arguments;
    }

    private async Task<QueryResult> QueryAptAsync(CancellationToken cancellationToken)
    {
        var environment = AptEnvironment();

        var installedRun = await CommandRunner.RunAsync(
            "dpkg-query", ["-W", "-f", AptInstalledFormat],
            _queryTimeoutMilliseconds, environment, cancellationToken,
            logOutput: false).ConfigureAwait(false);
        if (!installedRun.Ok)
            return new QueryResult([], false);

        var installed = ParseAptInstalled(installedRun.Output);
        var installDates = ReadAptInstallDates();
        var manual = await ReadAptMarkAsync("showmanual", cancellationToken).ConfigureAwait(false);
        var orphans = await ReadAptOrphansAsync(cancellationToken).ConfigureAwait(false);

        foreach (var package in installed)
        {
            package.Explicit = manual.Contains(package.Name)
                || manual.Contains(package.PackageId);
            package.Orphan = orphans.Contains(package.Name)
                || orphans.Contains(package.PackageId);
            package.InstallReason = package.Explicit
                ? "Explicitly installed"
                : "Installed as a dependency";
            if (package.InstallDate.Length == 0)
            {
                package.InstallDate = installDates.GetValueOrDefault(package.PackageId)
                    ?? installDates.GetValueOrDefault(package.Name)
                    ?? string.Empty;
            }
        }

        // Candidate versions, repository names and the available catalogue.
        // apt list is a stable one-line-per-package listing; dumpavail supplies
        // the descriptions, dependencies and download sizes.
        var listRun = await CommandRunner.RunAsync(
            "apt", ["list"], _queryTimeoutMilliseconds, environment, cancellationToken,
            logOutput: false).ConfigureAwait(false);
        var candidates = listRun.Ok
            ? ParseAptCandidates(listRun.Output)
            : new Dictionary<string, AptCandidate>(StringComparer.Ordinal);

        var availableRun = await CommandRunner.RunAsync(
            "apt-cache", ["dumpavail"], _queryTimeoutMilliseconds, environment,
            cancellationToken, logOutput: false).ConfigureAwait(false);
        var available = availableRun.Ok
            ? ParseAptAvailable(availableRun.Output)
            : [];

        var availableByName = new Dictionary<string, Package>(StringComparer.Ordinal);
        foreach (var package in available)
            availableByName.TryAdd(package.Name, package);

        var result = new List<Package>(installed.Count + available.Count);
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in installed)
        {
            seenNames.Add(package.Name);
            if (availableByName.TryGetValue(package.Name, out var candidate))
            {
                // Keep the installed version; only enrich the metadata.
                if (package.Description.Length == 0)
                    package.Description = candidate.Description;
                if (package.DownloadSize.Length == 0)
                    package.DownloadSize = candidate.DownloadSize;
                if (package.Url.Length == 0)
                    package.Url = candidate.Url;
                if (package.Licenses.Length == 0)
                    package.Licenses = candidate.Licenses;
                if (package.Provides.Length == 0)
                    package.Provides = candidate.Provides;
                if (package.Conflicts.Length == 0)
                    package.Conflicts = candidate.Conflicts;
            }
            if (candidates.TryGetValue(package.Name, out var info)
                && info.Origin.Length > 0)
            {
                package.Origin = info.Origin;
            }
            if (package.Origin.Length == 0)
                package.Origin = Loc.T("local");
            result.Add(package);
        }

        foreach (var package in available)
        {
            if (!seenNames.Add(package.Name))
                continue;
            if (candidates.TryGetValue(package.Name, out var info))
            {
                package.Origin = info.Origin;
                if (info.Version.Length > 0)
                    package.Version = info.Version;
                if (info.Architecture.Length > 0)
                    package.Architecture = info.Architecture;
            }
            result.Add(package);
        }

        BuildAptReverseDependencies(result);
        return new QueryResult(result, true);
    }

    /// <summary>
    /// dpkg status abbreviation is "desired action, current state, error".
    /// The current state, not the desired action, decides whether the package
    /// exists: "ii" is installed, "hi" is a held installed package (which must
    /// not disappear), "iU"/"iF" are unpacked/half-configured, while "rc"
    /// (removed with conffiles left) and "in" (not installed) do not count.
    /// </summary>
    private static bool AptStatusInstalled(string status)
        => status.Length >= 2 && status[1] is 'i' or 'H' or 'U' or 'F' or 'W' or 't';

    private static List<Package> ParseAptInstalled(string output)
    {
        var result = new List<Package>();
        foreach (var rawRecord in output.Split(
                     AptRecordSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var record = rawRecord.Trim('\r', '\n');
            if (record.Length == 0)
                continue;
            var fields = record.Split(AptFieldSeparator);
            if (fields.Length < 16)
                continue;
            var id = fields[0].Trim();
            var status = fields[3].Trim();
            if (id.Length == 0 || !AptStatusInstalled(status))
                continue;

            var installedSize = long.TryParse(fields[4].Trim(), out var kib) ? kib * 1024 : 0;
            var package = new Package
            {
                Name = AptBaseName(id),
                PackageId = id,
                Version = fields[1].Trim(),
                Architecture = fields[2].Trim(),
                Size = installedSize > 0 ? HumanSize.Format(installedSize) : string.Empty,
                Description = fields[5].Trim(),
                Packager = fields[6].Trim(),
                Url = fields[7].Trim(),
                Groups = fields[8].Trim(),
                Depends = NormalizeAptDependencies(MergeAptField(fields[11], fields[10])),
                Provides = NormalizeAptList(fields[12]),
                Conflicts = NormalizeAptList(MergeAptField(fields[14], fields[13])),
                Origin = string.Empty,
                Backend = Backend.Apt,
                Installed = true,
            };
            result.Add(package);
        }
        return result;
    }

    private static string MergeAptField(string first, string second)
        => string.Join(", ", new[] { first, second }
            .Select(value => value.Trim())
            .Where(value => value.Length > 0));

    /// <summary>
    /// Strips version constraints and keeps alternatives as "a|b" tokens, one
    /// whitespace-separated token per dependency clause.
    /// </summary>
    private static string NormalizeAptDependencies(string value)
    {
        var groups = new List<string>();
        foreach (var clause in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var alternatives = new List<string>();
            foreach (var alternative in clause.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var name = AptDependencyName(alternative);
                if (name.Length > 0 && !alternatives.Contains(name, StringComparer.Ordinal))
                    alternatives.Add(name);
            }
            if (alternatives.Count > 0)
                groups.Add(string.Join('|', alternatives));
        }
        return string.Join(' ', groups);
    }

    private static string AptDependencyName(string value)
    {
        var text = value.Trim();
        var cut = text.IndexOfAny(['(', '<', '>', '=']);
        if (cut >= 0)
            text = text[..cut];
        text = text.Trim();
        // "libc6:any" and "libc6:amd64" refer to the package by its base name.
        var colon = text.IndexOf(':');
        if (colon > 0)
            text = text[..colon];
        return text;
    }

    private static string NormalizeAptList(string value)
    {
        var names = new List<string>();
        foreach (var token in value.Split(
                     [',', '|'], StringSplitOptions.RemoveEmptyEntries))
        {
            var name = AptDependencyName(token);
            if (name.Length > 0 && !names.Contains(name, StringComparer.Ordinal))
                names.Add(name);
        }
        return string.Join(", ", names);
    }

    private static string AptBaseName(string id)
    {
        var colon = id.IndexOf(':');
        return colon > 0 ? id[..colon] : id;
    }

    private async Task<HashSet<string>> ReadAptMarkAsync(
        string command, CancellationToken cancellationToken)
    {
        var run = await CommandRunner.RunAsync(
            "apt-mark", [command], _queryTimeoutMilliseconds, AptEnvironment(),
            cancellationToken, logOutput: false).ConfigureAwait(false);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (!run.Ok)
            return result;
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var name = rawLine.Trim();
            if (name.Length > 0)
                result.Add(name);
        }
        return result;
    }

    private async Task<HashSet<string>> ReadAptOrphansAsync(
        CancellationToken cancellationToken)
    {
        var run = await CommandRunner.RunAsync(
            "apt-get",
            ["-s", "-y", "autoremove", "--purge"],
            _queryTimeoutMilliseconds, AptEnvironment(), cancellationToken,
            logOutput: false).ConfigureAwait(false);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (!run.Ok)
            return result;
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("Remv ", StringComparison.Ordinal)
                && !line.StartsWith("Purg ", StringComparison.Ordinal))
            {
                continue;
            }
            var tokens = WhitespaceRegex().Split(line);
            if (tokens.Length >= 2)
            {
                result.Add(tokens[1]);
                result.Add(AptBaseName(tokens[1]));
            }
        }
        return result;
    }

    private static Dictionary<string, string> ReadAptInstallDates()
    {
        var dates = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            const string infoDirectory = "/var/lib/dpkg/info";
            foreach (var file in Directory.EnumerateFiles(infoDirectory, "*.list"))
            {
                var name = Path.GetFileName(file);
                if (name.Length <= 5)
                    continue;
                name = name[..^5];
                try
                {
                    dates[name] = File.GetLastWriteTime(file)
                        .ToString("yyyy-MM-dd HH:mm:ss");
                }
                catch
                {
                    // One unreadable .list file must not hide the package.
                }
            }
        }
        catch
        {
            // The dpkg info directory is unreadable; dates stay empty.
        }
        return dates;
    }

    private sealed record AptCandidate(
        string Origin, string Version, string Architecture);

    private static Dictionary<string, AptCandidate> ParseAptCandidates(string output)
    {
        var result = new Dictionary<string, AptCandidate>(StringComparer.Ordinal);
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var slash = line.IndexOf('/');
            if (slash <= 0)
                continue;
            var name = line[..slash].Trim();
            if (name.Length == 0 || name.Contains(' '))
                continue;

            var rest = line[(slash + 1)..];
            var bracket = rest.LastIndexOf('[');
            if (bracket >= 0)
                rest = rest[..bracket];
            var tokens = WhitespaceRegex().Split(rest.Trim());
            if (tokens.Length < 3)
                continue;

            var suite = tokens[0];
            var origin = suite.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(value => !value.Equals("now", StringComparison.Ordinal))
                ?? string.Empty;
            if (!result.ContainsKey(name))
            {
                result[name] = new AptCandidate(origin, tokens[1], tokens[2]);
            }
        }
        return result;
    }

    private static List<Package> ParseAptAvailable(string output)
    {
        var result = new List<Package>();
        Package? current = null;

        void Flush()
        {
            if (current is not null && current.Name.Length > 0)
                result.Add(current);
            current = null;
        }

        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0)
            {
                Flush();
                continue;
            }
            // Continuation lines belong to the previous field (long
            // descriptions and tags). The short summary is already on the
            // first Description line, so they can be skipped.
            if (line[0] is ' ' or '\t')
                continue;
            var separator = line.IndexOf(':');
            if (separator <= 0)
                continue;
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            switch (key)
            {
                case "Package":
                    Flush();
                    current = new Package
                    {
                        Name = AptBaseName(value),
                        PackageId = AptBaseName(value),
                        Backend = Backend.Apt,
                        Installed = false,
                    };
                    break;
                case "Version":
                    if (current is not null) current.Version = value;
                    break;
                case "Architecture":
                    if (current is not null) current.Architecture = value;
                    break;
                case "Installed-Size":
                    if (current is not null && long.TryParse(value, out var kib))
                        current.Size = HumanSize.Format(kib * 1024);
                    break;
                case "Size":
                    if (current is not null && long.TryParse(value, out var bytes))
                        current.DownloadSize = HumanSize.Format(bytes);
                    break;
                case "Description":
                    if (current is not null) current.Description = value;
                    break;
                case "Maintainer":
                    if (current is not null) current.Packager = value;
                    break;
                case "Homepage":
                    if (current is not null) current.Url = value;
                    break;
                case "Section":
                    if (current is not null) current.Groups = value;
                    break;
                case "Depends":
                    if (current is not null)
                    {
                        current.Depends = current.Depends.Length == 0
                            ? NormalizeAptDependencies(value)
                            : current.Depends + " " + NormalizeAptDependencies(value);
                    }
                    break;
                case "Pre-Depends":
                    if (current is not null)
                    {
                        var names = NormalizeAptDependencies(value);
                        current.Depends = current.Depends.Length == 0
                            ? names
                            : names + " " + current.Depends;
                    }
                    break;
                case "Provides":
                    if (current is not null) current.Provides = NormalizeAptList(value);
                    break;
                case "Conflicts":
                case "Breaks":
                    if (current is not null)
                    {
                        var names = NormalizeAptList(value);
                        if (names.Length > 0)
                        {
                            current.Conflicts = current.Conflicts.Length == 0
                                ? names
                                : current.Conflicts + ", " + names;
                        }
                    }
                    break;
            }
        }
        Flush();
        return result;
    }

    /// <summary>
    /// Fills Required By for APT packages because dpkg does not store the
    /// reverse relation. Only the installed set is indexed, which is exactly
    /// what the detail pane and dependency tree need.
    /// </summary>
    private static void BuildAptReverseDependencies(List<Package> packages)
    {
        var installed = packages
            .Where(package => package.Installed)
            .GroupBy(package => package.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        if (installed.Count == 0)
            return;

        var providers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var package in installed.Values)
        {
            foreach (var provided in package.Provides.Split(
                         [',', '|', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var name = AptDependencyName(provided);
                if (name.Length == 0)
                    continue;
                if (!providers.TryGetValue(name, out var list))
                    providers[name] = list = [];
                if (!list.Contains(package.Name, StringComparer.Ordinal))
                    list.Add(package.Name);
            }
        }

        var reverse = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void AddDependent(string target, string dependent)
        {
            if (!reverse.TryGetValue(target, out var list))
                reverse[target] = list = [];
            if (!list.Contains(dependent, StringComparer.Ordinal))
                list.Add(dependent);
        }

        foreach (var package in installed.Values)
        {
            foreach (var clause in package.Depends.Split(
                         ' ', StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var alternative in clause.Split(
                             '|', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (installed.ContainsKey(alternative))
                        AddDependent(alternative, package.Name);
                    if (providers.TryGetValue(alternative, out var providerNames))
                    {
                        foreach (var provider in providerNames)
                            AddDependent(provider, package.Name);
                    }
                }
            }
        }
        foreach (var (name, dependents) in reverse)
        {
            if (installed.TryGetValue(name, out var package))
                package.RequiredBy = string.Join(' ', dependents);
        }
    }

    private async Task<Dictionary<string, string>?> AptUpdateNamesAsync(
        CancellationToken cancellationToken)
    {
        var run = await CommandRunner.RunAsync(
            "apt", ["list", "--upgradable"], _downloadTimeoutMilliseconds,
            AptEnvironment(), cancellationToken, logOutput: false).ConfigureAwait(false);
        var updates = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!run.Ok)
            return null;
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var slash = line.IndexOf('/');
            if (slash <= 0)
                continue;
            var name = line[..slash].Trim();
            if (name.Length == 0 || name.Contains(' '))
                continue;
            var rest = line[(slash + 1)..];
            var bracket = rest.LastIndexOf('[');
            if (bracket >= 0)
                rest = rest[..bracket];
            var tokens = WhitespaceRegex().Split(rest.Trim());
            if (tokens.Length >= 2)
                updates[name] = tokens[1];
        }

        // "apt list --upgradable" still reports packages pinned by
        // "apt-mark hold" to their installed version. Respect the system hold
        // so the UI does not offer an upgrade that apt-get will refuse.
        var held = await ReadAptMarkAsync("showhold", cancellationToken).ConfigureAwait(false);
        foreach (var name in held)
        {
            updates.Remove(name);
            updates.Remove(AptBaseName(name));
        }
        return updates;
    }

    private async Task AddAptExportAsync(
        List<SnapshotEntry> entries, Dictionary<(Backend, string), Package> lookup,
        List<Package> loaded, CancellationToken cancellationToken)
    {
        var run = await CommandRunner.RunAsync(
            "dpkg-query", ["-W", "-f", "${db:Status-Abbrev}\t${binary:Package}\t${Version}\n"],
            _queryTimeoutMilliseconds, AptEnvironment(), cancellationToken,
            logOutput: false).ConfigureAwait(false);
        if (!run.Ok)
        {
            AddSnapshotFallback(entries, loaded, Backend.Apt);
            return;
        }
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var columns = line.Split('\t');
            if (columns.Length < 3 || !AptStatusInstalled(columns[0].Trim()))
                continue;
            AddSnapshotEntry(
                entries, Backend.Apt, AptBaseName(columns[1]), columns[2].Trim(),
                lookup, columns[1].Trim());
        }
    }

    private async Task<Dictionary<string, string>> QueryAptInstalledVersionsAsync(
        CancellationToken cancellationToken)
    {
        var run = await CommandRunner.RunAsync(
            "dpkg-query", ["-W", "-f", "${db:Status-Abbrev}\t${binary:Package}\t${Version}\n"],
            _queryTimeoutMilliseconds, AptEnvironment(), cancellationToken,
            logOutput: false).ConfigureAwait(false);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var columns = line.Split('\t');
            if (columns.Length < 3 || !AptStatusInstalled(columns[0].Trim()))
                continue;
            var id = columns[1];
            var version = columns[2].Trim();
            result[AptBaseName(id)] = version;
            result[id] = version;
        }
        return result;
    }

    private async Task<PackageFilesResult> GetAptPackageFilesAsync(
        Package package, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var query = await CommandRunner.RunAsync(
            "dpkg", ["-L", package.EffectiveId], _queryTimeoutMilliseconds,
            AptEnvironment(), cancellationToken, logOutput: false).ConfigureAwait(false);
        foreach (var rawLine in query.Output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith('/'))
                files.Add(line);
        }

        // dpkg records configuration files separately. Modified or replaced
        // conffiles leave .dpkg-dist/.dpkg-old/.dpkg-new siblings, which are
        // the Debian equivalent of .pacnew/.pacsave.
        var backups = new List<BackupFileInfo>();
        var remnants = new List<string>();
        var conffiles = await CommandRunner.RunAsync(
            "dpkg-query", ["-W", "-f", "${Conffiles}\n", package.EffectiveId],
            _queryTimeoutMilliseconds, AptEnvironment(), cancellationToken,
            logOutput: false).ConfigureAwait(false);
        foreach (var rawLine in conffiles.Output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            var space = line.IndexOf(' ');
            var path = space < 0 ? line : line[..space];
            if (!path.StartsWith('/'))
                continue;
            backups.Add(new BackupFileInfo(path, Loc.T("Conffile")));
            foreach (var suffix in new[]
                     {
                         ".dpkg-dist", ".dpkg-old", ".dpkg-new", ".dpkg-bak", ".dpkg-tmp",
                     })
            {
                var candidate = path + suffix;
                try
                {
                    if (File.Exists(candidate))
                        remnants.Add(candidate);
                }
                catch
                {
                    // Permissions may hide /etc entries; ignore them.
                }
            }
        }

        return new PackageFilesResult(files, backups, remnants);
    }

    private async Task<(List<PreviewItem> Items, string Error, string Command)> PreviewAptAsync(
        PackageOperation operation,
        IReadOnlyList<Package> packages,
        CancellationToken cancellationToken)
    {
        var ids = packages
            .Select(package => package.EffectiveId)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (ids.Count == 0)
            return ([], string.Empty, string.Empty);

        var head = new List<string>();
        switch (operation)
        {
            case PackageOperation.Update:
                head.AddRange(["install", "--only-upgrade"]);
                break;
            case PackageOperation.Remove:
                head.Add("remove");
                break;
            case PackageOperation.Reinstall:
                head.AddRange(["install", "--reinstall"]);
                break;
            case PackageOperation.Download:
                head.AddRange(["install", "--download-only"]);
                break;
            default:
                head.Add("install");
                break;
        }

        var simulation = new List<string>(head);
        simulation.AddRange(["-s", "-y", .. ids]);
        var run = await CommandRunner.RunAsync(
            "apt-get", simulation, _downloadTimeoutMilliseconds, AptEnvironment(),
            cancellationToken, logOutput: false).ConfigureAwait(false);
        if (!run.Ok)
            return ([], run.Output.Trim(), string.Empty);

        var items = new List<PreviewItem>();
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var remove = AptRemovePreviewRegex().Match(line);
            if (remove.Success)
            {
                items.Add(new PreviewItem(
                    Loc.T("Remove"), remove.Groups["name"].Value,
                    remove.Groups["old"].Value, string.Empty, string.Empty, 0, 0));
                continue;
            }
            var install = AptInstallPreviewRegex().Match(line);
            if (!install.Success)
                continue;
            var action = operation switch
            {
                PackageOperation.Update => Loc.T("Upgrade"),
                PackageOperation.Reinstall => Loc.T("Reinstall"),
                PackageOperation.Download => Loc.T("Download"),
                _ => Loc.T("Install"),
            };
            items.Add(new PreviewItem(
                action,
                install.Groups["name"].Value,
                install.Groups["old"].Value,
                install.Groups["new"].Value,
                install.Groups["origin"].Value.Trim(),
                0, 0));
        }

        // The simulation only reports names; --print-uris supplies the per-
        // archive download sizes shown in the confirmation summary.
        if (operation != PackageOperation.Remove)
        {
            var uriArguments = new List<string>(head);
            uriArguments.AddRange(["-y", "--print-uris", .. ids]);
            var uriRun = await CommandRunner.RunAsync(
                "apt-get", uriArguments, _downloadTimeoutMilliseconds, AptEnvironment(),
                cancellationToken, logOutput: false).ConfigureAwait(false);
            if (uriRun.Ok)
            {
                var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (var rawLine in uriRun.Output.Split('\n'))
                {
                    var line = rawLine.Trim();
                    if (line.Length == 0 || line[0] != '\'')
                        continue;
                    var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length < 3
                        || !long.TryParse(tokens[2], out var bytes))
                    {
                        continue;
                    }
                    var fileName = tokens[1];
                    var underscore = fileName.IndexOf('_');
                    var name = underscore > 0 ? fileName[..underscore] : fileName;
                    sizes[name] = bytes;
                }
                items = items
                    .Select(item => item with
                    {
                        DownloadBytes = sizes.GetValueOrDefault(AptBaseName(item.Name)),
                    })
                    .ToList();
            }
        }

        // APT reports the total disk change, not a value per package. Keep the
        // confirmation summary accurate by attaching it to the first item.
        var disk = AptDiskChangeRegex().Match(run.Output);
        if (disk.Success && items.Count > 0)
        {
            var bytes = HumanSize.Parse(disk.Groups["size"].Value.Replace(',', '.'));
            if (bytes > 0)
                items[0] = items[0] with { InstalledBytes = bytes };
        }

        var commandArguments = new List<string> { "apt-get" };
        commandArguments.AddRange(head);
        commandArguments.AddRange(["-y"]);
        commandArguments.AddRange(
        [
            "-o", "Dpkg::Options::=--force-confdef",
            "-o", "Dpkg::Options::=--force-confold",
        ]);
        commandArguments.AddRange(ids);
        var command = AptSudo(commandArguments.ToArray());
        return (items, string.Empty,
            CommandRunner.FormatCommand(command[0], command.Skip(1).ToList()));
    }

    private async Task<List<CachedPackage>> GetAptCachedVersionsAsync(
        Package package, CancellationToken cancellationToken)
    {
        var cache = await AptCacheDirectoryAsync(cancellationToken).ConfigureAwait(false);
        return GetAptCachedVersions(package, cache);
    }

    private async Task<string> AptCacheDirectoryAsync(CancellationToken cancellationToken)
    {
        const string fallback = "/var/cache/apt/archives";
        var run = await CommandRunner.RunAsync(
            "apt-config", ["dump"], _queryTimeoutMilliseconds, AptEnvironment(),
            cancellationToken, logOutput: false).ConfigureAwait(false);
        if (!run.Ok)
            return fallback;

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;
            var space = line.IndexOfAny([' ', '\t']);
            if (space <= 0)
                continue;
            var key = line[..space];
            var value = line[(space + 1)..].Trim();
            if (value.EndsWith(';'))
                value = value[..^1].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1];
            if (value.Length > 0)
                values[key] = value;
        }

        if (!values.TryGetValue("Dir::Cache::archives", out var archives)
            || archives.Length == 0)
        {
            return fallback;
        }
        try
        {
            // apt-config dump prints raw config values, which are commonly
            // relative to their parent directory (for example "archives/"
            // under Dir::Cache). Resolve the chain against Dir before use.
            if (Path.IsPathRooted(archives))
                return Path.GetFullPath(archives);
            var root = values.TryGetValue("Dir", out var dir) && dir.Length > 0
                ? dir
                : "/";
            var cache = values.TryGetValue("Dir::Cache", out var cacheValue)
                && cacheValue.Length > 0
                ? cacheValue
                : "var/cache/apt/";
            var cachePath = Path.IsPathRooted(cache)
                ? cache
                : Path.Combine(root, cache);
            return Path.GetFullPath(Path.Combine(cachePath, archives));
        }
        catch
        {
            return fallback;
        }
    }

    private static List<CachedPackage> GetAptCachedVersions(Package package, string cache)
    {
        var result = new List<CachedPackage>();
        if (!Directory.Exists(cache))
            return result;
        var name = AptBaseName(package.Name);
        try
        {
            foreach (var file in Directory.EnumerateFiles(cache, "*.deb"))
            {
                var fileName = Path.GetFileName(file);
                var baseName = fileName[..^4];
                var parts = baseName.Split('_');
                if (parts.Length < 3)
                    continue;
                var packageName = string.Join('_', parts[..^2]);
                if (!string.Equals(packageName, name, StringComparison.Ordinal))
                    continue;
                var architecture = parts[^1];
                if (package.Architecture.Length > 0
                    && !string.Equals(architecture, package.Architecture,
                        StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(architecture, "all", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(package.Architecture, "all",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                // APT encodes the epoch separator from "1:2.3" as "%3a" in
                // the archive file name; the dpkg version keeps the colon.
                var version = parts[^2].Replace(
                    "%3a", ":", StringComparison.OrdinalIgnoreCase);
                var size = new FileInfo(file).Length;
                result.Add(new CachedPackage(file, version, HumanSize.Format(size)));
            }
        }
        catch
        {
            // An unreadable cache yields no versions.
        }
        result.Sort((left, right) => VersionOrder.Compare(right.Version, left.Version));
        return result;
    }

    [GeneratedRegex(
        @"^Inst\s+(?<name>\S+)(?:\s+\[(?<old>[^\]]+)\])?\s+\((?<new>\S+)\s+(?<origin>.*?)\s+\[[^\]]+\]\)$")]
    private static partial Regex AptInstallPreviewRegex();

    [GeneratedRegex(@"^Remv\s+(?<name>\S+)(?:\s+\[(?<old>[^\]]+)\])?")]
    private static partial Regex AptRemovePreviewRegex();

    [GeneratedRegex(
        @"After this operation,\s+(?<size>[\d.,]+ [kKmMgGtT]?B)\s+(?:of additional disk space will be used|disk space will be freed)")]
    private static partial Regex AptDiskChangeRegex();
}
