using System.Text;

namespace QuickPackage.Core;

// Flatpak's static sandbox is the merge of the application metadata, the
// global user override file and the per-application override file. Entries
// with a leading "!" remove a grant from a lower layer. Flatpak applies the
// merged result when the application starts; dynamic portal permissions are
// stored separately in the xdg-desktop-portal permission store.

/// <summary>Where the effective value of a permission comes from.</summary>
public enum FlatpakPermissionSource
{
    App,
    System,
    Global,
    User,
}

/// <summary>One toggleable Flatpak permission option.</summary>
public sealed record FlatpakPermissionOption(string Name, string LabelKey);

/// <summary>The permission names understood by the Flatpak sandbox.</summary>
public static class FlatpakPermissionCatalog
{
    public static readonly FlatpakPermissionOption[] Shared =
    [
        new("network", "Network"),
        new("ipc", "Inter-process communications"),
    ];

    public static readonly FlatpakPermissionOption[] Sockets =
    [
        new("x11", "X11 windowing system"),
        new("wayland", "Wayland windowing system"),
        new("fallback-x11", "Fallback to X11 windowing system"),
        new("pulseaudio", "PulseAudio sound server"),
        new("session-bus", "D-Bus session bus"),
        new("system-bus", "D-Bus system bus"),
        new("ssh-auth", "Secure Shell agent"),
        new("pcsc", "Smart cards"),
        new("cups", "Printing system"),
        new("gpg-agent", "GPG agent"),
        new("inherit-wayland-socket", "Inherit Wayland socket"),
    ];

    public static readonly FlatpakPermissionOption[] Devices =
    [
        new("dri", "GPU acceleration"),
        new("input", "Input devices"),
        new("usb", "USB devices"),
        new("kvm", "Virtualization"),
        new("shm", "Shared memory"),
        new("all", "All devices"),
    ];

    public static readonly FlatpakPermissionOption[] Features =
    [
        new("devel", "Development syscalls"),
        new("multiarch", "Programs from other architectures"),
        new("bluetooth", "Bluetooth"),
        new("canbus", "Controller Area Network bus"),
        new("per-app-dev-shm", "Application shared memory"),
    ];
}

/// <summary>
/// Minimal key-file reader/writer used by Flatpak metadata and override files.
/// Unknown groups and keys are preserved so a user override file is never
/// damaged by a permission edit.
/// </summary>
public sealed class FlatpakIniFile
{
    private readonly List<string> _groupOrder = [];
    private readonly Dictionary<string, List<(string Key, string Value)>> _groups =
        new(StringComparer.Ordinal);

    public static FlatpakIniFile Parse(string text)
    {
        var file = new FlatpakIniFile();
        List<(string Key, string Value)>? entries = null;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                var group = trimmed[1..^1].Trim();
                if (!file._groups.TryGetValue(group, out entries))
                {
                    entries = [];
                    file._groups[group] = entries;
                    file._groupOrder.Add(group);
                }
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0 || entries is null)
                continue;
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            entries.RemoveAll(entry => entry.Key == key);
            entries.Add((key, value));
        }
        return file;
    }

    public bool IsEmpty => _groups.Count == 0;

    public string? Get(string group, string key)
    {
        if (!_groups.TryGetValue(group, out var entries))
            return null;
        foreach (var (entryKey, value) in entries)
        {
            if (entryKey == key)
                return value;
        }
        return null;
    }

    public IReadOnlyList<string> GetKeys(string group)
        => _groups.TryGetValue(group, out var entries)
            ? entries.Select(entry => entry.Key).ToList()
            : [];

    public void Set(string group, string key, string value)
    {
        if (!_groups.TryGetValue(group, out var entries))
        {
            entries = [];
            _groups[group] = entries;
            _groupOrder.Add(group);
        }
        entries.RemoveAll(entry => entry.Key == key);
        entries.Add((key, value));
    }

    public void Remove(string group, string key)
    {
        if (!_groups.TryGetValue(group, out var entries))
            return;
        entries.RemoveAll(entry => entry.Key == key);
        if (entries.Count == 0)
            RemoveGroup(group);
    }

    public void RemoveGroup(string group)
    {
        if (!_groups.Remove(group))
            return;
        _groupOrder.Remove(group);
    }

    /// <summary>Copies every group and key from another file into this one.</summary>
    public void Merge(FlatpakIniFile other)
    {
        foreach (var group in other._groupOrder)
        {
            if (!other._groups.TryGetValue(group, out var entries))
                continue;
            foreach (var (key, value) in entries)
                Set(group, key, value);
        }
    }

    public string Serialize()
    {
        var builder = new StringBuilder();
        foreach (var group in _groupOrder)
        {
            if (!_groups.TryGetValue(group, out var entries) || entries.Count == 0)
                continue;
            if (builder.Length > 0)
                builder.Append('\n');
            builder.Append('[').Append(group).Append("]\n");
            foreach (var (key, value) in entries)
                builder.Append(key).Append('=').Append(value).Append('\n');
        }
        return builder.ToString();
    }
}

