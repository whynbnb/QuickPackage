using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace QuickPackage.Core;

/// <summary>
/// Query and operation engine for every backend. All work runs off the UI
/// thread; callers pass a CancellationToken for cancellation.
/// </summary>
public sealed partial class PackageManager
{
    // Numeric ordering keeps 1.10 after 1.9 when cached versions are listed.
    private static readonly StringComparer VersionOrder = StringComparer.Create(
        CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);

    private readonly Dictionary<Backend, bool> _enabled = new()
    {
        [Backend.Pacman] = true,
        [Backend.Aur] = true,
        [Backend.Apt] = false,
        [Backend.Flatpak] = true,
        [Backend.Cargo] = true,
        // Developer tool backends are optional and disabled by default.
        [Backend.Mise] = false,
        [Backend.Rustup] = false,
        [Backend.Fvm] = false,
    };

    private IReadOnlyDictionary<Backend, IReadOnlyDictionary<string, string?>> _proxyEnvironments =
        new Dictionary<Backend, IReadOnlyDictionary<string, string?>>();

    // Local queries must not hang forever on a broken mirror or cache.
    private int _queryTimeoutMilliseconds = 30_000;

    // Network checks, downloads, builds and installs need a much longer
    // allowance than local queries.
    private int _downloadTimeoutMilliseconds = 3_600_000;

    // Extra attempts for network checks and operations on weak connections.
    private int _networkRetries = 2;

    // Uninstalls run one queue per backend in parallel. A queue serializes the
    // removals inside a backend so package-manager locks are respected.
    private bool _parallelUninstall = true;

    // Only paru and yay are supported; empty means auto-detect.
    private string _preferredAurHelper = string.Empty;

    // Packages the user asked not to upgrade. Pacman receives them as
    // --ignore arguments so a full -Syu leaves them untouched.
    private IReadOnlyList<string> _ignoredPackages = [];

    // Supplies the sudo password when no cached credentials are available.
    // The callback shows the prompt on the UI thread; the validator it is
    // given re-checks the password without closing the dialog.
    private Func<Func<string, Task<bool>>?, Task<string?>>? _passwordProvider;

    public void SetPasswordProvider(
        Func<Func<string, Task<bool>>?, Task<string?>>? provider) => _passwordProvider = provider;

    public void SetAurHelper(string? helper)
        => _preferredAurHelper = helper is "paru" or "yay" ? helper : string.Empty;

    public void SetIgnoredPackages(IEnumerable<string> names)
        => _ignoredPackages = names
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    private string[] IgnoreArguments()
        => _ignoredPackages.Count == 0
            ? []
            : ["--ignore", string.Join(',', _ignoredPackages)];

    public void SetQueryTimeout(int seconds)
        => _queryTimeoutMilliseconds = Math.Clamp(seconds, 5, 600) * 1000;

    public void SetDownloadTimeout(int seconds)
        => _downloadTimeoutMilliseconds = Math.Clamp(seconds, 60, 86_400) * 1000;

    public void SetNetworkRetries(int retries)
        => _networkRetries = Math.Clamp(retries, 0, 10);

    public void SetParallelUninstall(bool enabled) => _parallelUninstall = enabled;

    /// <summary>Status / progress messages for the status bar.</summary>
    public event Action<string>? Message;

    /// <summary>Raised when a user operation (install/remove/update) ends.</summary>
    public event Action<bool, string>? OperationFinished;

    private Backend? _systemBackendCache;

    public void SetBackendEnabled(Backend backend, bool enabled)
    {
        _enabled[backend] = enabled;
        _systemBackendCache = null;
    }

    public bool IsBackendEnabled(Backend backend) => _enabled.GetValueOrDefault(backend);

    /// <summary>True when at least one queryable backend is enabled.</summary>
    public bool HasEnabledBackends
        => (SystemBackend == Backend.Pacman
                && (_enabled.GetValueOrDefault(Backend.Pacman)
                    || _enabled.GetValueOrDefault(Backend.Aur)))
            || (SystemBackend == Backend.Apt && _enabled.GetValueOrDefault(Backend.Apt))
            || _enabled.GetValueOrDefault(Backend.Flatpak)
            || _enabled.GetValueOrDefault(Backend.Cargo)
            || _enabled.GetValueOrDefault(Backend.Mise)
            || _enabled.GetValueOrDefault(Backend.Rustup)
            || _enabled.GetValueOrDefault(Backend.Fvm);

    /// <summary>
    /// The system package manager actually usable on this machine. pacman and
    /// APT occupy the same role, so a system normally uses only one of them;
    /// pacman wins when both happen to be installed.
    /// </summary>
    public Backend SystemBackend => _systemBackendCache ??= DetectSystemBackend();

    private Backend DetectSystemBackend()
    {
        var pacman = _enabled.GetValueOrDefault(Backend.Pacman)
            && SystemInfo.HasPacmanManager;
        // APT here means the dpkg stack. apt-rpm distributions are not
        // supported by the APT backend and must not be selected by an
        // executable that merely happens to be called apt-get.
        var apt = _enabled.GetValueOrDefault(Backend.Apt)
            && SystemInfo.HasAptManager;

        // Resolve ambiguity by distribution family first. Debian/Ubuntu
        // images can contain an unrelated executable named pacman (the
        // ncurses game), and an Arch installation can carry dpkg for
        // cross-building; the family says which manager owns the system.
        if (SystemInfo.IsDebianFamily && apt)
            return Backend.Apt;
        if (SystemInfo.IsArchFamily && pacman)
            return Backend.Pacman;
        if (pacman)
            return Backend.Pacman;
        if (apt)
            return Backend.Apt;

        // No usable manager: keep the enabled choice so diagnostics can show
        // exactly which tools are missing.
        return _enabled.GetValueOrDefault(Backend.Pacman)
            ? Backend.Pacman
            : Backend.Apt;
    }

    public bool IsCoreBackend(Backend backend)
        => backend == SystemBackend
            || (SystemBackend == Backend.Pacman && backend == Backend.Aur);

    public void SetProxy(ProxySettings proxy)
    {
        var environments = new Dictionary<Backend, IReadOnlyDictionary<string, string?>>();
        foreach (var backend in Enum.GetValues<Backend>())
        {
            if (backend == Backend.AppImage)
                continue;
            environments[backend] = proxy.BuildEnvironment(backend);
        }
        _proxyEnvironments = environments;
    }

    private IReadOnlyDictionary<string, string?>? ProxyEnvironment(Backend backend)
        => _proxyEnvironments.TryGetValue(backend, out var environment) ? environment : null;

    private IReadOnlyDictionary<string, string?>? EnvironmentWith(
        Backend backend, params (string Key, string Value)[] overrides)
    {
        _proxyEnvironments.TryGetValue(backend, out var proxy);
        if ((proxy is null || proxy.Count == 0) && overrides.Length == 0)
            return null;

        var environment = proxy is null
            ? new Dictionary<string, string?>()
            : new Dictionary<string, string?>(proxy);
        foreach (var (key, value) in overrides)
            environment[key] = value;
        return environment;
    }

    private void Report(string message) => Message?.Invoke(message);

    /// <summary>
    /// Checks the executables the enabled backends rely on. Missing optional
    /// tools only disable a sub-feature (cache cleanup/update checks), while
    /// missing required tools leave the backend unusable.
    /// </summary>
    public IReadOnlyList<BackendDiagnostic> GetDiagnostics()
    {
        var diagnostics = new List<BackendDiagnostic>();

        void Add(Backend backend, string tool, bool required, string purpose, bool? available = null)
            => diagnostics.Add(new BackendDiagnostic(
                backend, tool, required,
                available ?? CommandRunner.HasExecutable(tool),
                purpose));

        if (SystemBackend == Backend.Pacman
            && (_enabled[Backend.Pacman] || _enabled[Backend.Aur]))
        {
            Add(Backend.Pacman, "pacman", true, "Package manager",
                SystemInfo.HasPacmanManager);
            Add(Backend.Pacman, "sudo", true, "Administrator privileges");
        }

        if (SystemBackend == Backend.Pacman && _enabled[Backend.Pacman])
        {
            // checkupdates is part of pacman-contrib and is missing on some
            // derivatives; update checks fall back to "pacman -Qu".
            Add(Backend.Pacman, "checkupdates", false, "Package update checks");
            Add(Backend.Pacman, "paccache", false, "Cache cleanup");
        }

        if (SystemBackend == Backend.Pacman && _enabled[Backend.Aur])
        {
            var helper = AurHelper();
            Add(Backend.Aur, helper ?? "paru / yay", true, "AUR helper", helper is not null);
        }

        if (SystemBackend == Backend.Apt && _enabled[Backend.Apt])
        {
            Add(Backend.Apt, "apt-get", true, "Package manager");
            Add(Backend.Apt, "apt", true, "Package listings and update checks");
            Add(Backend.Apt, "dpkg", true, "Package database");
            Add(Backend.Apt, "dpkg-query", true, "Installed package queries");
            Add(Backend.Apt, "apt-cache", true, "Package metadata");
            Add(Backend.Apt, "apt-mark", true, "Install reason tracking");
            Add(Backend.Apt, "sudo", true, "Administrator privileges");
        }

        if (_enabled[Backend.Flatpak])
            Add(Backend.Flatpak, "flatpak", true, "Flatpak support");

        if (_enabled[Backend.Cargo])
        {
            Add(Backend.Cargo, "cargo", true, "Cargo support");
            // Only update checks need the cargo-update subcommand; the Cargo
            // backend itself keeps working when it is absent.
            Add(Backend.Cargo, "cargo-install-update", false, "Cargo update checks");
        }

        if (_enabled[Backend.Mise])
            Add(Backend.Mise, "mise", true, "Developer tool support");
        if (_enabled[Backend.Rustup])
            Add(Backend.Rustup, "rustup", true, "Developer tool support");
        if (_enabled[Backend.Fvm])
            Add(Backend.Fvm, "fvm", true, "Developer tool support");

        return diagnostics;
    }

    // ---------------------------------------------------------------- queries

    public enum CacheCleanMode
    {
        Uninstalled,
        KeepLatest,
        All,
    }

    public sealed record CacheUsage(
        Backend SystemBackend,
        string SystemPath,
        string SystemSize,
        string AurHelper,
        string AurPath,
        string AurSize,
        bool HasPaccache);

    /// <summary>Sizes of the active system package cache and the AUR helper cache.</summary>
    public async Task<CacheUsage> GetCacheUsageAsync(CancellationToken cancellationToken)
    {
        if (SystemBackend == Backend.Apt)
        {
            var aptCache = await AptCacheDirectoryAsync(cancellationToken).ConfigureAwait(false);
            var size = await DirectorySizeAsync(aptCache, cancellationToken).ConfigureAwait(false);
            return new CacheUsage(
                Backend.Apt, aptCache, size, string.Empty, string.Empty, string.Empty, false);
        }

        var pacmanCache = PacmanCacheDirectory();
        var helper = AurHelper() ?? string.Empty;
        var cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrEmpty(cacheHome))
        {
            cacheHome = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        }
        var aurPath = helper switch
        {
            "paru" => Path.Combine(cacheHome, "paru"),
            "yay" => Path.Combine(cacheHome, "yay"),
            _ => string.Empty,
        };

        var pacmanSize = await DirectorySizeAsync(pacmanCache, cancellationToken).ConfigureAwait(false);
        var aurSize = aurPath.Length == 0
            ? string.Empty
            : await DirectorySizeAsync(aurPath, cancellationToken).ConfigureAwait(false);

