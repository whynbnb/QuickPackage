using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

public sealed class CacheEntryViewModel
{
    public required string Name { get; init; }
    public string Version { get; init; } = string.Empty;
    public string Size { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public IBrush? StatusForeground { get; init; }
}

/// <summary>Shows the system package cache (pacman or APT), AUR cache and native cleanup.</summary>
public partial class CacheViewModel : ObservableObject
{
    private readonly PackageManager _manager;
    private readonly List<CacheEntryViewModel> _systemAll = [];
    private string _nativeArchitecture = string.Empty;

    public CacheViewModel(
        PackageManager manager, bool refreshOnCreate = true, bool flatpakOnly = false)
    {
        _manager = manager;
        FlatpakOnly = flatpakOnly;
        IsAptSystem = manager.SystemBackend == Backend.Apt;
        SystemPath = IsAptSystem ? "/var/cache/apt/archives" : "/var/cache/pacman/pkg";
        if (refreshOnCreate)
            _ = RefreshAsync();
    }

    /// <summary>The standalone Flatpak cleanup window only shows Flatpak.</summary>
    public bool FlatpakOnly { get; }

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isAptSystem;

    [ObservableProperty]
    private string _systemPath = string.Empty;

    [ObservableProperty]
    private string _systemSize = "…";

    [ObservableProperty]
    private string _aurPath = string.Empty;

    [ObservableProperty]
    private string _aurSize = string.Empty;

    [ObservableProperty]
    private string _aurHelper = string.Empty;

    [ObservableProperty]
    private bool _hasPaccache;

    [ObservableProperty]
    private bool _hasAurHelper;

    [ObservableProperty]
    private bool _hasFlatpak;

    [ObservableProperty]
    private bool _hasSystemEntries;

    [ObservableProperty]
    private bool _hasAurEntries;

    [ObservableProperty]
    private string _systemContentsHeader = string.Empty;

    [ObservableProperty]
    private string _aurContentsHeader = string.Empty;

    [ObservableProperty]
    private string _systemSearchText = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public ObservableCollection<CacheEntryViewModel> SystemEntries { get; } = [];

    public ObservableCollection<CacheEntryViewModel> AurEntries { get; } = [];

    public string Title => FlatpakOnly
        ? Loc.T("Flatpak cleanup")
        : Loc.T("Cache cleanup");
    public string Subtitle => FlatpakOnly
        ? Loc.T("Reclaim disk space by removing unused Flatpak runtimes.")
        : IsAptSystem
            ? Loc.T("Clean the local package cache used by APT.")
            : Loc.T("Clean the local package caches used by pacman and the AUR helper.");
    public string SystemSection => IsAptSystem ? Loc.T("APT cache") : Loc.T("pacman cache");
    public string AurSection => Loc.T("AUR helper cache");
    public string FlatpakSection => Loc.T("Flatpak runtimes");
    public string FlatpakHint => Loc.T("Remove runtimes that are no longer needed by any installed Flatpak application.");
    public string FlatpakMissingText => Loc.T("Flatpak is not installed");
    public bool CanCleanFlatpak => HasFlatpak && !IsBusy;
    public string CleanFlatpakText => Loc.T("Remove unused runtimes");
    public string CleanUninstalledText => IsAptSystem
        ? Loc.T("Clean obsolete packages")
        : Loc.T("Clean uninstalled versions");
    public string KeepLatestText => Loc.T("Keep only the latest version");
    public string CleanAllText => Loc.T("Clean all");
    public string CleanAurText => Loc.T("Clean AUR cache");
    public string RefreshText => Loc.T("Refresh sizes");
    public string CloseText => Loc.T("Close");
    public string FilterPlaceholder => Loc.T("Filter cached packages…");
    public string NoSystemEntriesText => Loc.T("No cached packages");
    public string NoAurEntriesText => Loc.T("No cached AUR sources");
    public string PaccacheHint => IsAptSystem
        ? Loc.T("apt-get autoclean removes obsolete .deb files; Clean all empties the whole APT cache.")
        : Loc.T("paccache is used when available; otherwise pacman -Sc is used.");
    public string AurHint => Loc.T("Uses the helper's native -Sc/-Scc flags.");
    public string NoAurHelperText => Loc.T("No AUR helper (paru or yay) found");
    public string VersionHeader => Loc.T("Version");
    public string PackageVersionHeader => Loc.T("Package / version");
    public string SizeHeader => Loc.T("Size");
    public string StatusHeader => Loc.T("Status");