/// <summary>A parsed Flatpak permission layer (metadata or one override file).</summary>
public sealed class FlatpakPermissionLayer
{
    public List<string> Shared { get; } = [];
    public List<string> Sockets { get; } = [];
    public List<string> Devices { get; } = [];
    public List<string> Features { get; } = [];
    public List<string> Filesystems { get; } = [];
    public List<string> Persistent { get; } = [];
    public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);
    public List<string> UnsetEnvironment { get; } = [];
    public Dictionary<string, string> SessionBus { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> SystemBus { get; } = new(StringComparer.Ordinal);
    public List<string> UsbAllowed { get; } = [];
    public List<string> UsbBlocked { get; } = [];

    public static FlatpakPermissionLayer Parse(FlatpakIniFile file)
    {
        var layer = new FlatpakPermissionLayer();
        layer.Shared.AddRange(SplitTokens(file.Get("Context", "shared")));
        layer.Sockets.AddRange(SplitTokens(file.Get("Context", "sockets")));
        layer.Devices.AddRange(SplitTokens(file.Get("Context", "devices")));
        layer.Features.AddRange(SplitTokens(file.Get("Context", "features")));
        layer.Filesystems.AddRange(SplitTokens(file.Get("Context", "filesystems")));
        layer.Persistent.AddRange(SplitTokens(file.Get("Context", "persistent")));
        layer.UnsetEnvironment.AddRange(SplitTokens(file.Get("Context", "unset-environment")));
        ReadDictionary(file, "Environment", layer.Environment);
        ReadDictionary(file, "Session Bus Policy", layer.SessionBus);
        ReadDictionary(file, "System Bus Policy", layer.SystemBus);
        layer.UsbAllowed.AddRange(SplitTokens(file.Get("USB Devices", "enumerable-devices")));
        layer.UsbBlocked.AddRange(SplitTokens(file.Get("USB Devices", "hidden-devices")));
        return layer;
    }

    /// <summary>The semicolon-separated values for a Context key.</summary>
    public IEnumerable<string> Tokens(string key) => key switch
    {
        "shared" => Shared,
        "sockets" => Sockets,
        "devices" => Devices,
        "features" => Features,
        "filesystems" => Filesystems,
        "persistent" => Persistent,
        "unset-environment" => UnsetEnvironment,
        _ => [],
    };

    public static IEnumerable<string> SplitTokens(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void ReadDictionary(
        FlatpakIniFile file, string group, Dictionary<string, string> target)
    {
        foreach (var key in file.GetKeys(group))
            target[key] = file.Get(group, key) ?? string.Empty;
    }
}

/// <summary>Metadata, global overrides and user overrides for one application.</summary>
public sealed class FlatpakPermissionSnapshot
{
    public string AppId { get; init; } = string.Empty;
    public string Installation { get; init; } = string.Empty;
    public FlatpakPermissionLayer Original { get; init; } = new();
    public FlatpakPermissionLayer SystemGlobal { get; init; } = new();
    public FlatpakPermissionLayer SystemApp { get; init; } = new();
    public FlatpakPermissionLayer Global { get; init; } = new();
    public FlatpakPermissionLayer User { get; init; } = new();
    public FlatpakIniFile UserFile { get; init; } = new();
    public bool HasUserOverrides { get; init; }
}

/// <summary>Portal (dynamic) permission state shown in the permissions window.</summary>
public enum FlatpakPortalState
{
    Unset,
    Allowed,
    Denied,
}

public sealed record FlatpakPortalDefinition(
    string Table, string Id, string LabelKey, string DescriptionKey, string Allowed, string Denied);

/// <summary>Reads, edits and writes Flatpak permissions.</summary>
public sealed class FlatpakPermissionManager
{
    public static readonly FlatpakPortalDefinition[] Portals =
    [
        new("background", "background", "Background", "Can run in the background", "yes", "no"),
        new("notifications", "notification", "Notifications", "Can send notifications", "yes", "no"),
        new("devices", "microphone", "Microphone", "Can listen to your microphone", "yes", "no"),
        new("devices", "speakers", "Speakers", "Can play sounds to your speakers", "yes", "no"),
        new("devices", "camera", "Camera", "Can record videos with your camera", "yes", "no"),
    ];

    public static string UserDataDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable("FLATPAK_USER_DIR");
            if (!string.IsNullOrWhiteSpace(overridden))
                return overridden;
            var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrWhiteSpace(dataHome))
            {
                dataHome = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".local", "share");
            }
            return Path.Combine(dataHome, "flatpak");
        }
    }

    public static string OverridesDirectory
        => Path.Combine(UserDataDirectory, "overrides");

    public static string GlobalOverrideFile
        => Path.Combine(OverridesDirectory, "global");

    public static string OverrideFile(string appId)
        => Path.Combine(OverridesDirectory, appId);

    public async Task<FlatpakPermissionSnapshot?> LoadAsync(
        string appId, string installation, CancellationToken cancellationToken)
    {
        var metadata = await CommandRunner.RunAsync(
            "flatpak", InfoArguments(appId, installation, metadata: true),
            timeoutMilliseconds: 30_000, extraEnvironment: null,
            cancellationToken).ConfigureAwait(false);
        if (!metadata.Ok)
            return null;

        var systemGlobalFile = new FlatpakIniFile();
        var systemGlobal = await CommandRunner.RunAsync(
            "flatpak", SystemOverrideArguments(installation, appId: null), 30_000, null,
            cancellationToken).ConfigureAwait(false);
        if (systemGlobal.Ok)
            systemGlobalFile.Merge(FlatpakIniFile.Parse(systemGlobal.Output));
        var systemAppFile = new FlatpakIniFile();
        var systemApp = await CommandRunner.RunAsync(
            "flatpak", SystemOverrideArguments(installation, appId), 30_000, null,
            cancellationToken).ConfigureAwait(false);
        if (systemApp.Ok)
            systemAppFile.Merge(FlatpakIniFile.Parse(systemApp.Output));

        FlatpakIniFile? globalFile = null;
        if (File.Exists(GlobalOverrideFile))
            globalFile = FlatpakIniFile.Parse(await File.ReadAllTextAsync(
                GlobalOverrideFile, cancellationToken).ConfigureAwait(false));

        var userFile = new FlatpakIniFile();
        var userPath = OverrideFile(appId);
        var hasUserOverrides = File.Exists(userPath);
        if (hasUserOverrides)
        {
            userFile = FlatpakIniFile.Parse(await File.ReadAllTextAsync(
                userPath, cancellationToken).ConfigureAwait(false));
        }

        return new FlatpakPermissionSnapshot
        {
            AppId = appId,
            Installation = installation,
            Original = FlatpakPermissionLayer.Parse(FlatpakIniFile.Parse(metadata.Output)),
            SystemGlobal = FlatpakPermissionLayer.Parse(systemGlobalFile),
            SystemApp = FlatpakPermissionLayer.Parse(systemAppFile),
            Global = globalFile is null
                ? new FlatpakPermissionLayer()
                : FlatpakPermissionLayer.Parse(globalFile),
            User = FlatpakPermissionLayer.Parse(userFile),
            UserFile = userFile,
            HasUserOverrides = hasUserOverrides,
        };
    }

    public async Task SaveAsync(
        FlatpakPermissionSnapshot snapshot, CancellationToken cancellationToken)
    {
        var text = snapshot.UserFile.Serialize();
        if (text.Length == 0)
        {
            var existing = OverrideFile(snapshot.AppId);
            if (File.Exists(existing))
                File.Delete(existing);
            return;
        }

        Directory.CreateDirectory(OverridesDirectory);
        var path = OverrideFile(snapshot.AppId);
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, text, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    public void Reset(string appId)
    {
        var path = OverrideFile(appId);
        if (File.Exists(path))
            File.Delete(path);
    }

    public async Task<IReadOnlyDictionary<FlatpakPortalDefinition, FlatpakPortalState>>
        LoadPortalsAsync(string appId, CancellationToken cancellationToken)
    {
        var states = Portals.ToDictionary(portal => portal, _ => FlatpakPortalState.Unset);
        var run = await CommandRunner.RunAsync(
            "flatpak", ["permission-show", appId], 30_000, null,
            cancellationToken).ConfigureAwait(false);
        if (!run.Ok)
            return states;

        foreach (var rawLine in run.Output.Split('\n'))
        {
            var columns = rawLine.TrimEnd('\r').Split('\t');
            if (columns.Length < 4)
                continue;
            var table = columns[0].Trim();
            var id = columns[1].Trim();
            var permission = columns[3].Trim();
            var portal = Portals.FirstOrDefault(candidate =>
                candidate.Table == table && candidate.Id == id);
            if (portal is null)
                continue;
            states[portal] = permission.StartsWith(portal.Allowed, StringComparison.Ordinal)
                ? FlatpakPortalState.Allowed
                : permission.StartsWith(portal.Denied, StringComparison.Ordinal)
                    ? FlatpakPortalState.Denied
                    : FlatpakPortalState.Unset;
        }
        return states;
    }

    public async Task SetPortalAsync(
        string appId, FlatpakPortalDefinition portal, bool allowed,
        CancellationToken cancellationToken)
    {
        var run = await CommandRunner.RunAsync(
            "flatpak",
            [
                "permission-set", portal.Table, portal.Id, appId,
                allowed ? portal.Allowed : portal.Denied,
            ],
            30_000, null, cancellationToken).ConfigureAwait(false);
        if (!run.Ok)
            throw new InvalidOperationException(run.Output.Trim());
    }

    public async Task RemovePortalAsync(
        string appId, FlatpakPortalDefinition portal, CancellationToken cancellationToken)
    {
        var run = await CommandRunner.RunAsync(
            "flatpak", ["permission-remove", portal.Table, portal.Id, appId],
            30_000, null, cancellationToken).ConfigureAwait(false);
        if (!run.Ok && !IsMissingPortalEntry(run.Output))
            throw new InvalidOperationException(run.Output.Trim());
    }

    public async Task ResetPortalsAsync(string appId, CancellationToken cancellationToken)
    {
        foreach (var portal in Portals)
        {
            await CommandRunner.RunAsync(
                "flatpak", ["permission-remove", portal.Table, portal.Id, appId],
                30_000, null, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsMissingPortalEntry(string output)
        => output.Contains("No entry", StringComparison.OrdinalIgnoreCase)
            || output.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || output.Contains("does not exist", StringComparison.OrdinalIgnoreCase);

    private static List<string> InfoArguments(
        string appId, string installation, bool metadata)
    {
        var arguments = new List<string> { "info" };
        if (metadata)
            arguments.Add("--show-metadata");
        AddInstallation(arguments, installation);
        arguments.Add(appId);
        return arguments;
    }

    private static List<string> SystemOverrideArguments(string installation, string? appId)
    {
        var arguments = new List<string> { "override" };
        if (installation.Length > 0
            && !installation.Equals("system", StringComparison.OrdinalIgnoreCase)
            && !installation.Equals("user", StringComparison.OrdinalIgnoreCase))
        {
            arguments.Add("--installation=" + installation);
        }
        else
        {
            arguments.Add("--system");
        }
        arguments.Add("--show");
        if (appId is not null)
            arguments.Add(appId);
        return arguments;
    }

    private static void AddInstallation(List<string> arguments, string installation)
    {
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
    }
}

/// <summary>
/// Applies edits as a user override layer while keeping the application's
/// original metadata and global overrides intact.
/// </summary>
public sealed class FlatpakPermissionEditor
{
    private readonly FlatpakPermissionSnapshot _snapshot;

    public FlatpakPermissionEditor(FlatpakPermissionSnapshot snapshot) => _snapshot = snapshot;

    public FlatpakPermissionSnapshot Snapshot => _snapshot;

    public bool GetValue(string key, string option)
        => Resolve(option, _snapshot.Original.Tokens(key), _snapshot.SystemGlobal.Tokens(key),
            _snapshot.SystemApp.Tokens(key), _snapshot.Global.Tokens(key),
            _snapshot.User.Tokens(key));

    public bool GetBaseValue(string key, string option)
        => Resolve(option, _snapshot.Original.Tokens(key), _snapshot.SystemGlobal.Tokens(key),
            _snapshot.SystemApp.Tokens(key), _snapshot.Global.Tokens(key));

    public FlatpakPermissionSource GetSource(string key, string option)
    {
        if (HasToken(_snapshot.User.Tokens(key), option))
            return FlatpakPermissionSource.User;
        if (HasToken(_snapshot.Global.Tokens(key), option))
            return FlatpakPermissionSource.Global;
        if (HasToken(_snapshot.SystemApp.Tokens(key), option)
            || HasToken(_snapshot.SystemGlobal.Tokens(key), option))
        {
            return FlatpakPermissionSource.System;
        }
        return FlatpakPermissionSource.App;
    }

    public void SetValue(string key, string option, bool value)
    {
        var tokens = _snapshot.User.Tokens(key).ToList();
        RemoveTokens(tokens, option);
        if (value != GetBaseValue(key, option))
            tokens.Add(value ? option : "!" + option);
        SetTokens(key, tokens);
    }

    public IReadOnlyList<string> GetFilesystems()
        => ApplyFilesystemLayers(
            _snapshot.Original.Filesystems, _snapshot.SystemGlobal.Filesystems,
            _snapshot.SystemApp.Filesystems, _snapshot.Global.Filesystems,
            _snapshot.User.Filesystems);

    public void SetFilesystems(IEnumerable<string> entries)
    {
        var desired = ParseFilesystemEntries(entries);
        var resets = _snapshot.User.Tokens("filesystems")
            .Where(token => token.EndsWith(":reset", StringComparison.Ordinal))
            .ToList();
        var baseEntries = resets.Count > 0
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : ParseFilesystemEntries(ApplyFilesystemLayers(
                _snapshot.Original.Filesystems, _snapshot.SystemGlobal.Filesystems,
                _snapshot.SystemApp.Filesystems, _snapshot.Global.Filesystems));
        var tokens = new List<string>(resets);
        var touchedPaths = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (path, mode) in desired)
        {
            if (baseEntries.TryGetValue(path, out var baseMode) && baseMode == mode)
                continue;
            touchedPaths.Add(path);
            if (baseEntries.ContainsKey(path))
                tokens.Add("!" + path);
            tokens.Add(FormatFilesystem(path, mode));
        }
        foreach (var path in baseEntries.Keys)
        {
            if (!desired.ContainsKey(path))
            {
                touchedPaths.Add(path);
                tokens.Add("!" + path);
            }
        }

        PreserveConditionalTokens("filesystems", tokens, touchedPaths);
        SetTokens("filesystems", tokens);
    }

    public IReadOnlyList<string> GetInheritedPersistent()
        => _snapshot.Original.Persistent
            .Concat(_snapshot.SystemGlobal.Persistent)
            .Concat(_snapshot.SystemApp.Persistent)
            .Concat(_snapshot.Global.Persistent)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public IReadOnlyList<string> GetUserPersistent()
        => _snapshot.User.Persistent.ToList();

    public void SetUserPersistent(IEnumerable<string> entries)
    {
        var inherited = GetInheritedPersistent().ToHashSet(StringComparer.Ordinal);
        var tokens = entries
            .Select(entry => entry.Trim())
            .Where(entry => entry.Length > 0 && !inherited.Contains(entry))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        SetTokens("persistent", tokens);
    }

    public IReadOnlyList<string> GetEnvironment()
    {
        var environment = new Dictionary<string, string>(
            _snapshot.Original.Environment, StringComparer.Ordinal);
        RemoveEnvironment(environment, _snapshot.Original.UnsetEnvironment);
        foreach (var (key, value) in _snapshot.SystemGlobal.Environment)
            environment[key] = value;
        RemoveEnvironment(environment, _snapshot.SystemGlobal.UnsetEnvironment);
        foreach (var (key, value) in _snapshot.SystemApp.Environment)
            environment[key] = value;
        RemoveEnvironment(environment, _snapshot.SystemApp.UnsetEnvironment);
        foreach (var (key, value) in _snapshot.Global.Environment)
            environment[key] = value;
        RemoveEnvironment(environment, _snapshot.Global.UnsetEnvironment);
        foreach (var (key, value) in _snapshot.User.Environment)
            environment[key] = value;
        RemoveEnvironment(environment, _snapshot.User.UnsetEnvironment);
        return environment
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key + "=" + pair.Value)
            .ToList();
    }

    public void SetEnvironment(IEnumerable<string> entries)
    {
        var desired = ParseEnvironment(entries);
        var baseEnvironment = new Dictionary<string, string>(
            _snapshot.Original.Environment, StringComparer.Ordinal);
        RemoveEnvironment(baseEnvironment, _snapshot.Original.UnsetEnvironment);
        foreach (var (key, value) in _snapshot.SystemGlobal.Environment)
            baseEnvironment[key] = value;
        RemoveEnvironment(baseEnvironment, _snapshot.SystemGlobal.UnsetEnvironment);
        foreach (var (key, value) in _snapshot.SystemApp.Environment)
            baseEnvironment[key] = value;
        RemoveEnvironment(baseEnvironment, _snapshot.SystemApp.UnsetEnvironment);
        foreach (var (key, value) in _snapshot.Global.Environment)
            baseEnvironment[key] = value;
        RemoveEnvironment(baseEnvironment, _snapshot.Global.UnsetEnvironment);

        var unset = new List<string>();
        foreach (var key in baseEnvironment.Keys)
        {
            if (!desired.ContainsKey(key))
                unset.Add(key);
        }

        foreach (var key in _snapshot.UserFile.GetKeys("Environment"))
            _snapshot.UserFile.Remove("Environment", key);
        foreach (var (key, value) in desired)
        {
            if (baseEnvironment.TryGetValue(key, out var baseValue) && baseValue == value)
                continue;
            _snapshot.UserFile.Set("Environment", key, value);
        }

        if (unset.Count == 0)
            _snapshot.UserFile.Remove("Context", "unset-environment");
        else
            _snapshot.UserFile.Set("Context", "unset-environment", string.Join(';', unset) + ";");
        RefreshUserLayer();
    }

    public (IReadOnlyList<string> Talk, IReadOnlyList<string> Own) GetBus(string bus)
    {
        var policy = MergeBus(bus);
        var talk = policy
            .Where(pair => pair.Value == "talk")
            .Select(pair => pair.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var own = policy
            .Where(pair => pair.Value == "own")
            .Select(pair => pair.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        return (talk, own);
    }

    public void SetBus(string bus, IEnumerable<string> talk, IEnumerable<string> own)
    {
        var desired = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in talk.Select(NormalizeBusName).Where(name => name.Length > 0))
            desired[name] = "talk";
        foreach (var name in own.Select(NormalizeBusName).Where(name => name.Length > 0))
            desired[name] = "own";

        var basePolicy = MergeBus(bus, includeUser: false);
        var userPolicy = _snapshot.User.SessionBus;
        if (bus == "System Bus Policy")
            userPolicy = _snapshot.User.SystemBus;
        var names = basePolicy
            .Where(pair => pair.Value is "talk" or "own")
            .Select(pair => pair.Key)
            .Concat(userPolicy
                .Where(pair => pair.Value is "talk" or "own" or "none")
                .Select(pair => pair.Key))
            .Concat(desired.Keys)
            .Distinct(StringComparer.Ordinal);

        foreach (var name in names.ToList())
        {
            var desiredValue = desired.TryGetValue(name, out var value) ? value : "none";
            var baseValue = basePolicy.TryGetValue(name, out var baseEntry) ? baseEntry : "none";
            if (desiredValue == baseValue)
                _snapshot.UserFile.Remove(bus, name);
            else
                _snapshot.UserFile.Set(bus, name, desiredValue);
        }
        RefreshUserLayer();
    }

    public IReadOnlyList<string> GetInheritedUsbAllowed()
        => _snapshot.Original.UsbAllowed
            .Concat(_snapshot.SystemGlobal.UsbAllowed)
            .Concat(_snapshot.SystemApp.UsbAllowed)
            .Concat(_snapshot.Global.UsbAllowed)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public IReadOnlyList<string> GetInheritedUsbBlocked()
        => _snapshot.Original.UsbBlocked
            .Concat(_snapshot.SystemGlobal.UsbBlocked)
            .Concat(_snapshot.SystemApp.UsbBlocked)
            .Concat(_snapshot.Global.UsbBlocked)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public IReadOnlyList<string> GetUserUsbAllowed()
        => _snapshot.User.UsbAllowed.ToList();

    public IReadOnlyList<string> GetUserUsbBlocked()
        => _snapshot.User.UsbBlocked.ToList();

    public void SetUserUsb(
        IEnumerable<string> allowed, IEnumerable<string> blocked)
    {
        var inheritedAllowed = GetInheritedUsbAllowed().ToHashSet(StringComparer.Ordinal);
        var inheritedBlocked = GetInheritedUsbBlocked().ToHashSet(StringComparer.Ordinal);
        var allowedTokens = allowed
            .Select(value => value.Trim())
            .Where(value => value.Length > 0 && !inheritedAllowed.Contains(value))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var blockedTokens = blocked
            .Select(value => value.Trim())
            .Where(value => value.Length > 0 && !inheritedBlocked.Contains(value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        SetTokens("USB Devices", "enumerable-devices", allowedTokens);
        SetTokens("USB Devices", "hidden-devices", blockedTokens);
    }

    private Dictionary<string, string> MergeBus(string bus, bool includeUser = true)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        var original = bus == "System Bus Policy"
            ? _snapshot.Original.SystemBus
            : _snapshot.Original.SessionBus;
        var system = bus == "System Bus Policy"
            ? _snapshot.SystemGlobal.SystemBus
            : _snapshot.SystemGlobal.SessionBus;
        var systemApp = bus == "System Bus Policy"
            ? _snapshot.SystemApp.SystemBus
            : _snapshot.SystemApp.SessionBus;
        var global = bus == "System Bus Policy"
            ? _snapshot.Global.SystemBus
            : _snapshot.Global.SessionBus;
        var user = bus == "System Bus Policy"
            ? _snapshot.User.SystemBus
            : _snapshot.User.SessionBus;
        foreach (var (name, policy) in original)
            merged[name] = policy;
        foreach (var (name, policy) in system)
            merged[name] = policy;
        foreach (var (name, policy) in systemApp)
            merged[name] = policy;
        foreach (var (name, policy) in global)
            merged[name] = policy;
        if (includeUser)
        {
            foreach (var (name, policy) in user)
                merged[name] = policy;
        }
        return merged;
    }

    private void PreserveConditionalTokens(
        string key, List<string> tokens, IReadOnlySet<string>? touchedPaths = null)
    {
        foreach (var token in _snapshot.User.Tokens(key))
        {
            if (!IsConditionalToken(token))
                continue;
            if (touchedPaths is not null
                && touchedPaths.Any(path => ConditionalReferences(token, path)))
            {
                // The user changed this permission; keeping a conditional
                // clause for it would silently override the new selection.
                continue;
            }
            if (!tokens.Contains(token, StringComparer.Ordinal))
                tokens.Add(token);
        }
    }

    private static bool IsConditionalToken(string token)
        => token.StartsWith("if:", StringComparison.Ordinal);

    private static bool ConditionalReferences(string token, string name)
    {
        foreach (var part in token.Split(
                     [':', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cleaned = part.TrimStart('!');
            if (string.Equals(cleaned, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void SetTokens(string key, IEnumerable<string> tokens)
        => SetTokens("Context", key, tokens);

    private void SetTokens(
        string group, string key, IEnumerable<string> tokens)
    {
        var values = tokens
            .Where(token => token.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (values.Count == 0)
            _snapshot.UserFile.Remove(group, key);
        else
            _snapshot.UserFile.Set(group, key, string.Join(';', values) + ";");
        RefreshUserLayer();
    }

    private void RefreshUserLayer()
    {
        var refreshed = FlatpakPermissionLayer.Parse(_snapshot.UserFile);
        _snapshot.User.Shared.Clear();
        _snapshot.User.Shared.AddRange(refreshed.Shared);
        _snapshot.User.Sockets.Clear();
        _snapshot.User.Sockets.AddRange(refreshed.Sockets);
        _snapshot.User.Devices.Clear();
        _snapshot.User.Devices.AddRange(refreshed.Devices);
        _snapshot.User.Features.Clear();
        _snapshot.User.Features.AddRange(refreshed.Features);
        _snapshot.User.Filesystems.Clear();
        _snapshot.User.Filesystems.AddRange(refreshed.Filesystems);
        _snapshot.User.Persistent.Clear();
        _snapshot.User.Persistent.AddRange(refreshed.Persistent);
        _snapshot.User.Environment.Clear();
        foreach (var (envKey, envValue) in refreshed.Environment)
            _snapshot.User.Environment[envKey] = envValue;
        _snapshot.User.UnsetEnvironment.Clear();
        _snapshot.User.UnsetEnvironment.AddRange(refreshed.UnsetEnvironment);
        _snapshot.User.SessionBus.Clear();
        foreach (var (name, policy) in refreshed.SessionBus)
            _snapshot.User.SessionBus[name] = policy;
        _snapshot.User.SystemBus.Clear();
        foreach (var (name, policy) in refreshed.SystemBus)
            _snapshot.User.SystemBus[name] = policy;
        _snapshot.User.UsbAllowed.Clear();
        _snapshot.User.UsbAllowed.AddRange(refreshed.UsbAllowed);
        _snapshot.User.UsbBlocked.Clear();
        _snapshot.User.UsbBlocked.AddRange(refreshed.UsbBlocked);
    }

    private static bool Resolve(string option, params IEnumerable<string>[] layers)
    {
        var value = false;
        foreach (var layer in layers)
            value = ApplyTokens(value, option, layer);
        return value;
    }

    private static bool ApplyTokens(bool value, string option, IEnumerable<string> tokens)
    {
        foreach (var token in tokens)
        {
            if (IsConditionalToken(token))
                continue;
            if (token == option)
                value = true;
            else if (token == "!" + option)
                value = false;
        }
        return value;
    }

    private static bool HasToken(IEnumerable<string> tokens, string option)
        => tokens.Any(token => !IsConditionalToken(token)
            && (token == option || token == "!" + option));

    private static void RemoveTokens(List<string> tokens, string option)
    {
        tokens.RemoveAll(token =>
            token == option
            || token == "!" + option
            || (IsConditionalToken(token) && ConditionalReferences(token, option)));
    }

    private static List<string> ApplyFilesystemLayers(params IEnumerable<string>[] layers)
    {
        var entries = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            foreach (var token in layer)
            {
                if (IsConditionalToken(token))
                    continue;
                var (path, mode, negated, reset) = ParseFilesystemToken(token);
                if (path.Length == 0)
                    continue;
                if (reset && path == "host")
                {
                    entries.Clear();
                    index.Clear();
                    continue;
                }
                if (negated)
                {
                    if (index.TryGetValue(path, out var existing))
                    {
                        entries.RemoveAt(existing);
                        index.Clear();
                        for (var i = 0; i < entries.Count; ++i)
                            index[SplitFilesystem(entries[i]).Path] = i;
                    }
                    continue;
                }

                var formatted = FormatFilesystem(path, mode);
                if (index.TryGetValue(path, out var position))
                    entries[position] = formatted;
                else
                {
                    index[path] = entries.Count;
                    entries.Add(formatted);
                }
            }
        }
        return entries;
    }

    private static Dictionary<string, string> ParseFilesystemEntries(IEnumerable<string> entries)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var trimmed = entry.Trim();
            if (IsConditionalToken(trimmed))
                continue;
            var (path, mode, negated, _) = ParseFilesystemToken(trimmed);
            if (path.Length == 0 || negated)
                continue;
            result[path] = mode;
        }
        return result;
    }

    private static (string Path, string Mode, bool Negated, bool Reset)
        ParseFilesystemToken(string token)
    {
        var negated = token.StartsWith('!');
        if (negated)
            token = token[1..];
        var reset = token.EndsWith(":reset", StringComparison.Ordinal);
        if (reset)
            token = token[..^6];
        var (path, mode) = SplitFilesystem(token);
        return (path, mode, negated, reset);
    }

    private static (string Path, string Mode) SplitFilesystem(string value)
    {
        foreach (var suffix in new[] { ":ro", ":rw", ":create" })
        {
            if (value.EndsWith(suffix, StringComparison.Ordinal))
                return (NormalizeFilesystemPath(value[..^suffix.Length]), suffix == ":rw" ? "" : suffix[1..]);
        }
        return (NormalizeFilesystemPath(value), string.Empty);
    }

    private static string NormalizeFilesystemPath(string path)
    {
        path = path.Trim();
        if (path == "~")
            return "home";
        if (path.StartsWith("home/", StringComparison.Ordinal))
        {
            var rest = path[5..];
            return rest.Length == 0 ? "home" : "~/" + rest;
        }
        return path;
    }

    private static string FormatFilesystem(string path, string mode)
        => mode.Length == 0 ? path : path + ":" + mode;

    private static Dictionary<string, string> ParseEnvironment(IEnumerable<string> entries)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in entries)
        {
            var entry = raw.Trim();
            var separator = entry.IndexOf('=');
            if (separator <= 0)
                continue;
            var key = entry[..separator].Trim();
            if (key.Length == 0)
                continue;
            result[key] = entry[(separator + 1)..];
        }
        return result;
    }

    private static void RemoveEnvironment(
        Dictionary<string, string> environment, IEnumerable<string> keys)
    {
        foreach (var key in keys)
            environment.Remove(key);
    }

    private static string NormalizeBusName(string name) => name.Trim().TrimEnd(';');
}