        return new CacheUsage(
            Backend.Pacman,
            pacmanCache,
            pacmanSize,
            helper,
            aurPath,
            aurSize,
            CommandRunner.HasExecutable("paccache"));
    }

    /// <summary>
    /// Removes cached packages for the active system backend. pacman prefers
    /// paccache and falls back to pacman -Sc; APT uses its native clean and
    /// autoclean actions.
    /// </summary>
    public async Task<CommandRunner.Result> CleanSystemCacheAsync(
        CacheCleanMode mode, CancellationToken cancellationToken)
    {
        var sudo = await EnsureSudoAsync(cancellationToken).ConfigureAwait(false);
        if (!sudo.Ok)
            return new CommandRunner.Result(false, Loc.T("Authentication failed"));
        await using var askpass = CreateAskpass(sudo.Password, cancellationToken);
        var sudoCommand = string.IsNullOrEmpty(askpass?.SudoPath)
            ? "sudo"
            : askpass.SudoPath;

        if (SystemBackend == Backend.Apt)
        {
            var action = mode == CacheCleanMode.All ? "clean" : "autoclean";
            Report(Loc.T("Cleaning APT cache…"));
            var aptArguments = AptSudoWith(askpass?.SudoPath, "apt-get", action, "-y");
            var aptRun = await CommandRunner.RunAsync(
                aptArguments[0], aptArguments.Skip(1), _downloadTimeoutMilliseconds,
                AptEnvironment(), cancellationToken, operation: true).ConfigureAwait(false);
            Report(aptRun.Ok ? Loc.T("Cache cleaned") : Loc.T("Failed: %1", "APT cache"));
            return aptRun;
        }

        string executable;
        List<string> arguments;
        string? standardInput = null;
        if (mode == CacheCleanMode.KeepLatest && CommandRunner.HasExecutable("paccache"))
        {
            executable = sudoCommand;
            arguments = ["paccache", "-rk1"];
        }
        else if (mode == CacheCleanMode.All)
        {
            if (CommandRunner.HasExecutable("paccache"))
            {
                // Keeping zero versions removes every cached package without
                // an interactive prompt.
                executable = sudoCommand;
                arguments = ["paccache", "-rk0"];
            }
            else
            {
                // "pacman -Scc --noconfirm" answers "remove ALL files from
                // cache?" with its default No, so the cache stays populated.
                // Feed the two prompts explicitly instead.
                executable = sudoCommand;
                arguments = ["pacman", "-Scc"];
                standardInput = "y\ny\n";
            }
        }
        else if (CommandRunner.HasExecutable("paccache"))
        {
            executable = sudoCommand;
            arguments = ["paccache", "-ruk0"];
        }
        else
        {
            executable = sudoCommand;
            arguments = ["pacman", "-Sc", "--noconfirm"];
        }

        Report(Loc.T("Cleaning pacman cache…"));
        var run = await CommandRunner.RunAsync(
            executable, arguments, _downloadTimeoutMilliseconds, null, cancellationToken,
            operation: true, standardInput: standardInput).ConfigureAwait(false);
        Report(run.Ok ? Loc.T("Cache cleaned") : Loc.T("Failed: %1", "pacman cache"));
        return run;
    }

    /// <summary>Cleans the AUR helper cache using its native -Sc/-Scc flags.</summary>
    public async Task<CommandRunner.Result> CleanAurCacheAsync(
        bool all, CancellationToken cancellationToken)
    {
        var helper = AurHelper();
        if (helper is null)
            return new CommandRunner.Result(false, Loc.T("No AUR helper (paru or yay) found"));

        var sudo = await EnsureSudoAsync(cancellationToken).ConfigureAwait(false);
        if (!sudo.Ok)
            return new CommandRunner.Result(false, Loc.T("Authentication failed"));

        await using var askpass = SudoAskpass.TryCreate(
            _passwordProvider, sudo.Password,
            candidate => ValidateSudoPasswordAsync(candidate, cancellationToken));
        Report(Loc.T("Cleaning the AUR helper cache…"));
        var arguments = new List<string> { all ? "-Scc" : "-Sc" };
        string? standardInput = null;
        if (all)
        {
            // The helper's "remove all" prompt defaults to No, and
            // --noconfirm would take that default. paru also forwards the
            // operation to pacman, whose two cache prompts read the same
            // input first, so confirm generously many prompts.
            standardInput = "y\ny\ny\ny\ny\ny\ny\ny\n";
        }
        else
        {
            arguments.Add("--noconfirm");
        }
        if (helper == "paru")
        {
            // Keep this action scoped to the AUR cache instead of also
            // cleaning pacman's cache. paru only removes whole clone
            // directories when --delete is set; "-Scc" alone cleans
            // untracked files and leaves the repositories behind.
            arguments.Add("--aur");
            if (all)
                arguments.Add("--delete");
        }
        AddSudoOverride(arguments, askpass?.SudoPath);
        var run = await CommandRunner.RunAsync(
            helper, arguments, _downloadTimeoutMilliseconds,
            ProxyEnvironment(Backend.Aur), cancellationToken, operation: true,
            standardInput: standardInput).ConfigureAwait(false);
        Report(run.Ok ? Loc.T("Cache cleaned") : Loc.T("Failed: %1", "AUR cache"));
        return run;
    }

    /// <summary>Removes Flatpak runtimes no installed application needs.</summary>
    public async Task<CommandRunner.Result> CleanFlatpakUnusedAsync(
        CancellationToken cancellationToken)
    {
        Report(Loc.T("Removing unused Flatpak runtimes…"));
        var run = await RunNetworkAsync(
            "flatpak", ["uninstall", "--unused", "-y"],
            _downloadTimeoutMilliseconds, ProxyEnvironment(Backend.Flatpak),
            cancellationToken, operation: true).ConfigureAwait(false);
        Report(run.Ok ? Loc.T("Unused runtimes removed") : Loc.T("Failed: %1", "Flatpak"));
        return run;
    }

    /// <summary>
    /// Downloads fresh repository metadata. This is kept separate from the
    /// list reload because a partial upgrade (sync without upgrading) is
    /// discouraged; the UI warns before calling it.
    /// </summary>
    public async Task<CommandRunner.Result> SyncDatabasesAsync(CancellationToken cancellationToken)
    {
        var messages = new List<string>();

        if (SystemBackend == Backend.Pacman
            && (_enabled[Backend.Pacman] || _enabled[Backend.Aur]))
        {
            var sudo = await EnsureSudoAsync(cancellationToken).ConfigureAwait(false);
            if (!sudo.Ok)
                return new CommandRunner.Result(false, Loc.T("Authentication failed"));
            await using var askpass = CreateAskpass(sudo.Password, cancellationToken);

            Report(Loc.T("Syncing package databases…"));
            var pacmanArguments = PacmanSudoWith(
                askpass?.SudoPath, "pacman", "-Sy", "--noconfirm");
            var run = await RunNetworkAsync(
                pacmanArguments[0], pacmanArguments.Skip(1), _downloadTimeoutMilliseconds,
                null, cancellationToken, operation: true).ConfigureAwait(false);
            if (!run.Ok)
                return run;
            messages.Add("pacman");
        }

        if (SystemBackend == Backend.Apt && _enabled[Backend.Apt])
        {
            var sudo = await EnsureSudoAsync(cancellationToken).ConfigureAwait(false);
            if (!sudo.Ok)
                return new CommandRunner.Result(false, Loc.T("Authentication failed"));
            await using var askpass = CreateAskpass(sudo.Password, cancellationToken);

            Report(Loc.T("Syncing package databases…"));
            var arguments = AptSudoWith(askpass?.SudoPath, "apt-get", "update", "-y");
            var run = await RunNetworkAsync(
                arguments[0], arguments.Skip(1), _downloadTimeoutMilliseconds,
                AptEnvironment(), cancellationToken, operation: true).ConfigureAwait(false);
            if (!run.Ok)
                return run;
            messages.Add("APT");
        }

        if (_enabled[Backend.Flatpak])
        {
            var run = await RunNetworkAsync(
                "flatpak", ["update", "--appstream"], _downloadTimeoutMilliseconds,
                ProxyEnvironment(Backend.Flatpak), cancellationToken, operation: true).ConfigureAwait(false);
            if (!run.Ok)
            {
                if (run.Output.Length > 0)
                    messages.Add(run.Output.Trim());
                else
                    messages.Add(Loc.T("Failed: %1", "Flatpak"));
                Report(Loc.T("Failed: %1", "Flatpak"));
                return new CommandRunner.Result(false, string.Join("\n", messages));
            }
        }

        Report(Loc.T("Databases synced"));
        return new CommandRunner.Result(true, string.Join("\n", messages));
    }

    /// <summary>Currently installed pacman or APT package versions.</summary>
    public async Task<Dictionary<string, string>> GetInstalledVersionsAsync(CancellationToken cancellationToken)
    {
        if (SystemBackend == Backend.Apt)
            return await QueryAptInstalledVersionsAsync(cancellationToken).ConfigureAwait(false);

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var environment = EnvironmentWith(Backend.Pacman, ("LANG", "C"), ("LC_ALL", "C"));
        var run = await CommandRunner.RunAsync(
            "pacman", ["-Q"], _queryTimeoutMilliseconds, environment, cancellationToken).ConfigureAwait(false);
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            var space = line.IndexOf(' ');
            if (space <= 0)
                continue;
            result[line[..space]] = line[(space + 1)..].Trim();
        }
        return result;
    }

    private static string PacmanCacheDirectory()
    {
        const string fallback = "/var/cache/pacman/pkg";
        try
        {
            foreach (var rawLine in File.ReadLines("/etc/pacman.conf"))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;
                if (!line.StartsWith("CacheDir", StringComparison.OrdinalIgnoreCase))
                    continue;
                var equals = line.IndexOf('=');
                if (equals < 0)
                    continue;
                var value = line[(equals + 1)..].Trim();
                var end = value.IndexOfAny(['#', ' ', '\t', ',']);
                if (end >= 0)
                    value = value[..end];
                if (value.Length > 0)
                    return value;
            }
        }
        catch
        {
            // An unreadable pacman.conf falls back to the packaged default.
        }
        return fallback;
    }

    private static async Task<string> DirectorySizeAsync(string path, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
            return Loc.T("Not present");

        // "du" is far faster than walking a 20+ GiB cache from managed code.
        // Root-owned download-* directories are not readable by the user, and
        // du then exits 1 while still printing the correct total. Treat that
        // as a normal partial result instead of a failed command.
        var run = await CommandRunner.RunAsync(
            "du", ["-sh", "--", path], 120_000, null, cancellationToken,
            expectedExits: [new CommandRunner.ExpectedExit(
                1, "Some cache files are not readable")])
            .ConfigureAwait(false);
        // du prints "<size>\t<path>"; ignore a trailing error line produced
        // for unreadable subdirectories.
        var lines = run.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .ToList();
        var separated = lines.LastOrDefault(line => line.IndexOf('\t') > 0);
        if (separated is not null)
            return separated[..separated.IndexOf('\t')];
        var line = lines.LastOrDefault()?.Trim() ?? string.Empty;
        return line.Length == 0 ? "—" : line;
    }

    /// <summary>
    /// Captures the installed packages using each backend's native export
    /// command, falling back to the already-loaded package list when a
    /// backend has no usable export command. Entries are enriched with the
    /// install reason and origin from the normal query.
    /// </summary>
    public async Task<PackageSnapshot> CaptureSnapshotAsync(
        CancellationToken cancellationToken, bool saveIcons = false)
    {
        var loaded = await LoadPackagesAsync(cancellationToken).ConfigureAwait(false);
        var lookup = BuildSnapshotLookup(loaded);
        var entries = new List<SnapshotEntry>();

        if (SystemBackend == Backend.Pacman && _enabled[Backend.Pacman])
            await AddPacmanExportAsync(entries, Backend.Pacman, "-Qn", lookup, loaded, cancellationToken).ConfigureAwait(false);
        if (SystemBackend == Backend.Pacman && _enabled[Backend.Aur])
            await AddPacmanExportAsync(entries, Backend.Aur, "-Qm", lookup, loaded, cancellationToken).ConfigureAwait(false);
        if (SystemBackend == Backend.Apt && _enabled[Backend.Apt])
            await AddAptExportAsync(entries, lookup, loaded, cancellationToken).ConfigureAwait(false);
        if (_enabled[Backend.Flatpak])
            await AddFlatpakExportAsync(entries, lookup, loaded, cancellationToken).ConfigureAwait(false);
        if (_enabled[Backend.Cargo])
            await AddCargoExportAsync(entries, lookup, loaded, cancellationToken).ConfigureAwait(false);

        // These backends only expose their installed set through the same
        // listing commands the normal query already uses.
        foreach (var backend in new[] { Backend.Mise, Backend.Rustup, Backend.Fvm })
        {
            if (_enabled[backend])
                AddSnapshotFallback(entries, loaded, backend);
        }

        // AppImages are managed separately from the package backends, so they
        // are always included as metadata. The AppImage files themselves are
        // never copied; only an optional icon is stored with the snapshot.
        AddAppImageSnapshotEntries(entries);

        var packages = entries
            .GroupBy(entry => (entry.Backend,
                entry.PackageId.Length > 0 ? entry.PackageId : entry.Name))
            .Select(group => group.First())
            .OrderBy(entry => entry.Backend)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var snapshot = new PackageSnapshot { Packages = packages };
        if (saveIcons)
        {
            await SnapshotIconStore
                .CaptureAsync(snapshot, packages, cancellationToken)
                .ConfigureAwait(false);
        }
        return snapshot;
    }

    private static Dictionary<(Backend, string), Package> BuildSnapshotLookup(List<Package> loaded)
    {
        var lookup = new Dictionary<(Backend, string), Package>();
        foreach (var package in loaded)
        {
            if (!package.Installed)
                continue;
            lookup.TryAdd((package.Backend, package.Name), package);
            if (package.PackageId.Length > 0)
                lookup.TryAdd((package.Backend, package.PackageId), package);
        }
        return lookup;
    }

    private static void AddSnapshotEntry(
        List<SnapshotEntry> entries, Backend backend, string name, string version,
        Dictionary<(Backend, string), Package> lookup, string? packageId = null)
    {
        var identity = string.IsNullOrEmpty(packageId) ? name : packageId;
        lookup.TryGetValue((backend, identity), out var package);
        if (package is null && identity != name)
            lookup.TryGetValue((backend, name), out package);
        entries.Add(new SnapshotEntry
        {
            Backend = backend,
            Name = name,
            PackageId = packageId ?? package?.EffectiveId ?? name,
            Version = version,
            Origin = package?.Origin ?? string.Empty,
            Description = package?.Description ?? string.Empty,
            Size = package?.Size ?? string.Empty,
            InstallDate = package?.InstallDate ?? string.Empty,
            Architecture = package?.Architecture ?? string.Empty,
            Explicit = backend is Backend.Pacman or Backend.Aur or Backend.Apt
                ? package?.Explicit ?? false
                : null,
            Orphan = package?.Orphan ?? false,
        });
    }

    private async Task AddPacmanExportAsync(
        List<SnapshotEntry> entries, Backend backend, string query,
        Dictionary<(Backend, string), Package> lookup, List<Package> loaded,
        CancellationToken cancellationToken)
    {
        var expected = query == "-Qm"
            ? new[] { new CommandRunner.ExpectedExit(1, "No AUR packages", RequireEmptyOutput: true) }
            : null;
        var run = await CommandRunner.RunAsync(
            "pacman", [query], _queryTimeoutMilliseconds,
            ProxyEnvironment(backend), cancellationToken,
            expectedExits: expected).ConfigureAwait(false);
        if (!run.Ok)
        {
            AddSnapshotFallback(entries, loaded, backend);
            return;
        }

        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            var space = line.IndexOf(' ');
            AddSnapshotEntry(
                entries, backend,
                space < 0 ? line : line[..space],
                space < 0 ? string.Empty : line[(space + 1)..].Trim(),
                lookup);
        }
    }

    private async Task AddFlatpakExportAsync(
        List<SnapshotEntry> entries, Dictionary<(Backend, string), Package> lookup,
        List<Package> loaded, CancellationToken cancellationToken)
    {
        var run = await CommandRunner.RunAsync(
            "flatpak", ["list", "--app", "--columns=application,version"],
            _queryTimeoutMilliseconds, ProxyEnvironment(Backend.Flatpak), cancellationToken).ConfigureAwait(false);
        if (!run.Ok)
        {
            AddSnapshotFallback(entries, loaded, Backend.Flatpak);
            return;
        }

        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0)
                continue;
            var columns = line.Split('\t');
            if (columns.Length == 0 || columns[0].Length == 0)
                continue;
            AddSnapshotEntry(
                entries, Backend.Flatpak, columns[0],
                columns.Length > 1 ? columns[1] : string.Empty, lookup);
        }
    }

    private async Task AddCargoExportAsync(
        List<SnapshotEntry> entries, Dictionary<(Backend, string), Package> lookup,
        List<Package> loaded, CancellationToken cancellationToken)
    {
        var run = await CommandRunner.RunAsync(
            "cargo", ["install", "--list"], _queryTimeoutMilliseconds,
            ProxyEnvironment(Backend.Cargo), cancellationToken).ConfigureAwait(false);
        if (!run.Ok)
        {
            AddSnapshotFallback(entries, loaded, Backend.Cargo);
            return;
        }

        foreach (var rawLine in run.Output.Split('\n'))
        {
            var match = CargoInstalledRegex().Match(rawLine.TrimEnd('\r'));
            if (match.Success)
                AddSnapshotEntry(
                    entries, Backend.Cargo, match.Groups[1].Value,
                    match.Groups[2].Value, lookup);
        }
    }

    private static void AddAppImageSnapshotEntries(List<SnapshotEntry> entries)
    {
        foreach (var appImage in new AppImageManager().LoadInstalled())
        {
            var name = appImage.Name.Length > 0 ? appImage.Name : appImage.Id;
            if (name.Length == 0)
                continue;
            entries.Add(new SnapshotEntry
            {
                Backend = Backend.AppImage,
                Name = name,
                PackageId = appImage.Id,
                Version = appImage.Version,
                Origin = appImage.OriginalFileName,
                Description = appImage.Description,
                Size = HumanSize.Format(appImage.Size),
                InstallDate = appImage.InstalledAt.LocalDateTime
                    .ToString("yyyy-MM-dd HH:mm:ss"),
                Architecture = appImage.Architecture,
                IconSourcePath = appImage.IconPath,
                Explicit = null,
                Orphan = false,
            });
        }
    }

    private static void AddSnapshotFallback(
        List<SnapshotEntry> entries, List<Package> loaded, Backend backend)
    {
        foreach (var package in loaded)
        {
            if (package.Backend != backend || !package.Installed)
                continue;
            // Flatpak snapshots normally store the application id, not the
            // display name. Keep that identity in the fallback path too so a
            // later live query can match the snapshot entry.
            var name = backend == Backend.Flatpak && package.PackageId.Length > 0
                ? package.PackageId
                : package.Name;
            entries.Add(new SnapshotEntry
            {
                Backend = backend,
                Name = name,
                PackageId = package.EffectiveId,
                Version = package.Version,
                Origin = package.Origin,
                Description = package.Description,
                Size = package.Size,
                InstallDate = package.InstallDate,
                Architecture = package.Architecture,
                Explicit = backend is Backend.Pacman or Backend.Aur or Backend.Apt ? package.Explicit : null,
                Orphan = package.Orphan,
            });
        }
    }

    public sealed record PackageLoadResult(
        List<Package> Packages, IReadOnlySet<Backend> LoadedBackends);

    private sealed record QueryResult(List<Package> Packages, bool Ok);

    /// <summary>
    /// Loads the enabled backends, or only the requested subset when
    /// <paramref name="backends"/> is supplied. Pacman and AUR share one
    /// query, so requesting either reloads both sides of that query.
    /// </summary>
    public async Task<List<Package>> LoadPackagesAsync(
        CancellationToken cancellationToken,
        IReadOnlyCollection<Backend>? backends = null)
        => (await LoadPackagesWithStatusAsync(cancellationToken, backends)
            .ConfigureAwait(false)).Packages;

    /// <summary>
    /// Same as <see cref="LoadPackagesAsync"/> but also reports which
    /// backends actually answered. A failed backend is not authoritative, so
    /// the history catalogue must not mark its packages as removed.
    /// </summary>
    public async Task<PackageLoadResult> LoadPackagesWithStatusAsync(
        CancellationToken cancellationToken,
        IReadOnlyCollection<Backend>? backends = null)
    {
        bool Wants(Backend backend) => backends is null || backends.Contains(backend);
        var tasks = new List<Task<(Backend Backend, QueryResult Result)>>();
        if (SystemBackend == Backend.Pacman
            && (_enabled[Backend.Pacman] || _enabled[Backend.Aur])
            && (Wants(Backend.Pacman) || Wants(Backend.Aur)))
        {
            tasks.Add(Wrap(Backend.Pacman, QueryPacmanAsync(cancellationToken)));
        }
        if (SystemBackend == Backend.Apt && _enabled[Backend.Apt] && Wants(Backend.Apt))
            tasks.Add(Wrap(Backend.Apt, QueryAptAsync(cancellationToken)));
        if (_enabled[Backend.Flatpak] && Wants(Backend.Flatpak))
            tasks.Add(Wrap(Backend.Flatpak, QueryFlatpakAsync(cancellationToken)));
        if (_enabled[Backend.Cargo] && Wants(Backend.Cargo))
            tasks.Add(Wrap(Backend.Cargo, QueryCargoAsync(cancellationToken)));
        if (_enabled[Backend.Mise] && Wants(Backend.Mise))
            tasks.Add(Wrap(Backend.Mise, QueryMiseAsync(cancellationToken)));
        if (_enabled[Backend.Rustup] && Wants(Backend.Rustup))
            tasks.Add(Wrap(Backend.Rustup, QueryRustupAsync(cancellationToken)));
        if (_enabled[Backend.Fvm] && Wants(Backend.Fvm))
            tasks.Add(Wrap(Backend.Fvm, QueryFvmAsync(cancellationToken)));

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var packages = new List<Package>();
        var loaded = new HashSet<Backend>();
        foreach (var (backend, result) in results)
        {
            // A failed query may contain partial or error output; keep it out
            // of both the list and the history catalogue.
            if (!result.Ok)
                continue;
            packages.AddRange(result.Packages);
            if (backend == Backend.Pacman)
            {
                if (_enabled[Backend.Pacman])
                    loaded.Add(Backend.Pacman);
                if (_enabled[Backend.Aur])
                    loaded.Add(Backend.Aur);
            }
            else if (_enabled[backend])
            {
                loaded.Add(backend);
            }
        }
        return new PackageLoadResult(packages, loaded);

        static async Task<(Backend Backend, QueryResult Result)> Wrap(
            Backend backend, Task<QueryResult> query)
            => (backend, await query.ConfigureAwait(false));
    }

    private async Task<QueryResult> QueryPacmanAsync(CancellationToken cancellationToken)
    {
        // LANG/LC_ALL=C keep the "key : value" layout stable for parsing.
        var environment = EnvironmentWith(Backend.Pacman, ("LANG", "C"), ("LC_ALL", "C"));
        var query = await CommandRunner.RunAsync("pacman", ["-Qi"], _queryTimeoutMilliseconds, environment, cancellationToken)
            .ConfigureAwait(false);
        var installed = ParsePackageInfo(query.Output, installed: true);

        // "pacman -Si" carries the same detail block for every sync package,
        // including the ones that are not installed. One pass also supplies
        // the repository for installed packages, since "pacman -Qi" does not
        // include one on every system.
        var syncQuery = await CommandRunner.RunAsync(
            "pacman", ["-Si"], _queryTimeoutMilliseconds, environment, cancellationToken)
            .ConfigureAwait(false);
        var syncAvailable = syncQuery.Ok;
        if (!syncAvailable)
        {
            Report(Loc.T(
                "Could not read repository metadata; installed packages are shown without repository information."));
        }
        var sync = new Dictionary<string, Package>(StringComparer.Ordinal);
        var syncOrder = new List<string>();
        foreach (var available in ParsePackageInfo(syncQuery.Output, installed: false))
        {
            if (sync.TryAdd(available.Name, available))
                syncOrder.Add(available.Name);
        }

        var orphanRun = await CommandRunner.RunAsync(
            "pacman", ["-Qdtq"], _queryTimeoutMilliseconds, environment, cancellationToken,
            expectedExits: [new CommandRunner.ExpectedExit(1, "No orphans", RequireEmptyOutput: true)]).ConfigureAwait(false);
        var orphans = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawLine in orphanRun.Output.Split('\n'))
        {
            var name = rawLine.Trim();
            if (name.Length > 0)
                orphans.Add(name);
        }

        var enabled = new List<Package>(installed.Count + sync.Count);
        var installedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in installed)
        {
            item.Orphan = orphans.Contains(item.Name);
            installedNames.Add(item.Name);
            if (syncAvailable && sync.TryGetValue(item.Name, out var entry))
            {
                item.Origin = entry.Origin;
                item.Backend = Backend.Pacman;
                item.Foreign = false;
                if (_enabled[Backend.Pacman])
                    enabled.Add(item);
            }
            else if (!syncAvailable)
            {
                // Without the sync database there is no way to distinguish
                // repository packages from AUR/local ones. Keep them as system
                // packages so they remain visible and removable; do not hide
                // them all when the AUR backend is disabled.
                item.Origin = string.Empty;
                item.Backend = Backend.Pacman;
                item.Foreign = false;
                if (_enabled[Backend.Pacman])
                    enabled.Add(item);
            }
            else
            {
                item.Origin = Loc.T("AUR / local");
                item.Backend = Backend.Aur;
                item.Foreign = true;
                if (_enabled[Backend.Aur])
                    enabled.Add(item);
            }
        }

        // Repo packages that are not installed are kept available for the
        // "not installed" / "all" list filters and for direct installation.
        if (_enabled[Backend.Pacman])
        {
            foreach (var name in syncOrder)
            {
                if (!installedNames.Contains(name))
                    enabled.Add(sync[name]);
            }
        }
        return new QueryResult(enabled, query.Ok && installed.Count > 0);
    }

    /// <summary>
    /// Parses one or more "key : value" package blocks as printed by
    /// "pacman -Qi" and "pacman -Si". Continuation lines belong to the
    /// previous key.
    /// </summary>
    private static List<Package> ParsePackageInfo(string output, bool installed)
    {
        var result = new List<Package>();
        var package = new Package();
        string? currentKey = null;

        void Append(string key, string value)
        {
            switch (key)
            {
                case "name": package.Name += " " + value; break;
                case "version": package.Version += " " + value; break;
                case "description": package.Description += " " + value; break;
                case "origin": package.Origin += " " + value; break;
                case "size": package.Size += " " + value; break;
                case "downloadsize": package.DownloadSize += " " + value; break;
                case "date": package.InstallDate += " " + value; break;
                case "builddate": package.BuildDate += " " + value; break;
                case "reason": package.InstallReason += " " + value; break;
                case "packager": package.Packager += " " + value; break;
                case "url": package.Url += " " + value; break;
                case "licenses": package.Licenses += " " + value; break;
                case "architecture": package.Architecture += " " + value; break;
                case "groups": package.Groups += " " + value; break;
                case "provides": package.Provides += " " + value; break;
                case "optionaldeps":
                    // Optional dependencies are "name: description" entries
                    // that may contain spaces, so keep one entry per line
                    // instead of joining them with spaces.
                    package.OptionalDeps = package.OptionalDeps.Length == 0
                        ? value
                        : package.OptionalDeps + "\n" + value;
                    break;
                case "conflicts": package.Conflicts += " " + value; break;
                case "depends": package.Depends += " " + value; break;
                case "requiredby": package.RequiredBy += " " + value; break;
            }
        }

        void Flush()
        {
            if (!string.IsNullOrEmpty(package.Name))
            {
                package.PackageId = package.Name;
                package.Backend = Backend.Pacman;
                package.Installed = installed;
                // pacman prints the literal "None" for empty list fields.
                package.Groups = CleanList(package.Groups);
                package.Provides = CleanList(package.Provides);
                package.OptionalDeps = CleanList(package.OptionalDeps);
                package.Conflicts = CleanList(package.Conflicts);
                package.Depends = CleanList(package.Depends);
                package.RequiredBy = CleanList(package.RequiredBy);
                result.Add(package);
            }
            package = new Package();
        }

        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                Flush();
                currentKey = null;
                continue;
            }
            var separator = line.IndexOf(" : ", StringComparison.Ordinal);
            if (separator < 0)
            {
                // Continuation of the previous (wrapped) value.
                if (currentKey is not null)
                    Append(currentKey, line.Trim());
                continue;
            }
            var key = line[..separator].Trim();
            var value = line[(separator + 3)..].Trim();
            switch (key)
            {
                case "Name": package.Name = value; currentKey = "name"; break;
                case "Version": package.Version = value; currentKey = "version"; break;
                case "Description": package.Description = value; currentKey = "description"; break;
                case "Repository": package.Origin = value; currentKey = "origin"; break;
                case "Installed Size": package.Size = value; currentKey = "size"; break;
                case "Download Size": package.DownloadSize = value; currentKey = "downloadsize"; break;
                case "Install Date": package.InstallDate = value; currentKey = "date"; break;
                case "Build Date": package.BuildDate = value; currentKey = "builddate"; break;
                case "Install Reason":
                    package.InstallReason = value;
                    package.Explicit = value.StartsWith("Explicitly", StringComparison.OrdinalIgnoreCase);
                    currentKey = "reason";
                    break;
                case "Packager": package.Packager = value; currentKey = "packager"; break;
                case "URL": package.Url = value; currentKey = "url"; break;
                case "Licenses": package.Licenses = value; currentKey = "licenses"; break;
                case "Architecture": package.Architecture = value; currentKey = "architecture"; break;
                case "Groups": package.Groups = value; currentKey = "groups"; break;
                case "Provides": package.Provides = value; currentKey = "provides"; break;
                case "Optional Deps": package.OptionalDeps = value; currentKey = "optionaldeps"; break;
                case "Conflicts With": package.Conflicts = value; currentKey = "conflicts"; break;
                case "Depends On": package.Depends = value; currentKey = "depends"; break;
                case "Required By": package.RequiredBy = value; currentKey = "requiredby"; break;
                default: currentKey = null; break;
            }
        }
        Flush();
        return result;
    }

    private async Task<QueryResult> QueryFlatpakAsync(CancellationToken cancellationToken)
    {
        var result = new List<Package>();
        var run = await CommandRunner.RunAsync(
            "flatpak",
            [
                "list", "--app",
                "--columns=application,name,version,origin,description,arch,branch,runtime,installation,size",
            ],
            _queryTimeoutMilliseconds,
            ProxyEnvironment(Backend.Flatpak),
            cancellationToken).ConfigureAwait(false);
        // A failed flatpak invocation can still print an error message. It is
        // not package data, and merging stderr into stdout would otherwise add
        // a bogus "package" whose name is the exception text.
        if (!run.Ok)
            return new QueryResult(result, false);
        foreach (var line in run.Output.Split('\n'))
        {
            var columns = line.TrimEnd('\r').Split('\t');
            // Valid rows have one value per requested column; warnings and
            // error lines do not contain the tab separators.
            if (columns.Length < 2
                || string.IsNullOrEmpty(columns[0])
                || columns[0].Contains(' '))
            {
                continue;
            }
            var details = new FlatpakDetails
            {
                Branch = columns.Length > 6 ? columns[6] : string.Empty,
                Runtime = columns.Length > 7 ? columns[7] : string.Empty,
                Installation = columns.Length > 8 ? columns[8] : string.Empty,
            };
            var package = new Package
            {
                PackageId = columns[0],
                Name = columns.Length > 1 && !string.IsNullOrEmpty(columns[1]) ? columns[1] : columns[0],
                Version = columns.Length > 2 ? columns[2] : string.Empty,
                Origin = columns.Length > 3 ? columns[3] : string.Empty,
                Description = columns.Length > 4 ? columns[4] : string.Empty,
                Architecture = columns.Length > 5 ? columns[5] : string.Empty,
                Size = columns.Length > 9 ? columns[9] : string.Empty,
                Backend = Backend.Flatpak,
                Installed = true,
                Flatpak = details,
            };
            result.Add(package);
        }
        return new QueryResult(result, run.Ok);
    }

    /// <summary>
    /// Loads the rich information shown in the Flatpak detail pane. The list
    /// query already provides branch, runtime and installation; "flatpak info"
    /// adds license, SDK, commit and the app permissions.
    /// </summary>
    public async Task<FlatpakDetails?> QueryFlatpakDetailsAsync(
        Package package, CancellationToken cancellationToken)
    {
        if (package.Backend != Backend.Flatpak)
            return null;
        var existing = package.Flatpak;
        if (existing?.Loaded == true)
            return existing;
        var details = new FlatpakDetails
        {
            Branch = existing?.Branch ?? string.Empty,
            Runtime = existing?.Runtime ?? string.Empty,
            Installation = existing?.Installation ?? string.Empty,
        };
        package.Flatpak = details;

        var environment = EnvironmentWith(
            Backend.Flatpak, ("LANG", "C"), ("LC_ALL", "C"));
        var info = await CommandRunner.RunAsync(
            "flatpak", FlatpakInfoArguments(package, showPermissions: false),
            _queryTimeoutMilliseconds, environment, cancellationToken).ConfigureAwait(false);
        if (!info.Ok)
            return null;

        foreach (var rawLine in info.Output.Split('\n'))
        {
            var match = FlatpakInfoLineRegex().Match(rawLine.TrimEnd('\r'));
            if (!match.Success)
                continue;
            var label = match.Groups[1].Value;
            var value = match.Groups[2].Value.Trim();
            switch (label)
            {
                case "Arch": package.Architecture = value; break;
                case "Branch": details.Branch = value; break;
                case "Version": package.Version = value; break;
                case "License": details.License = value; break;
                case "Origin": package.Origin = value; break;
                case "Installation": details.Installation = value; break;
                case "Installed Size": package.Size = value; break;
                case "Runtime": details.Runtime = value; break;
                case "Sdk": details.Sdk = value; break;
                case "Date": details.CommitDate = value; break;
            }
        }

        var permissions = await CommandRunner.RunAsync(
            "flatpak", FlatpakInfoArguments(package, showPermissions: true),
            _queryTimeoutMilliseconds, environment, cancellationToken).ConfigureAwait(false);
        ParseFlatpakPermissions(permissions.Output, details);

        details.Loaded = true;
        package.Flatpak = details;
        if (details.License.Length > 0)
            package.Licenses = details.License;
        return details;
    }

    private static List<string> FlatpakInfoArguments(Package package, bool showPermissions)
    {
        var arguments = new List<string> { "info" };
        if (showPermissions)
            arguments.Add("--show-permissions");
        var installation = package.Flatpak?.Installation ?? string.Empty;
        if (installation.Equals("user", StringComparison.OrdinalIgnoreCase))
        {
            arguments.Add("--user");
        }
        else if (installation.Length == 0
            || installation.Equals("system", StringComparison.OrdinalIgnoreCase))
        {
            arguments.Add("--system");
        }
        else
        {
            arguments.Add("--installation=" + installation);
        }
        arguments.Add(package.EffectiveId);
        return arguments;
    }

    private static void ParseFlatpakPermissions(string output, FlatpakDetails details)
    {
        var section = string.Empty;
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
                continue;
            }
            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;
            var key = line[..separator].Trim();
            var value = FormatFlatpakPermissionValue(line[(separator + 1)..]);
            if (value.Length == 0)
                continue;
            switch (key)
            {
                case "shared": details.Shared = value; break;
                case "sockets": details.Sockets = value; break;
                case "devices": details.Devices = value; break;
                case "filesystems": details.Filesystems = value; break;
                case "features": details.Features = value; break;
                case "persistent": details.Persistent = value; break;
                default:
                    if (section == "Session Bus Policy")
                    {
                        var entry = key + "=" + value;
                        details.SessionBus = details.SessionBus.Length == 0
                            ? entry
                            : details.SessionBus + ", " + entry;
                    }
                    else if (section == "System Bus Policy")
                    {
                        var entry = key + "=" + value;
                        details.SystemBus = details.SystemBus.Length == 0
                            ? entry
                            : details.SystemBus + ", " + entry;
                    }
                    break;
            }
        }
    }

    private static string FormatFlatpakPermissionValue(string value)
        => string.Join(", ", value
            .Trim()
            .TrimEnd(';')
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static async Task<QueryResult> QueryCargoAsync(CancellationToken cancellationToken)
    {
        var result = new List<Package>();
        var cargoHome = Environment.GetEnvironmentVariable("CARGO_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo");
        var listFile = Path.Combine(cargoHome, ".crates.toml");
        if (!File.Exists(listFile))
            return new QueryResult(result, true);
        try
        {
            // The value is a TOML array that may span several lines when a
            // crate installs more than one binary. Parse the whole file so
            // those entries are not silently dropped.
            var text = await File.ReadAllTextAsync(listFile, cancellationToken)
                .ConfigureAwait(false);
            foreach (Match match in CargoEntryRegex().Matches(text))
            {
                var source = match.Groups[3].Value;
                var origin = source.StartsWith("registry+", StringComparison.Ordinal) ? "crates.io"
                    : source.StartsWith("git+", StringComparison.Ordinal) ? "git"
                    : source.StartsWith("path+", StringComparison.Ordinal) ? Loc.T("local path")
                    : source;
                var binaries = match.Groups[4].Value
                    .Split(',')
                    .Select(bin => bin.Trim().Trim('"'))
                    .Where(bin => bin.Length > 0);
                result.Add(new Package
                {
                    Name = match.Groups[1].Value,
                    PackageId = match.Groups[1].Value,
                    Version = match.Groups[2].Value,
                    Origin = origin,
                    Source = source,
                    Binaries = string.Join(", ", binaries),
                    Backend = Backend.Cargo,
                    Installed = true,
                });
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return new QueryResult(result, false);
        }
        return new QueryResult(result, true);
    }

    private async Task<QueryResult> QueryMiseAsync(CancellationToken cancellationToken)
    {
        var result = new List<Package>();
        var run = await CommandRunner.RunAsync(
                "mise", ["ls"], _queryTimeoutMilliseconds,
                ProxyEnvironment(Backend.Mise), cancellationToken)
            .ConfigureAwait(false);
        if (!run.Ok)
            return new QueryResult(result, false);
        // Rows: "tool version config-path requested". A tool with several
        // installed versions gets one row per version. Configured versions
        // that are not installed are marked "(missing)" and must not be shown
        // as installed packages.
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var tokens = WhitespaceRegex().Split(rawLine.Trim());
            if (tokens.Length < 2
                || tokens[0].Length == 0
                || tokens[0] is "Tool" or "mise"
                || tokens[0].StartsWith("warn", StringComparison.OrdinalIgnoreCase)
                || tokens[0].StartsWith("error", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (tokens.Any(token => token.Equals(
                    "(missing)", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            var name = tokens[0];
            var version = tokens[1];
            result.Add(new Package
            {
                Name = name,
                Version = version,
                PackageId = name + "@" + version,
                Origin = tokens.Length > 2 ? tokens[2] : string.Empty,
                Backend = Backend.Mise,
                Installed = true,
            });
        }
        return new QueryResult(result, true);
    }

    private async Task<QueryResult> QueryRustupAsync(CancellationToken cancellationToken)
    {
        var result = new List<Package>();
        var run = await CommandRunner.RunAsync(
            "rustup", ["toolchain", "list"], _queryTimeoutMilliseconds,
            ProxyEnvironment(Backend.Rustup), cancellationToken).ConfigureAwait(false);
        if (!run.Ok)
            return new QueryResult(result, false);
        // Rows: "stable-x86_64-unknown-linux-gnu" or
        // "nightly-x86_64-unknown-linux-gnu (active, default)". Warnings and
        // the "no installed toolchains" message are not toolchains.
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0
                || line.Equals("no installed toolchains", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("warn:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("warning:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("error:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("help:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("info:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var parenthesis = line.IndexOf('(');
            var name = parenthesis < 0 ? line : line[..parenthesis].Trim();
            if (name.Length == 0)
                continue;
            result.Add(new Package
            {
                Name = name,
                PackageId = name,
                Origin = parenthesis < 0 ? string.Empty : line[(parenthesis + 1)..].TrimEnd(')').Trim(),
                Backend = Backend.Rustup,
                Installed = true,
            });
        }
        return new QueryResult(result, true);
    }

    private static Task<QueryResult> QueryFvmAsync(CancellationToken cancellationToken)
        => Task.Run(() => QueryFvm(cancellationToken), cancellationToken);

    private static QueryResult QueryFvm(CancellationToken cancellationToken)
    {
        var result = new List<Package>();
        // "fvm list" is slow and its output changed across releases; the
        // versions directory is the authoritative source. fvm honours
        // FVM_CACHE, with ~/.fvm/versions and ~/fvm/versions as defaults.
        var versionsDir = Environment.GetEnvironmentVariable("FVM_CACHE") ?? string.Empty;
        if (versionsDir.Length == 0 || !Directory.Exists(versionsDir))
        {
            versionsDir = string.Empty;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var candidate in new[] { ".fvm/versions", "fvm/versions" })
            {
                var path = Path.Combine(home, candidate);
                if (Directory.Exists(path))
                {
                    versionsDir = path;
                    break;
                }
            }
        }
        if (versionsDir.Length == 0)
            return new QueryResult(result, CommandRunner.HasExecutable("fvm"));

        try
        {
            // The global version is a "default" symlink next to the versions dir.
            var defaultLink = Path.Combine(versionsDir, "..", "default");
            var defaultTarget = CanonicalPath(defaultLink);
            foreach (var versionDir in Directory.EnumerateDirectories(versionsDir).OrderBy(Path.GetFileName))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var version = Path.GetFileName(versionDir);
                result.Add(new Package
                {
                    Name = version,
                    PackageId = version,
                    Version = ReadFvmVersion(versionDir, version),
                    Origin = defaultTarget is not null && CanonicalPath(versionDir) == defaultTarget
                        ? Loc.T("global")
                        : string.Empty,
                    Backend = Backend.Fvm,
                    Installed = true,
                });
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return new QueryResult(result, false);
        }
        return new QueryResult(result, true);
    }

    /// <summary>
    /// Reads the Flutter SDK version recorded inside an FVM directory. A
    /// channel directory (for example "stable") uses the SDK metadata rather
    /// than its channel name as the version.
    /// </summary>
    private static string ReadFvmVersion(string directory, string fallback)
    {
        try
        {
            var jsonPath = Path.Combine(directory, "bin", "cache", "flutter.version.json");
            if (File.Exists(jsonPath))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(jsonPath));
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in new[] { "frameworkVersion", "flutterVersion" })
                    {
                        if (document.RootElement.TryGetProperty(property, out var value)
                            && value.ValueKind == JsonValueKind.String
                            && value.GetString() is { Length: > 0 } text)
                        {
                            return text;
                        }
                    }
                }
            }
            var versionPath = Path.Combine(directory, "version");
            if (File.Exists(versionPath))
            {
                var text = File.ReadAllText(versionPath).Trim();
                if (text.Length > 0)
                    return text;
            }
        }
        catch
        {
            // Fall back to the directory name when metadata is unreadable.
        }
        return fallback;
    }

    /// <summary>Full path with symlinks resolved (the path itself may be a link or a directory).</summary>
    private static string? CanonicalPath(string path)
    {
        try
        {
            var info = new FileInfo(path);
            var target = info.LinkTarget;
            if (target is not null)
            {
                if (!Path.IsPathRooted(target))
                    target = Path.Combine(Path.GetDirectoryName(path)!, target);
                return Path.GetFullPath(target);
            }
            return Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
    }

    // --------------------------------------------------------------- updates

    public sealed record UpdateCheckResult(
        Dictionary<Backend, Dictionary<string, string>> Updates,
        IReadOnlySet<Backend> FailedBackends);

    public async Task<UpdateCheckResult> CheckUpdatesAsync(
        CancellationToken cancellationToken)
    {
        var helper = AurHelper();
        var tasks = new List<Task<(Backend Key, Dictionary<string, string>? Updates)>>();

        if (SystemBackend == Backend.Pacman && _enabled[Backend.Pacman])
            tasks.Add(Wrap(Backend.Pacman, QueryPacmanUpdatesAsync(cancellationToken)));
        if (SystemBackend == Backend.Pacman && _enabled[Backend.Aur] && helper is not null)
            tasks.Add(Wrap(Backend.Aur, AurUpdateNamesAsync(helper!, cancellationToken)));
        if (SystemBackend == Backend.Apt && _enabled[Backend.Apt])
            tasks.Add(Wrap(Backend.Apt, AptUpdateNamesAsync(cancellationToken)));
        if (_enabled[Backend.Flatpak])
            tasks.Add(Wrap(Backend.Flatpak, FlatpakUpdateNamesAsync(cancellationToken)));
        if (_enabled[Backend.Cargo])
            tasks.Add(Wrap(Backend.Cargo, CargoUpdateNamesAsync(cancellationToken)));
        if (_enabled[Backend.Mise])
            tasks.Add(Wrap(Backend.Mise, MiseUpdateNamesAsync(cancellationToken)));
        if (_enabled[Backend.Rustup])
            tasks.Add(Wrap(Backend.Rustup, RustupUpdateNamesAsync(cancellationToken)));

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var updates = new Dictionary<Backend, Dictionary<string, string>>();
        var failed = new HashSet<Backend>();
        if (SystemBackend == Backend.Pacman && _enabled[Backend.Aur] && helper is null)
            failed.Add(Backend.Aur);
        foreach (var (key, map) in results)
        {
            if (map is null)
            {
                failed.Add(key);
                continue;
            }
            if (!updates.TryGetValue(key, out var target))
                updates[key] = target = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, version) in map)
                target[name] = version;
        }
        return new UpdateCheckResult(updates, failed);

        static async Task<(Backend, Dictionary<string, string>?)> Wrap(
            Backend key, Task<Dictionary<string, string>?> task)
            => (key, await task.ConfigureAwait(false));
    }

    /// <summary>
    /// Parses "name oldver -> newver" (checkupdates / paru -Qua) or
    /// "name newver" rows into a name -> new version map.
    /// </summary>
    private static Dictionary<string, string> ParseUpdateLines(string output)
    {
        var updates = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in output.Split('\n'))
        {
            var tokens = rawLine.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
                continue;
            var name = tokens[0];
            var version = string.Empty;
            var arrow = Array.IndexOf(tokens, "->");
            if (arrow >= 0 && arrow + 1 < tokens.Length)
                version = tokens[arrow + 1];
            else if (tokens.Length >= 2)
                version = tokens[^1];
            updates[name] = version;
        }
        return updates;
    }

    private async Task<Dictionary<string, string>?> QueryPacmanUpdatesAsync(CancellationToken cancellationToken)
    {
        if (CommandRunner.HasExecutable("checkupdates"))
        {
            var run = await RunNetworkAsync("checkupdates", [], _downloadTimeoutMilliseconds, ProxyEnvironment(Backend.Pacman), cancellationToken,
                expectedExits: [new CommandRunner.ExpectedExit(2, "No updates", RequireEmptyOutput: true)])
                .ConfigureAwait(false);
            if (run.Ok || (run.ExitCode == 2 && run.Output.Length == 0))
                return ParseUpdateLines(run.Output);
            // checkupdates can also fail on a temporary sync problem; the
            // local database is still good enough for the fallback below.
        }

        // checkupdates ships in pacman-contrib and is not installed by every
        // derivative (Manjaro, CachyOS and minimal Arch images differ here).
        // "pacman -Qu" reads the local sync database without modifying it,
        // which is the safe fallback.
        var fallback = await RunNetworkAsync(
            "pacman", ["-Qu"], _downloadTimeoutMilliseconds,
            ProxyEnvironment(Backend.Pacman), cancellationToken,
            expectedExits: [new CommandRunner.ExpectedExit(1, "No updates", RequireEmptyOutput: true)])
            .ConfigureAwait(false);
        return fallback.Ok || (fallback.ExitCode == 1 && fallback.Output.Length == 0)
            ? ParseUpdateLines(fallback.Output)
            : null;
    }

    /// <summary>Configured AUR helper, falling back to whichever one is installed.</summary>
    private string? AurHelper()
    {
        if (_preferredAurHelper.Length > 0 && CommandRunner.HasExecutable(_preferredAurHelper))
            return _preferredAurHelper;
        if (CommandRunner.HasExecutable("paru"))
            return "paru";
        if (CommandRunner.HasExecutable("yay"))
            return "yay";
        return null;
    }

    private async Task<Dictionary<string, string>?> AurUpdateNamesAsync(
        string helper, CancellationToken cancellationToken)
    {
        var run = await RunNetworkAsync(helper, ["-Qua"], _downloadTimeoutMilliseconds, ProxyEnvironment(Backend.Aur), cancellationToken,
            expectedExits: [new CommandRunner.ExpectedExit(1, "No updates", RequireEmptyOutput: true)])
            .ConfigureAwait(false);
        return run.Ok || (run.ExitCode == 1 && run.Output.Length == 0)
            ? ParseUpdateLines(run.Output)
            : null;
    }

    private async Task<Dictionary<string, string>?> MiseUpdateNamesAsync(CancellationToken cancellationToken)
    {
        var updates = new Dictionary<string, string>(StringComparer.Ordinal);
        var run = await RunNetworkAsync("mise", ["outdated"], _downloadTimeoutMilliseconds, ProxyEnvironment(Backend.Mise), cancellationToken)
            .ConfigureAwait(false);
        if (!run.Ok)
            return null;
        // Rows: "tool requested current latest path" — latest is the 4th token.
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var tokens = WhitespaceRegex().Split(rawLine.Trim());
            if (tokens.Length < 2
                || tokens[0].Length == 0
                || tokens[0] is "Tool" or "mise"
                || tokens[0].StartsWith("warn", StringComparison.OrdinalIgnoreCase)
                || tokens[0].StartsWith("error", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            updates[tokens[0]] = tokens.Length >= 4 ? tokens[3] : string.Empty;
        }
        return updates;
    }

    private async Task<Dictionary<string, string>?> RustupUpdateNamesAsync(CancellationToken cancellationToken)
    {
        var updates = new Dictionary<string, string>(StringComparer.Ordinal);
        var run = await RunNetworkAsync("rustup", ["check"], _downloadTimeoutMilliseconds, ProxyEnvironment(Backend.Rustup), cancellationToken,
            expectedExits: [new CommandRunner.ExpectedExit(100, "Updates available")])
            .ConfigureAwait(false);
        if (!run.Ok && run.ExitCode != 100)
            return null;
        // "<toolchain> - up to date: …" / "<toolchain> - Update available: 1.90.0 (x) -> 1.91.0 (y)"
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var line = rawLine.Trim();
            var separator = line.IndexOf(" - ", StringComparison.Ordinal);
            if (separator < 0 || !line.Contains("update available", StringComparison.OrdinalIgnoreCase))
                continue;
            var name = line[..separator].Trim();
            if (name.Length == 0)
                continue;
            var rest = line[(separator + 3)..];
            var arrow = rest.IndexOf("->", StringComparison.Ordinal);
            var version = string.Empty;
            if (arrow >= 0)
            {
                version = rest[(arrow + 2)..].Trim();
                var space = version.IndexOf(' ');
                if (space > 0)
                    version = version[..space];
            }
            updates[name] = version;
        }
        return updates;
    }

    private async Task<Dictionary<string, string>?> FlatpakUpdateNamesAsync(
        CancellationToken cancellationToken)
    {
        var updates = new Dictionary<string, string>(StringComparer.Ordinal);
        var run = await RunNetworkAsync(
            "flatpak", ["remote-ls", "--updates", "--app", "--columns=application,version"],
            _downloadTimeoutMilliseconds, ProxyEnvironment(Backend.Flatpak), cancellationToken).ConfigureAwait(false);
        if (!run.Ok)
            return null;
        foreach (var rawLine in run.Output.Split('\n'))
        {
            var columns = rawLine.TrimEnd('\r').Split('\t');
            if (string.IsNullOrWhiteSpace(columns[0]) || columns[0].Contains(' '))
                continue;
            updates[columns[0].Trim()] = columns.Length > 1 && columns[1] != "-" ? columns[1].Trim() : string.Empty;
        }
        return updates;
    }

    private async Task<Dictionary<string, string>?> CargoUpdateNamesAsync(
        CancellationToken cancellationToken)
    {
        var updates = new Dictionary<string, string>(StringComparer.Ordinal);
        var run = await RunNetworkAsync(
            "cargo", ["install-update", "--list"], _downloadTimeoutMilliseconds,
            ProxyEnvironment(Backend.Cargo), cancellationToken).ConfigureAwait(false);
        if (!run.Ok)
            return null;
        // Rows: "name vInstalled vLatest Yes|No" — only Yes needs an update.
        foreach (var line in run.Output.Split('\n'))
        {
            var match = CargoUpdateRegex().Match(line.Trim());
            if (match.Success)
                updates[match.Groups[1].Value] = match.Groups[3].Value;
        }
        return updates;
    }

    // ------------------------------------------------------------- file list

    public sealed record BackupFileInfo(string Path, string Status);

    public sealed record PackageFilesResult(
        IReadOnlyList<string> Files,
        IReadOnlyList<BackupFileInfo> BackupFiles,
        IReadOnlyList<string> Remnants);

    /// <summary>
    /// Lists the files owned by an installed package plus its modified backup
    /// files and any .pacnew/.pacsave files left next to them.
    /// </summary>
    public async Task<PackageFilesResult> GetPackageFilesAsync(
        Package package, CancellationToken cancellationToken)
    {
        if (package.Backend == Backend.Apt)
            return await GetAptPackageFilesAsync(package, cancellationToken).ConfigureAwait(false);

        var environment = EnvironmentWith(Backend.Pacman, ("LANG", "C"), ("LC_ALL", "C"));
        var files = new List<string>();
        var query = await CommandRunner.RunAsync(
            "pacman", ["-Ql", package.EffectiveId], _queryTimeoutMilliseconds,
            environment, cancellationToken).ConfigureAwait(false);
        if (query.Ok)
        {
            foreach (var rawLine in query.Output.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                var space = line.IndexOf(' ');
                if (space > 0)
                    files.Add(line[(space + 1)..]);
            }
        }

        var backups = new List<BackupFileInfo>();
        var info = await CommandRunner.RunAsync(
            "pacman", ["-Qii", package.EffectiveId], _queryTimeoutMilliseconds,
            environment, cancellationToken).ConfigureAwait(false);
        var inBackup = false;
        foreach (var rawLine in (info.Ok ? info.Output : string.Empty).Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("Backup Files", StringComparison.OrdinalIgnoreCase))
            {
                var separator = line.IndexOf(" : ", StringComparison.Ordinal);
                if (separator >= 0)
                    AddBackup(line[(separator + 3)..].Trim());
                inBackup = true;
                continue;
            }
            if (inBackup)
            {
                if (line.Length == 0 || line.IndexOf(" : ", StringComparison.Ordinal) >= 0)
                    inBackup = false;
                else
                    AddBackup(line.Trim());
            }
        }

        void AddBackup(string text)
        {
            var marker = text.LastIndexOf(" [", StringComparison.Ordinal);
            var path = marker > 0 ? text[..marker].Trim() : text;
            var status = marker > 0 ? text[(marker + 2)..].TrimEnd(']') : string.Empty;
            if (path.Length > 0
                && !path.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                backups.Add(new BackupFileInfo(path, status));
            }
        }

        var remnants = new List<string>();
        foreach (var backup in backups)
        {
            foreach (var suffix in new[] { ".pacnew", ".pacsave" })
            {
                var candidate = backup.Path + suffix;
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

    // --------------------------------------------------------- remote search

    /// <summary>
    /// Searches the configured Flatpak remotes for installable apps. The
    /// remote catalogue is filtered locally after one remote-ls call.
    /// </summary>
    public async Task<List<Package>> SearchFlatpakAsync(
        string query, CancellationToken cancellationToken)
    {
        var results = new List<Package>();
        var text = query.Trim();
        if (text.Length == 0)
            return results;

        var run = await RunNetworkAsync(
            "flatpak",
            [
                "remote-ls", "--app",
                "--columns=application,name,version,origin,description,download-size,installed-size",
            ],
            _downloadTimeoutMilliseconds, ProxyEnvironment(Backend.Flatpak),
            cancellationToken).ConfigureAwait(false);
        if (!run.Ok)
            return results;

        foreach (var rawLine in run.Output.Split('\n'))
        {
            var columns = rawLine.TrimEnd('\r').Split('\t');
            if (columns.Length == 0 || columns[0].Length == 0)
                continue;
            var id = columns[0].Trim();
            var name = columns.Length > 1 && columns[1].Length > 0 ? columns[1].Trim() : id;
            var description = columns.Length > 4 ? columns[4].Trim() : string.Empty;
            if (!id.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !name.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !description.Contains(text, StringComparison.OrdinalIgnoreCase))
                continue;

            results.Add(new Package
            {
                PackageId = id,
                Name = name,
                Version = columns.Length > 2 ? columns[2].Trim() : string.Empty,
                Origin = columns.Length > 3 ? columns[3].Trim() : string.Empty,
                Description = description,
                DownloadSize = columns.Length > 5 ? columns[5].Trim() : string.Empty,
                Size = columns.Length > 6 ? columns[6].Trim() : string.Empty,
                Backend = Backend.Flatpak,
                Installed = false,
                RemoteSearch = true,
            });
            if (results.Count >= 100)
                break;
        }
        return results;
    }

    // ------------------------------------------------------------- operations

    public sealed record PreviewItem(
        string Action,
        string Name,
        string OldVersion,
        string NewVersion,
        string Origin,
        long DownloadBytes,
        long InstalledBytes);

    public sealed record TransactionPreview(
        bool Ok,
        string Error,
        IReadOnlyList<string> Commands,
        IReadOnlyList<PreviewItem> Items,
        string Notes);

    /// <summary>
    /// Plans an install/remove/update without executing it. Pacman and AUR
    /// transactions are resolved with --print so dependencies and sizes are
    /// visible before the user confirms.
    /// </summary>
    public async Task<TransactionPreview> PreviewTransactionAsync(
        PackageOperation operation,
        IReadOnlyList<Package> packages,
        CancellationToken cancellationToken)
    {
        var items = new List<PreviewItem>();
        var commands = new List<string>();
        var notes = string.Empty;
        var error = string.Empty;

        if (operation == PackageOperation.Update)
        {
            var pacman = packages.Where(p => p.Backend == Backend.Pacman).ToList();
            var aur = packages.Where(p => p.Backend == Backend.Aur).ToList();
            var apt = packages
                .Where(p => p.Backend == Backend.Apt && !p.Ignored)
                .ToList();
            if (pacman.Count > 0)
            {
                var arguments = new List<string> { "pacman", "-Syu", "--noconfirm" };
                arguments.AddRange(IgnoreArguments());
                commands.Add(CommandRunner.FormatCommand("sudo", arguments));
                foreach (var package in pacman)
                    items.Add(new PreviewItem(
                        Loc.T("Upgrade"), package.Name, package.Version,
                        package.NewVersion, package.Origin, 0, 0));
                notes = Loc.T("pacman upgrades the whole system (-Syu), not only the selected packages.");
            }
            if (aur.Count > 0)
            {
                var helper = AurHelper();
                if (helper is null)
                {
                    error = Loc.T("No AUR helper (paru or yay) found");
                }
                else
                {
                    var arguments = new List<string> { "-Sua", "--noconfirm" };
                    arguments.AddRange(IgnoreArguments());
                    commands.Add(CommandRunner.FormatCommand(helper, arguments));
                    foreach (var package in aur)
                        items.Add(new PreviewItem(
                            Loc.T("Upgrade"), package.Name, package.Version,
                            package.NewVersion, package.Origin, 0, 0));
                }
            }
            foreach (var package in packages.Where(p =>
                         p.Backend is not (Backend.Pacman or Backend.Aur or Backend.Mise
                             or Backend.Rustup or Backend.Apt)))
            {
                var arguments = BuildArguments(operation, package, package.EffectiveId, new OperationState());
                if (arguments is not null)
                    commands.Add(CommandRunner.FormatCommand(arguments[0], arguments.Skip(1).ToList()));
                items.Add(new PreviewItem(
                    Loc.T("Upgrade"), package.Name, package.Version,
                    package.NewVersion, package.Origin, 0, 0));
            }
            if (apt.Count > 0)
            {
                var (aptItems, aptError, aptCommand) = await PreviewAptAsync(
                    operation, apt, cancellationToken).ConfigureAwait(false);
                if (aptError.Length > 0)
                    error = aptError;
                if (aptCommand.Length > 0)
                    commands.Add(aptCommand);
                items.AddRange(aptItems);
                notes = Loc.T("APT upgrades only the selected packages (apt-get install --only-upgrade).");
            }
            if (packages.Any(p => p.Backend == Backend.Mise))
            {
                commands.Add(CommandRunner.FormatCommand("mise", ["upgrade"]));
                foreach (var package in packages.Where(p => p.Backend == Backend.Mise))
                    items.Add(new PreviewItem(
                        Loc.T("Upgrade"), package.Name, package.Version,
                        package.NewVersion, package.Origin, 0, 0));
            }
            if (packages.Any(p => p.Backend == Backend.Rustup))
            {
                commands.Add(CommandRunner.FormatCommand("rustup", ["update"]));
                foreach (var package in packages.Where(p => p.Backend == Backend.Rustup))
                    items.Add(new PreviewItem(
                        Loc.T("Upgrade"), package.Name, package.Version,
                        package.NewVersion, package.Origin, 0, 0));
            }

            return new TransactionPreview(error.Length == 0, error, commands, items, notes);
        }

        var pacmanAndAur = packages
            .Where(p => p.Backend is Backend.Pacman or Backend.Aur)
            .ToList();

        if (operation == PackageOperation.Remove && pacmanAndAur.Count > 0)
        {
            var ids = pacmanAndAur.Select(p => p.EffectiveId).Distinct().ToList();
            var environment = EnvironmentWith(Backend.Pacman, ("LANG", "C"), ("LC_ALL", "C"));
            var print = await CommandRunner.RunAsync(
                "pacman",
                ["-Rs", "--print", "--print-format", "%n|%v", .. ids],
                _queryTimeoutMilliseconds, environment, cancellationToken)
                .ConfigureAwait(false);
            if (!print.Ok)
            {
                error = print.Output.Trim();
            }
            else
            {
                foreach (var line in print.Output.Split('\n'))
                {
                    var columns = line.TrimEnd('\r').Split('|');
                    if (columns.Length < 2 || columns[0].Length == 0)
                        continue;
                    items.Add(new PreviewItem(
                        Loc.T("Remove"), columns[0], columns[1], string.Empty,
                        string.Empty, 0, 0));
                }

                var sizes = await QueryInstalledSizesAsync(
                    items.Select(item => item.Name).ToList(), cancellationToken).ConfigureAwait(false);
                items = items
                    .Select(item => item with { InstalledBytes = sizes.GetValueOrDefault(item.Name) })
                    .ToList();
                var previewArguments = new List<string>
                {
                    "pacman", "-Rns", "--noconfirm",
                };
                previewArguments.AddRange(ids);
                var pacmanArguments = PacmanSudo(previewArguments.ToArray());
                commands.Add(CommandRunner.FormatCommand(
                    pacmanArguments[0], pacmanArguments.Skip(1).ToList()));
                notes = Loc.T("The real removal uses -Rns, so unneeded dependencies and backup files are removed too.");
            }
        }
        else if (operation == PackageOperation.Install)
        {
            var pacman = packages.Where(p => p.Backend == Backend.Pacman).ToList();
            if (pacman.Count > 0)
            {
                var (previewItems, printError, command) = await PreviewPrintAsync(
                    "pacman",
                    ["-S", "--print", "--print-format", "%n|%v|%s|%r"],
                    pacman.Select(p => p.EffectiveId).Distinct().ToList(),
                    EnvironmentWith(Backend.Pacman, ("LANG", "C"), ("LC_ALL", "C")),
                    cancellationToken).ConfigureAwait(false);
                if (printError.Length > 0)
                    error = printError;
                else
                    items.AddRange(previewItems);
                if (command.Length > 0)
                    commands.Add(command);
                var sizes = await QuerySyncSizesAsync(
                    previewItems.Select(item => item.Name).ToList(), cancellationToken).ConfigureAwait(false);
                items = items
                    .Select(item => item with { InstalledBytes = sizes.GetValueOrDefault(item.Name) })
                    .ToList();
            }

            var aur = packages.Where(p => p.Backend == Backend.Aur).ToList();
            if (aur.Count > 0)
            {
                var helper = AurHelper();
                if (helper is null)
                {
                    error = Loc.T("No AUR helper (paru or yay) found");
                }
                else
                {
                    var (previewItems, printError, command) = await PreviewPrintAsync(
                        helper,
                        ["-S", "--print", "--print-format", "%n|%v|%s|%r"],
                        aur.Select(p => p.EffectiveId).Distinct().ToList(),
                        ProxyEnvironment(Backend.Aur),
                        cancellationToken).ConfigureAwait(false);
                    if (printError.Length > 0)
                    {
                        // AUR --print may fail before the PKGBUILD is inspected;
                        // fall back to the names the user selected.
                        previewItems = aur
                            .Select(p => new PreviewItem(
                                Loc.T("Install"), p.Name, p.Version, p.NewVersion,
                                p.Origin.Length > 0 ? p.Origin : "AUR", 0, 0))
                            .ToList();
                    }
                    items.AddRange(previewItems);
                    if (command.Length > 0)
                        commands.Add(command);
                    notes = Loc.T("AUR packages are built locally, so their download size is not known in advance.");
                }
            }

            var apt = packages.Where(p => p.Backend == Backend.Apt).ToList();
            if (apt.Count > 0)
            {
                var (aptItems, aptError, aptCommand) = await PreviewAptAsync(
                    PackageOperation.Install, apt, cancellationToken).ConfigureAwait(false);
                if (aptError.Length > 0)
                    error = aptError;
                else
                    items.AddRange(aptItems);
                if (aptCommand.Length > 0)
                    commands.Add(aptCommand);
            }

            foreach (var package in packages.Where(p =>
                         p.Backend is not (Backend.Pacman or Backend.Aur or Backend.Apt)))
            {
                var arguments = BuildArguments(PackageOperation.Install, package, package.EffectiveId, new OperationState());
                if (arguments is not null)
                    commands.Add(CommandRunner.FormatCommand(arguments[0], arguments.Skip(1).ToList()));
                items.Add(new PreviewItem(
                    Loc.T("Install"), package.Name, package.Version, package.NewVersion,
                    package.Origin, 0, 0));
            }
        }
        if (operation == PackageOperation.Remove)
        {
            var apt = packages.Where(p => p.Backend == Backend.Apt).ToList();
            if (apt.Count > 0)
            {
                var (aptItems, aptError, aptCommand) = await PreviewAptAsync(
                    PackageOperation.Remove, apt, cancellationToken).ConfigureAwait(false);
                if (aptError.Length > 0)
                    error = aptError;
                else
                    items.AddRange(aptItems);
                if (aptCommand.Length > 0)
                    commands.Add(aptCommand);
            }

            foreach (var package in packages.Where(p =>
                         p.Backend is not (Backend.Pacman or Backend.Aur or Backend.Apt)))
            {
                var arguments = BuildArguments(
                    PackageOperation.Remove, package, package.EffectiveId, new OperationState());
                if (arguments is not null)
                    commands.Add(CommandRunner.FormatCommand(arguments[0], arguments.Skip(1).ToList()));
                items.Add(new PreviewItem(
                    Loc.T("Remove"), package.Name, package.Version, string.Empty,
                    package.Origin, 0, 0));
            }
        }
        else if (operation is PackageOperation.Download or PackageOperation.Reinstall)
        {
            foreach (var package in packages)
            {
                var arguments = BuildArguments(
                    operation, package, package.EffectiveId, new OperationState());
                if (arguments is null)
                    continue;
                commands.Add(CommandRunner.FormatCommand(arguments[0], arguments.Skip(1).ToList()));
                items.Add(new PreviewItem(
                    operation == PackageOperation.Download ? Loc.T("Download") : Loc.T("Reinstall"),
                    package.Name, package.Version, package.NewVersion, package.Origin, 0, 0));
            }
        }

        return new TransactionPreview(error.Length == 0, error, commands, items, notes);
    }

    private async Task<(List<PreviewItem> Items, string Error, string Command)> PreviewPrintAsync(
        string executable,
        IReadOnlyList<string> printArguments,
        IReadOnlyList<string> ids,
        IReadOnlyDictionary<string, string?>? environment,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string>(printArguments);
        arguments.AddRange(ids);
        var run = executable == "pacman"
            ? await CommandRunner.RunAsync(
                executable, arguments, _queryTimeoutMilliseconds, environment, cancellationToken)
                .ConfigureAwait(false)
            : await RunNetworkAsync(
                executable, arguments, _downloadTimeoutMilliseconds, environment, cancellationToken)
                .ConfigureAwait(false);
        if (!run.Ok)
            return ([], run.Output.Trim(), string.Empty);

        var items = new List<PreviewItem>();
        foreach (var line in run.Output.Split('\n'))
        {
            var columns = line.TrimEnd('\r').Split('|');
            if (columns.Length < 2 || columns[0].Length == 0)
                continue;
            var download = columns.Length > 2 && long.TryParse(columns[2], out var bytes) ? bytes : 0;
            items.Add(new PreviewItem(
                Loc.T("Install"), columns[0], string.Empty, columns[1],
                columns.Length > 3 ? columns[3] : string.Empty, download, 0));
        }
        return (items, string.Empty, CommandRunner.FormatCommand(executable, arguments));
    }

    private async Task<Dictionary<string, long>> QueryInstalledSizesAsync(
        IReadOnlyList<string> names, CancellationToken cancellationToken)
        => await QuerySizesAsync("-Qi", names, installed: true, cancellationToken).ConfigureAwait(false);

    private async Task<Dictionary<string, long>> QuerySyncSizesAsync(
        IReadOnlyList<string> names, CancellationToken cancellationToken)
        => await QuerySizesAsync("-Si", names, installed: false, cancellationToken).ConfigureAwait(false);

    private async Task<Dictionary<string, long>> QuerySizesAsync(
        string query, IReadOnlyList<string> names, bool installed,
        CancellationToken cancellationToken)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        if (names.Count == 0)
            return sizes;
        var environment = EnvironmentWith(Backend.Pacman, ("LANG", "C"), ("LC_ALL", "C"));
        var run = await CommandRunner.RunAsync(
            "pacman", [query, .. names], _queryTimeoutMilliseconds, environment, cancellationToken)
            .ConfigureAwait(false);
        foreach (var package in ParsePackageInfo(run.Output, installed))
            sizes[package.Name] = ParseSizeBytes(package.Size);
        return sizes;
    }

    private static long ParseSizeBytes(string value)
    {
        var text = value.Trim();
        if (text.Length == 0)
            return 0;
        var space = text.IndexOf(' ');
        if (space <= 0 || !double.TryParse(
                text[..space], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var number))
            return 0;
        var unit = text[(space + 1)..].Trim().ToLowerInvariant();
        var factor = unit switch
        {
            "b" => 1L,
            "kib" => 1024L,
            "mib" => 1024L * 1024,
            "gib" => 1024L * 1024 * 1024,
            "tib" => 1024L * 1024 * 1024 * 1024,
            _ => 0L,
        };
        return factor == 0 ? 0 : (long)(number * factor);
    }

    /// <summary>
    /// Makes sure sudo can run without a terminal. Cached credentials are
    /// reused; otherwise the UI is asked for the password and
    /// <c>sudo -v</c> refreshes the ticket. The validated password is returned
    /// so AUR helpers can reuse it through their own sudo calls.
    /// </summary>
    private async Task<(bool Ok, string? Password)> EnsureSudoAsync(
        CancellationToken cancellationToken)
    {
        var cached = await CommandRunner.RunAsync(
            "sudo", ["-n", "true"], 30_000, null, cancellationToken).ConfigureAwait(false);
        if (cached.Ok)
            return (true, null);

        if (_passwordProvider is null)
            return (false, null);

        // The dialog validates in place and keeps asking until the password
        // is accepted or the user cancels.
        var password = await _passwordProvider(
            candidate => ValidateSudoPasswordAsync(candidate, cancellationToken)).ConfigureAwait(false);
        if (string.IsNullOrEmpty(password))
            return (false, null);

        var run = await CommandRunner.RunAsync(
            "sudo", ["-S", "-p", "", "-v"], 60_000, null, cancellationToken,
            standardInput: password + "\n").ConfigureAwait(false);
        if (run.Ok)
            return (true, password);

        Report(Loc.T("Authentication failed"));
        return (false, null);
    }

    private async Task<bool> ValidateSudoPasswordAsync(
        string password, CancellationToken cancellationToken)
    {
        // -k forces sudo to verify the supplied password instead of
        // succeeding from an existing ticket (which may belong to a
        // different tty/parent process).
        var run = await CommandRunner.RunAsync(
            "sudo", ["-k", "-S", "-p", "", "-v"], 60_000, null, cancellationToken,
            standardInput: password + "\n").ConfigureAwait(false);
        return run.Ok;
    }

    /// <summary>
    /// Runs a network-facing command and retries it when the failure looks
    /// like a broken or slow connection instead of a real error.
    /// </summary>
    private async Task<CommandRunner.Result> RunNetworkAsync(
        string executable,
        IEnumerable<string> arguments,
        int timeoutMilliseconds,
        IReadOnlyDictionary<string, string?>? environment,
        CancellationToken cancellationToken,
        bool operation = false,
        IReadOnlyCollection<CommandRunner.ExpectedExit>? expectedExits = null)
    {
        var argumentList = arguments as IReadOnlyList<string> ?? arguments.ToList();
        var maxRetries = Math.Clamp(_networkRetries, 0, 10);
        var run = new CommandRunner.Result(false, string.Empty, -1);

        for (var attempt = 0; attempt <= maxRetries; ++attempt)
        {
            run = await CommandRunner.RunAsync(
                executable, argumentList, timeoutMilliseconds, environment, cancellationToken,
                operation: operation, expectedExits: expectedExits).ConfigureAwait(false);

            var expected = expectedExits?.Any(exit => exit.ExitCode == run.ExitCode
                && (!exit.RequireEmptyOutput || run.Output.Length == 0)) == true;
            if (run.Ok || expected || attempt == maxRetries || cancellationToken.IsCancellationRequested)
                return run;
            if (!LooksLikeNetworkFailure(run.Output))
                return run;

            var retry = attempt + 1;
            Report(Loc.T("Network error, retrying (%1/%2)…", retry, maxRetries));
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 * retry, 10)), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return run;
            }
        }

        return run;
    }

    private static bool LooksLikeNetworkFailure(string output)
    {
        if (output.Length == 0)
            return false;

        foreach (var marker in NetworkFailureMarkers)
        {
            if (output.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly string[] NetworkFailureMarkers =
    [
        "curl: (", "curl error", "could not resolve", "couldn't resolve",
        "failed to connect", "connection timed out", "connection reset",
        "connection refused", "network is unreachable", "no route to host",
        "temporary failure in name resolution", "resolving timed out",
        "operation too slow", "transfer closed", "end of response",
        "bytes missing", "partial file", "ssl connect", "tls handshake",
        "failed to retrieve", "failed to download", "error downloading",
        "the requested url returned error: 5", "http/2 stream",
        "failed to fetch", "unable to fetch", "temporary failure resolving",
        "could not connect", "hash sum mismatch",
        "下载失败", "无法下载", "未能下载", "下载中断", "网络错误",
        "网络连接", "网络不可达", "连接超时", "连接失败", "超时",
        "响应结束", "传输中断",
    ];

    private sealed class OperationState
    {
        public bool Ok { get; set; } = true;
        public string LastError { get; set; } = string.Empty;
    }

    public async Task RunOperationAsync(
        PackageOperation operation,
        IReadOnlyList<Package> packages,
        CancellationToken cancellationToken)
    {
        var state = new OperationState();

        if (operation == PackageOperation.Remove && _parallelUninstall)
        {
            await RunRemoveAsync(packages, cancellationToken).ConfigureAwait(false);
            return;
        }

        // pacman and AUR helper operations need root. Ask for the password
        // up front instead of letting sudo fail with "no tty present".
        string? sudoPassword = null;
        if (packages.Any(package => package.Backend is Backend.Pacman or Backend.Aur or Backend.Apt))
        {
            var sudo = await EnsureSudoAsync(cancellationToken).ConfigureAwait(false);
            if (!sudo.Ok)
            {
                state.Ok = false;
                state.LastError = Loc.T("Authentication failed");
                Report(state.LastError);
                OperationFinished?.Invoke(false, state.LastError);
                return;
            }
            sudoPassword = sudo.Password;
        }

        // All privileged operations use a sudo wrapper that points at the
        // in-app askpass helper, so a password prompt cannot block on the
        // terminal (or fail when sudo has no tty). AUR helpers additionally
        // receive the wrapper through --sudo.
        var needsSudo = packages.Any(package =>
            package.Backend is Backend.Pacman or Backend.Aur or Backend.Apt);
        await using var askpass = needsSudo
            ? CreateAskpass(sudoPassword, cancellationToken)
            : null;
        var sudoPath = askpass?.SudoPath;

        // AUR builds download sources through makepkg/curl. Weak links drop
        // large transfers with "end of response ... bytes missing", which
        // curl does not retry by default; give makepkg a temporary config
        // that retries every transfer error.
        using var makepkgConf = packages.Any(package => package.Backend == Backend.Aur)
            ? MakepkgRetryConfig.Create(_networkRetries)
            : null;
        var aurEnvironment = makepkgConf is null
            ? ProxyEnvironment(Backend.Aur)
            : EnvironmentWith(Backend.Aur, ("MAKEPKG_CONF", makepkgConf.Path));

        // Pacman must never be partially updated: one full "-Syu" upgrades the
        // whole system. AUR packages get one helper pass; mise/rustup one
        // tool upgrade pass each.
        if (operation == PackageOperation.Update)
        {
            if (packages.Any(p => p.Backend == Backend.Pacman))
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    Report(Loc.T("Upgrading system (pacman -Syu)…"));
                    var arguments = new List<string> { "pacman", "-Syu", "--noconfirm" };
                    arguments.AddRange(IgnoreArguments());
                    var pacmanArguments = PacmanSudoWith(sudoPath, arguments.ToArray());
                    var run = await RunNetworkAsync(
                        pacmanArguments[0], pacmanArguments.Skip(1), _downloadTimeoutMilliseconds,
                        null, cancellationToken, operation: true)
                        .ConfigureAwait(false);
                    if (!run.Ok)
                    {
                        state.Ok = false;
                        state.LastError = Loc.T("pacman -Syu: %1", Tail(run.Output));
                        Report(Loc.T("Failed: pacman -Syu"));
                    }
                }
            }

            if (packages.Any(p => p.Backend == Backend.Aur))
            {
                var helper = AurHelper();
                if (helper is null)
                {
                    state.Ok = false;
                    state.LastError = Loc.T("No AUR helper (paru or yay) found");
                    Report(Loc.T("Failed: %1", "AUR"));
                }
                else if (!cancellationToken.IsCancellationRequested)
                {
                    Report(Loc.T("Upgrading AUR packages (%1 -Sua)…", helper));
                    var arguments = new List<string> { "-Sua", "--noconfirm" };
                    arguments.AddRange(IgnoreArguments());
                    if (helper == "paru")
                        arguments.Add("--skipreview");
                    AddSudoOverride(arguments, sudoPath);
                    var run = await RunNetworkAsync(
                        helper, arguments, _downloadTimeoutMilliseconds,
                        aurEnvironment, cancellationToken, operation: true)
                        .ConfigureAwait(false);
                    if (!run.Ok)
                    {
                        state.Ok = false;
                        state.LastError = Loc.T("%1 -Sua: %2", helper, Tail(run.Output));
                        Report(Loc.T("Failed: %1", "AUR"));
                    }
                }
            }

            if (packages.Any(p => p.Backend == Backend.Apt) && !cancellationToken.IsCancellationRequested)
            {
                // APT's per-package upgrade keeps the scope explicit and honors
                // the app's ignored set without changing system hold marks.
                var ids = packages
                    .Where(p => p.Backend == Backend.Apt && !p.Ignored)
                    .Select(p => p.EffectiveId)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (ids.Count > 0)
                {
                    Report(Loc.T("Upgrading APT packages…"));
                    var arguments = AptSudoWith(
                        sudoPath,
                        "apt-get", "install", "--only-upgrade", "-y",
                        "-o", "Dpkg::Options::=--force-confdef",
                        "-o", "Dpkg::Options::=--force-confold");
                    arguments.AddRange(ids);
                    var run = await RunNetworkAsync(
                        arguments[0], arguments.Skip(1), _downloadTimeoutMilliseconds,
                        AptEnvironment(), cancellationToken, operation: true)
                        .ConfigureAwait(false);
                    if (!run.Ok)
                    {
                        state.Ok = false;
                        state.LastError = Loc.T("APT upgrade: %1", Tail(run.Output));
                        Report(Loc.T("Failed: %1", "APT"));
                    }
                }
            }

            if (packages.Any(p => p.Backend == Backend.Mise) && !cancellationToken.IsCancellationRequested)
            {
                Report(Loc.T("Upgrading mise tools (mise upgrade)…"));
                var run = await RunNetworkAsync(
                    "mise", ["upgrade"], _downloadTimeoutMilliseconds,
                    ProxyEnvironment(Backend.Mise), cancellationToken, operation: true).ConfigureAwait(false);
                if (!run.Ok)
                {
                    state.Ok = false;
                    state.LastError = Loc.T("mise upgrade: %1", Tail(run.Output));
                    Report(Loc.T("Failed: %1", "mise"));
                }
            }

            if (packages.Any(p => p.Backend == Backend.Rustup) && !cancellationToken.IsCancellationRequested)
            {
                Report(Loc.T("Upgrading rustup toolchains (rustup update)…"));
                var run = await RunNetworkAsync(
                    "rustup", ["update"], _downloadTimeoutMilliseconds,
                    ProxyEnvironment(Backend.Rustup), cancellationToken, operation: true).ConfigureAwait(false);
                if (!run.Ok)
                {
                    state.Ok = false;
                    state.LastError = Loc.T("rustup update: %1", Tail(run.Output));
                    Report(Loc.T("Failed: %1", "rustup"));
                }
            }
        }

        foreach (var package in packages)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                state.Ok = false;
                state.LastError = Loc.T("Cancelled");
                break;
            }
            // Whole-pass upgrades above covered pacman/AUR/APT/mise/rustup; fvm
            // has no update flow (install a new version instead).
            if (operation == PackageOperation.Update
                && package.Backend is not (Backend.Flatpak or Backend.Cargo))
                continue;

            var id = package.EffectiveId;
            var arguments = BuildArguments(operation, package, id, state, sudoPath);
            if (arguments is null)
                continue;

            Report(operation switch
            {
                PackageOperation.Remove => Loc.T("Removing %1…", package.Name),
                PackageOperation.Install => Loc.T("Installing %1…", package.Name),
                PackageOperation.Download => Loc.T("Downloading %1…", package.Name),
                PackageOperation.Reinstall => Loc.T("Reinstalling %1…", package.Name),
                _ => Loc.T("Updating %1…", package.Name),
            });
            var environment = package.Backend switch
            {
                Backend.Aur => aurEnvironment,
                Backend.Apt => AptEnvironment(),
                _ => ProxyEnvironment(package.Backend),
            };
            var run = operation == PackageOperation.Remove
                ? await CommandRunner.RunAsync(
                    arguments[0], arguments.Skip(1), _downloadTimeoutMilliseconds,
                    environment, cancellationToken, operation: true).ConfigureAwait(false)
                : await RunNetworkAsync(
                    arguments[0], arguments.Skip(1), _downloadTimeoutMilliseconds,
                    environment, cancellationToken, operation: true).ConfigureAwait(false);
            if (!run.Ok)
            {
                state.Ok = false;
                state.LastError = Loc.T("%1: %2", package.Name, Tail(run.Output));
                Report(Loc.T("Failed: %1", package.Name));
                continue;
            }
            Report(Loc.T("Done: %1", package.Name));
        }

        OperationFinished?.Invoke(state.Ok, state.LastError);
    }

    /// <summary>
    /// Removes packages with one queue per backend. Queues run in parallel;
    /// the removals inside a queue are serial so pacman, Flatpak, cargo and
    /// the toolchain managers never race their own locks. pacman and AUR are
    /// deliberately merged into one queue because they both drive pacman.
    /// </summary>
    private async Task RunRemoveAsync(
        IReadOnlyList<Package> packages, CancellationToken cancellationToken)
    {
        if (packages.Count == 0)
        {
            OperationFinished?.Invoke(true, string.Empty);
            return;
        }

        var state = new OperationState();
        var needsSudo = packages.Any(package =>
            package.Backend is Backend.Pacman or Backend.Aur or Backend.Apt);
        string? sudoPassword = null;
        if (needsSudo)
        {
            var sudo = await EnsureSudoAsync(cancellationToken).ConfigureAwait(false);
            if (!sudo.Ok)
            {
                state.Ok = false;
                state.LastError = Loc.T("Authentication failed");
                Report(state.LastError);
                OperationFinished?.Invoke(false, state.LastError);
                return;
            }
            sudoPassword = sudo.Password;
        }
        await using var askpass = needsSudo
            ? CreateAskpass(sudoPassword, cancellationToken)
            : null;
        var sudoPath = askpass?.SudoPath;

        var queues = BuildRemoveQueues(packages);
        var queueStates = new OperationState[queues.Count];
        var tasks = new List<Task>(queues.Count);
        for (var index = 0; index < queues.Count; ++index)
        {
            queueStates[index] = new OperationState();
            var queue = queues[index].Packages;
            var queueState = queueStates[index];
            tasks.Add(Task.Run(
                () => DrainRemoveQueueAsync(queue, queueState, sudoPath, cancellationToken)));
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);

        foreach (var queueState in queueStates)
        {
            if (queueState.Ok)
                continue;
            state.Ok = false;
            if (queueState.LastError.Length > 0)
                state.LastError = queueState.LastError;
        }
        OperationFinished?.Invoke(state.Ok, state.LastError);
    }

    private static List<(Backend Queue, List<Package> Packages)> BuildRemoveQueues(
        IReadOnlyList<Package> packages)
        => packages
            .GroupBy(package => package.Backend == Backend.Aur
                ? Backend.Pacman
                : package.Backend)
            .Select(group => (group.Key, group.ToList()))
            .ToList();

    private async Task DrainRemoveQueueAsync(
        IReadOnlyList<Package> packages, OperationState state,
        string? sudoPath, CancellationToken cancellationToken)
    {
        if (packages.Count > 0
            && packages.All(package => package.Backend is Backend.Pacman or Backend.Aur))
        {
            await RemovePacmanBatchAsync(packages, state, sudoPath, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        foreach (var package in packages)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                state.Ok = false;
                state.LastError = Loc.T("Cancelled");
                return;
            }

            var arguments = BuildArguments(
                PackageOperation.Remove, package, package.EffectiveId, state, sudoPath);
            if (arguments is null)
                continue;

            Report(Loc.T("Removing %1…", package.Name));
            var environment = package.Backend switch
            {
                Backend.Aur => ProxyEnvironment(Backend.Aur),
                Backend.Apt => AptEnvironment(),
                _ => ProxyEnvironment(package.Backend),
            };
            try
            {
                var run = await CommandRunner.RunAsync(
                    arguments[0], arguments.Skip(1), _downloadTimeoutMilliseconds,
                    environment, cancellationToken, operation: true).ConfigureAwait(false);
                if (!run.Ok)
                {
                    state.Ok = false;
                    state.LastError = Loc.T("%1: %2", package.Name, Tail(run.Output));
                    Report(Loc.T("Failed: %1", package.Name));
                    continue;
                }
                Report(Loc.T("Done: %1", package.Name));
            }
            catch (OperationCanceledException)
            {
                state.Ok = false;
                state.LastError = Loc.T("Cancelled");
                return;
            }
            catch (Exception exception)
            {
                state.Ok = false;
                state.LastError = exception.Message;
                Report(Loc.T("Failed: %1", package.Name));
            }
        }
    }

    private async Task RemovePacmanBatchAsync(
        IReadOnlyList<Package> packages, OperationState state,
        string? sudoPath, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            state.Ok = false;
            state.LastError = Loc.T("Cancelled");
            return;
        }

        var ids = packages
            .Select(package => package.EffectiveId)
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (ids.Count == 0)
            return;

        var names = string.Join(", ", packages.Select(package => package.Name));
        foreach (var package in packages)
            Report(Loc.T("Removing %1…", package.Name));

        var removeArguments = new List<string> { "pacman", "-Rns", "--noconfirm" };
        removeArguments.AddRange(ids);
        var arguments = PacmanSudoWith(sudoPath, removeArguments.ToArray());
        try
        {
            // Remove all selected packages (and their cascade) in one pacman
            // transaction, matching the transaction preview.
            var run = await CommandRunner.RunAsync(
                arguments[0], arguments.Skip(1), _downloadTimeoutMilliseconds,
                ProxyEnvironment(Backend.Pacman), cancellationToken,
                operation: true).ConfigureAwait(false);
            if (!run.Ok)
            {
                state.Ok = false;
                state.LastError = Loc.T("%1: %2", names, Tail(run.Output));
                Report(Loc.T("Failed: %1", names));
                return;
            }
            foreach (var package in packages)
                Report(Loc.T("Done: %1", package.Name));
        }
        catch (OperationCanceledException)
        {
            state.Ok = false;
            state.LastError = Loc.T("Cancelled");
        }
        catch (Exception exception)
        {
            state.Ok = false;
            state.LastError = exception.Message;
            Report(Loc.T("Failed: %1", names));
        }
    }

    public sealed record CachedPackage(string Path, string Version, string Size);

    /// <summary>Lists cached pacman archives for one package, newest first.</summary>
    public async Task<List<CachedPackage>> GetCachedVersionsAsync(
        Package package, CancellationToken cancellationToken)
    {
        if (package.Backend == Backend.Apt)
            return await GetAptCachedVersionsAsync(package, cancellationToken)
                .ConfigureAwait(false);

        var result = new List<CachedPackage>();
        var cache = PacmanCacheDirectory();
        if (!Directory.Exists(cache))
            return result;

        try
        {
            foreach (var file in Directory.EnumerateFiles(cache))
            {
                var name = Path.GetFileName(file);
                var match = PacmanCacheFileRegex().Match(name);
                if (!match.Success
                    || !string.Equals(
                        match.Groups["name"].Value, package.Name, StringComparison.Ordinal))
                {
                    continue;
                }

                // The filename is "<name>-<pkgver>-<pkgrel>-<arch>.pkg.tar.*".
                // Keep the full pkgver-pkgrel so it can be compared with the
                // installed version and exclude matching .sig sidecars.
                var architecture = match.Groups["arch"].Value;
                if (package.Architecture.Length > 0
                    && !string.Equals(architecture, package.Architecture,
                        StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(architecture, "any", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(package.Architecture, "any",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                long size;
                try
                {
                    size = new FileInfo(file).Length;
                }
                catch
                {
                    continue;
                }
                result.Add(new CachedPackage(
                    file, match.Groups["version"].Value, HumanSize.Format(size)));
            }
        }
        catch
        {
            // A missing or unreadable cache yields no versions.
        }

        result.Sort((left, right) => VersionOrder.Compare(right.Version, left.Version));
        return result;
    }

    /// <summary>Installs a cached archive with pacman -U or apt-get.</summary>
    public async Task<CommandRunner.Result> DowngradeAsync(
        Package package, string archivePath, CancellationToken cancellationToken)
    {
        var sudo = await EnsureSudoAsync(cancellationToken).ConfigureAwait(false);
        if (!sudo.Ok)
            return new CommandRunner.Result(false, Loc.T("Authentication failed"));
        await using var askpass = CreateAskpass(sudo.Password, cancellationToken);
        var sudoPath = askpass?.SudoPath;

        Report(Loc.T("Downgrading %1…", package.Name));
        var aptArguments = AptSudoWith(
            sudoPath,
            "apt-get", "install", "-y", "--allow-downgrades",
            "-o", "Dpkg::Options::=--force-confdef",
            "-o", "Dpkg::Options::=--force-confold", archivePath);
        var pacmanArguments = PacmanSudoWith(
            sudoPath, "pacman", "-U", "--noconfirm", archivePath);
        var run = package.Backend == Backend.Apt
            ? await RunNetworkAsync(
                aptArguments[0], aptArguments.Skip(1),
                _downloadTimeoutMilliseconds, AptEnvironment(),
                cancellationToken, operation: true).ConfigureAwait(false)
            : await RunNetworkAsync(
                pacmanArguments[0], pacmanArguments.Skip(1),
                _downloadTimeoutMilliseconds, null,
                cancellationToken, operation: true).ConfigureAwait(false);
        Report(run.Ok ? Loc.T("Done: %1", package.Name) : Loc.T("Failed: %1", package.Name));
        return run;
    }

    /// <summary>Installs a local .pkg.tar.* archive or .deb package.</summary>
    public async Task<CommandRunner.Result> InstallLocalPackageAsync(
        string archivePath, CancellationToken cancellationToken)
    {
        var sudo = await EnsureSudoAsync(cancellationToken).ConfigureAwait(false);
        if (!sudo.Ok)
            return new CommandRunner.Result(false, Loc.T("Authentication failed"));
        await using var askpass = CreateAskpass(sudo.Password, cancellationToken);
        var sudoPath = askpass?.SudoPath;

        Report(Loc.T("Installing local package…"));
        var apt = archivePath.EndsWith(".deb", StringComparison.OrdinalIgnoreCase);
        var aptArguments = AptSudoWith(
            sudoPath,
            "apt-get", "install", "-y", "--allow-downgrades",
            "-o", "Dpkg::Options::=--force-confdef",
            "-o", "Dpkg::Options::=--force-confold", Path.GetFullPath(archivePath));
        var pacmanArguments = PacmanSudoWith(
            sudoPath, "pacman", "-U", "--noconfirm", archivePath);
        var run = apt
            ? await RunNetworkAsync(
                aptArguments[0], aptArguments.Skip(1),
                _downloadTimeoutMilliseconds, AptEnvironment(),
                cancellationToken, operation: true).ConfigureAwait(false)
            : await RunNetworkAsync(
                pacmanArguments[0], pacmanArguments.Skip(1),
                _downloadTimeoutMilliseconds, null,
                cancellationToken, operation: true).ConfigureAwait(false);
        Report(run.Ok ? Loc.T("Local package installed") : Loc.T("Failed: %1", archivePath));
        return run;
    }

    /// <summary>Promotes a dependency-installed package to explicitly installed.</summary>
    public Task<CommandRunner.Result> MarkExplicitAsync(
        Package package, CancellationToken cancellationToken)
        => SetInstallReasonAsync(package, makeExplicit: true, cancellationToken);

    /// <summary>Demotes an explicitly installed package to a dependency.</summary>
    public Task<CommandRunner.Result> MarkDependencyAsync(
        Package package, CancellationToken cancellationToken)
        => SetInstallReasonAsync(package, makeExplicit: false, cancellationToken);

    private async Task<CommandRunner.Result> SetInstallReasonAsync(
        Package package, bool makeExplicit, CancellationToken cancellationToken)
    {
        // pacman and APT both track an install reason; every other backend
        // does not have that concept.
        if (package.Backend is not (Backend.Pacman or Backend.Aur or Backend.Apt))
            return new CommandRunner.Result(
                false, Loc.T("This action is only available for system packages."));

        var sudo = await EnsureSudoAsync(cancellationToken).ConfigureAwait(false);
        if (!sudo.Ok)
            return new CommandRunner.Result(false, Loc.T("Authentication failed"));
        await using var askpass = CreateAskpass(sudo.Password, cancellationToken);
        var sudoPath = askpass?.SudoPath;

        Report(makeExplicit
            ? Loc.T("Marking %1 as explicitly installed…", package.Name)
            : Loc.T("Marking %1 as a dependency…", package.Name));
        var aptArguments = AptSudoWith(
            sudoPath, "apt-mark", makeExplicit ? "manual" : "auto", package.EffectiveId);
        var pacmanArguments = PacmanSudoWith(
            sudoPath, "pacman", "-D",
            makeExplicit ? "--asexplicit" : "--asdeps", package.EffectiveId);
        var run = package.Backend == Backend.Apt
            ? await CommandRunner.RunAsync(
                aptArguments[0], aptArguments.Skip(1), 300_000,
                AptEnvironment(), cancellationToken, operation: true).ConfigureAwait(false)
            : await CommandRunner.RunAsync(
                pacmanArguments[0], pacmanArguments.Skip(1), 300_000,
                null, cancellationToken, operation: true)
                .ConfigureAwait(false);
        Report(run.Ok ? Loc.T("Done: %1", package.Name) : Loc.T("Failed: %1", package.Name));
        return run;
    }

    private SudoAskpass? CreateAskpass(string? password, CancellationToken cancellationToken)
        => SudoAskpass.TryCreate(
            _passwordProvider, password,
            candidate => ValidateSudoPasswordAsync(candidate, cancellationToken));

    /// <summary>
    /// Command line for a privileged pacman call. sudo's default env_reset
    /// would drop proxy variables, so they are re-applied through env(1) just
    /// like the APT path; otherwise syncs and upgrades ignore the proxy
    /// settings in Preferences.
    /// </summary>
    private List<string> PacmanSudo(params string[] command)
        => PacmanSudoWith(null, command);

    private List<string> PacmanSudoWith(string? sudoPath, params string[] command)
    {
        var arguments = new List<string>
        {
            string.IsNullOrEmpty(sudoPath) ? "sudo" : sudoPath,
        };
        var assignments = new List<string>();
        if (ProxyEnvironment(Backend.Pacman) is { } environment)
        {
            foreach (var (key, value) in environment)
            {
                if (value is not null)
                    assignments.Add($"{key}={value}");
            }
        }
        if (assignments.Count > 0)
        {
            arguments.Add("env");
            arguments.AddRange(assignments);
        }
        arguments.AddRange(command);
        return arguments;
    }

    /// <summary>
    /// Points paru/yay at the askpass wrapper. Both helpers accept
    /// <c>--sudo &lt;file&gt;</c> and use it for every internal sudo call.
    /// </summary>
    private static void AddSudoOverride(List<string> arguments, string? sudoPath)
    {
        if (string.IsNullOrEmpty(sudoPath))
            return;
        arguments.Add("--sudo");
        arguments.Add(sudoPath);
    }

    private List<string>? BuildArguments(
        PackageOperation operation, Package package, string id, OperationState state,
        string? sudoPath = null)
    {
        switch (package.Backend)
        {
            case Backend.AppImage:
                // AppImages appear in snapshots but are not installed or
                // removed by the package backends.
                state.Ok = false;
                state.LastError = Loc.T("AppImages are managed from the AppImage section.");
                return null;

            case Backend.Aur:
                if (operation == PackageOperation.Remove)
                    return PacmanSudoWith(sudoPath, "pacman", "-Rns", "--noconfirm", id);
                var helper = AurHelper();
                if (helper is null)
                {
                    state.Ok = false;
                    state.LastError = Loc.T("No AUR helper (paru or yay) found");
                    return null;
                }
                var aur = new List<string> { helper, "-S", "--noconfirm" };
                if (operation == PackageOperation.Download)
                    aur.Add("--downloadonly");
                if (helper == "paru")
                    aur.Add("--skipreview");
                AddSudoOverride(aur, sudoPath);
                aur.Add(id);
                return aur;

            case Backend.Pacman:
                return operation switch
                {
                    PackageOperation.Remove =>
                        PacmanSudoWith(sudoPath, "pacman", "-Rns", "--noconfirm", id),
                    PackageOperation.Download =>
                        PacmanSudoWith(sudoPath, "pacman", "-Sw", "--noconfirm", id),
                    _ => PacmanSudoWith(sudoPath, "pacman", "-S", "--noconfirm", id),
                };

            case Backend.Apt:
                return operation switch
                {
                    PackageOperation.Remove =>
                        AptSudoWith(
                            sudoPath,
                            "apt-get", "remove", "-y",
                            "-o", "Dpkg::Options::=--force-confdef",
                            "-o", "Dpkg::Options::=--force-confold", id),
                    PackageOperation.Download =>
                        AptSudoWith(
                            sudoPath,
                            "apt-get", "install", "--download-only", "-y",
                            "-o", "Dpkg::Options::=--force-confdef",
                            "-o", "Dpkg::Options::=--force-confold", id),
                    PackageOperation.Reinstall =>
                        AptSudoWith(
                            sudoPath,
                            "apt-get", "install", "--reinstall", "-y",
                            "-o", "Dpkg::Options::=--force-confdef",
                            "-o", "Dpkg::Options::=--force-confold", id),
                    PackageOperation.Update =>
                        AptSudoWith(
                            sudoPath,
                            "apt-get", "install", "--only-upgrade", "-y",
                            "-o", "Dpkg::Options::=--force-confdef",
                            "-o", "Dpkg::Options::=--force-confold", id),
                    _ =>
                        AptSudoWith(
                            sudoPath,
                            "apt-get", "install", "-y",
                            "-o", "Dpkg::Options::=--force-confdef",
                            "-o", "Dpkg::Options::=--force-confold", id),
                };

            case Backend.Flatpak:
                return operation switch
                {
                    PackageOperation.Remove => ["flatpak", "uninstall", "-y", id],
                    PackageOperation.Download => UnsupportedDownload(state),
                    PackageOperation.Install when package.Origin.Length > 0 =>
                        ["flatpak", "install", "-y", package.Origin, id],
                    PackageOperation.Install => ["flatpak", "install", "-y", id],
                    PackageOperation.Reinstall when package.Origin.Length > 0 =>
                        ["flatpak", "install", "-y", "--reinstall", package.Origin, id],
                    PackageOperation.Reinstall =>
                        ["flatpak", "install", "-y", "--reinstall", id],
                    _ => ["flatpak", "update", "-y", id],
                };

            case Backend.Mise:
                return operation switch
                {
                    PackageOperation.Remove => ["mise", "uninstall", id],
                    PackageOperation.Download => UnsupportedDownload(state),
                    _ => ["mise", "install", id],
                };

            case Backend.Rustup:
                return operation switch
                {
                    PackageOperation.Remove => ["rustup", "toolchain", "uninstall", id],
                    PackageOperation.Download => UnsupportedDownload(state),
                    _ => ["rustup", "toolchain", "install", id],
                };

            case Backend.Fvm:
                return operation switch
                {
                    PackageOperation.Remove => ["fvm", "remove", id],
                    PackageOperation.Download => UnsupportedDownload(state),
                    _ => ["fvm", "install", id],
                };

            default:
                if (operation == PackageOperation.Remove)
                    return ["cargo", "uninstall", id];
                if (operation == PackageOperation.Download)
                    return UnsupportedDownload(state);
                return BuildCargoInstallArguments(package, id, operation);
        }
    }

    /// <summary>
    /// Restores a crate from its recorded source instead of always using
    /// crates.io. Git URLs may carry branch/tag/rev in their query string.
    /// </summary>
    private static List<string> BuildCargoInstallArguments(
        Package package, string id, PackageOperation operation)
    {
        var arguments = new List<string> { "cargo", "install" };
        if (operation is PackageOperation.Reinstall or PackageOperation.Update)
            arguments.Add("--force");

        var source = package.Source;
        if (source.StartsWith("git+", StringComparison.Ordinal))
        {
            var rest = source["git+".Length..];
            var hash = rest.LastIndexOf('#');
            if (hash >= 0)
                rest = rest[..hash];
            var queryIndex = rest.IndexOf('?');
            var url = queryIndex >= 0 ? rest[..queryIndex] : rest;
            if (url.Length > 0)
            {
                arguments.Add("--git");
                arguments.Add(url);
            }
            if (queryIndex >= 0)
            {
                foreach (var pair in rest[(queryIndex + 1)..].Split(
                             '&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var equals = pair.IndexOf('=');
                    var key = equals >= 0 ? pair[..equals] : pair;
                    var value = equals >= 0 ? pair[(equals + 1)..] : string.Empty;
                    if (value.Length == 0)
                        continue;
                    value = Uri.UnescapeDataString(value);
                    switch (key)
                    {
                        case "branch":
                            arguments.Add("--branch");
                            arguments.Add(value);
                            break;
                        case "tag":
                            arguments.Add("--tag");
                            arguments.Add(value);
                            break;
                        case "rev":
                            arguments.Add("--rev");
                            arguments.Add(value);
                            break;
                    }
                }
            }
            arguments.Add(id);
            return arguments;
        }
        if (source.StartsWith("path+", StringComparison.Ordinal))
        {
            var path = source["path+".Length..];
            try
            {
                if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                    path = new Uri(path).LocalPath;
            }
            catch
            {
                // Keep the recorded path if it is not a valid file URI.
            }
            if (path.Length > 0)
            {
                arguments.Add("--path");
                arguments.Add(path);
                arguments.Add(id);
                return arguments;
            }
        }
        arguments.Add(id);
        return arguments;
    }

    private static List<string>? UnsupportedDownload(OperationState state)
    {
        state.Ok = false;
        state.LastError = Loc.T("Download only is not supported for this backend");
        return null;
    }

    private static string Tail(string output)
        => output.Length <= 400 ? output : output[^400..];

    /// <summary>pacman uses the literal "None" for an empty list field.</summary>
    private static string CleanList(string value)
        => value == "None" ? string.Empty : value;

    [GeneratedRegex(
        @"^(?<name>.+)-(?<version>[^-]+-[^-]+)-(?<arch>[^-]+)\.pkg\.tar(?:\.[A-Za-z0-9]+)?$")]
    private static partial Regex PacmanCacheFileRegex();

    [GeneratedRegex(
        @"^\s*""([a-zA-Z0-9_.+-]+) ([^\s""]+) \(([^)]*)\)""\s*=\s*\[(.*?)\]",
        RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex CargoEntryRegex();

    [GeneratedRegex(@"^([a-zA-Z0-9_.-]+)\s+v(\S+)\s+v(\S+)\s+Yes\b")]
    private static partial Regex CargoUpdateRegex();

    [GeneratedRegex(@"^([a-zA-Z0-9_.+-]+)\s+v([^\s:]+)")]
    private static partial Regex CargoInstalledRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^[ \t]*([A-Za-z][A-Za-z ]*?):[ \t]+(.+?)[ \t]*$")]
    private static partial Regex FlatpakInfoLineRegex();
}