    partial void OnSystemSearchTextChanged(string value) => ApplySystemFilter();

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanCleanFlatpak));

    partial void OnHasFlatpakChanged(bool value) => OnPropertyChanged(nameof(CanCleanFlatpak));

    partial void OnIsAptSystemChanged(bool value)
    {
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SystemSection));
        OnPropertyChanged(nameof(CleanUninstalledText));
        OnPropertyChanged(nameof(PaccacheHint));
    }

    public async Task RefreshAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        try
        {
            if (FlatpakOnly)
            {
                HasFlatpak = CommandRunner.HasExecutable("flatpak");
                return;
            }

            var usage = await _manager.GetCacheUsageAsync(CancellationToken.None);
            IsAptSystem = usage.SystemBackend == Backend.Apt;
            SystemPath = usage.SystemPath;
            SystemSize = usage.SystemSize;
            AurHelper = usage.AurHelper;
            AurPath = usage.AurPath;
            AurSize = usage.AurSize;
            HasPaccache = usage.HasPaccache;
            HasAurHelper = usage.AurHelper.Length > 0;
            HasFlatpak = CommandRunner.HasExecutable("flatpak");
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(SystemSection));
            OnPropertyChanged(nameof(PaccacheHint));

            var installed = await _manager.GetInstalledVersionsAsync(CancellationToken.None);
            if (IsAptSystem)
            {
                var arch = await CommandRunner.RunAsync(
                    "dpkg", ["--print-architecture"], 30_000, null,
                    CancellationToken.None);
                _nativeArchitecture = arch.Ok ? arch.Output.Trim() : string.Empty;
            }
            else
            {
                _nativeArchitecture = string.Empty;
            }
            LoadSystemContents(installed);
            LoadAurContents();
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task CleanSystemAsync(PackageManager.CacheCleanMode mode)
        => RunAsync(() => _manager.CleanSystemCacheAsync(mode, CancellationToken.None));

    public Task CleanAurAsync(bool all)
        => RunAsync(() => _manager.CleanAurCacheAsync(all, CancellationToken.None));

    public Task CleanFlatpakAsync()
        => RunAsync(
            () => _manager.CleanFlatpakUnusedAsync(CancellationToken.None),
            Loc.T("Flatpak runtimes cleaned"));

    private async Task RunAsync(
        Func<Task<CommandRunner.Result>> action, string? successText = null)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        StatusMessage = string.Empty;
        try
        {
            var run = await action();
            StatusMessage = run.Ok
                ? successText ?? Loc.T("Cache cleaned")
                : Loc.T("Failed: %1", Tail(run.Output));
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }

        await RefreshAsync();
    }

    private void LoadSystemContents(Dictionary<string, string> installed)
    {
        _systemAll.Clear();
        try
        {
            foreach (var file in Directory.EnumerateFiles(SystemPath))
            {
                var fileName = Path.GetFileName(file);
                var parsed = IsAptSystem
                    ? ParseAptCacheName(fileName)
                    : ParsePacmanCacheName(fileName);
                if (parsed is null)
                    continue;

                long length;
                try
                {
                    length = new FileInfo(file).Length;
                }
                catch
                {
                    continue;
                }

                var (name, version, architecture) = parsed.Value;
                var installedVersion = FindInstalledVersion(installed, name, architecture);
                var (status, brush) = installedVersion is null
                    ? (Loc.T("Not installed"), AbsentBrush)
                    : installedVersion == version
                        ? (Loc.T("Installed"), CurrentBrush)
                        : (Loc.T("Old version"), OldBrush);

                _systemAll.Add(new CacheEntryViewModel
                {
                    Name = name,
                    Version = version,
                    Size = FormatSize(length),
                    Status = status,
                    StatusForeground = brush,
                });
            }
        }
        catch
        {
            // The cache directory may be missing or partially unreadable.
        }

        _systemAll.Sort((a, b) =>
        {
            var byName = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return byName != 0
                ? byName
                : string.Compare(b.Version, a.Version, StringComparison.Ordinal);
        });

        HasSystemEntries = _systemAll.Count > 0;
        SystemContentsHeader = Loc.T("%1 cached packages", _systemAll.Count);
        ApplySystemFilter();
    }

    private string? FindInstalledVersion(
        Dictionary<string, string> installed, string name, string architecture)
    {
        if (architecture.Length > 0
            && installed.TryGetValue(name + ":" + architecture, out var exact))
        {
            return exact;
        }
        if (architecture.Length == 0
            || _nativeArchitecture.Length == 0
            || architecture.Equals(_nativeArchitecture, StringComparison.OrdinalIgnoreCase)
            || architecture.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            return installed.TryGetValue(name, out var version) ? version : null;
        }
        return null;
    }

    private static (string Name, string Version, string Architecture)? ParsePacmanCacheName(string fileName)
    {
        var match = PacmanCacheFileRegex().Match(fileName);
        if (!match.Success)
            return null;
        return (match.Groups["name"].Value, match.Groups["version"].Value, string.Empty);
    }

    private static (string Name, string Version, string Architecture)? ParseAptCacheName(string fileName)
    {
        if (!fileName.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
            return null;
        var parts = fileName[..^4].Split('_');
        if (parts.Length < 3)
            return null;
        // APT encodes an epoch separator from "1:2.3" as "%3a" in archive
        // names; the installed dpkg version keeps the colon.
        var version = parts[^2].Replace("%3a", ":", StringComparison.OrdinalIgnoreCase);
        return (string.Join('_', parts[..^2]), version, parts[^1]);
    }

    private void LoadAurContents()
    {
        AurEntries.Clear();
        if (HasAurHelper)
        {
            // paru keeps clones in <cache>/paru/clone; yay stores package
            // directories directly under <cache>/yay.
            var clone = string.Equals(AurHelper, "paru", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(AurPath, "clone")
                : AurPath;
            if (Directory.Exists(clone))
            {
                foreach (var directory in Directory.EnumerateDirectories(clone)
                             .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    AurEntries.Add(new CacheEntryViewModel { Name = Path.GetFileName(directory) });
                }
            }
        }

        HasAurEntries = AurEntries.Count > 0;
        AurContentsHeader = Loc.T("%1 cached AUR packages", AurEntries.Count);
    }

    private void ApplySystemFilter()
    {
        var search = SystemSearchText.Trim();
        SystemEntries.Clear();
        foreach (var entry in _systemAll)
        {
            if (search.Length > 0
                && !entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !entry.Version.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            SystemEntries.Add(entry);
        }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            ++unit;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    private static string Tail(string output)
        => output.Trim() is { Length: > 0 } text
            ? (text.Length <= 200 ? text : text[^200..])
            : string.Empty;

    private static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    private static IBrush CurrentBrush => Brush("#57C99A", "#2E9E6B");
    private static IBrush OldBrush => Brush("#F0A44A", "#D97706");
    private static IBrush AbsentBrush => Brush("#6B7280", "#8A9099");

    private static readonly Dictionary<string, SolidColorBrush> Brushes = [];

    private static IBrush Brush(string dark, string light)
    {
        var value = IsDark ? dark : light;
        if (!Brushes.TryGetValue(value, out var brush))
        {
            brush = new SolidColorBrush(Color.Parse(value));
            Brushes[value] = brush;
        }
        return brush;
    }

    [GeneratedRegex(@"^(?<name>.+)-(?<version>[^-]+-[^-]+)-(?<arch>[^-]+)\.pkg\.tar(?:\.\w+)?$")]
    private static partial Regex PacmanCacheFileRegex();
}
