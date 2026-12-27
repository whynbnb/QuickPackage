using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>One saved snapshot in the list on the left.</summary>
public sealed class SnapshotListItemViewModel
{
    public SnapshotListItemViewModel(PackageSnapshot snapshot)
    {
        Snapshot = snapshot;
        var explicitCount = snapshot.Packages.Count(entry => entry.Explicit == true);
        var dependencyCount = snapshot.Packages.Count(entry => entry.Explicit == false);
        var orphanCount = snapshot.Packages.Count(entry => entry.Orphan);
        CountText = Loc.T("%1 packages · %2 explicit · %3 dependency · %4 orphans",
            snapshot.Packages.Count,
            explicitCount,
            dependencyCount,
            orphanCount);
        BackendText = string.Join(" · ", snapshot.Packages
            .GroupBy(entry => entry.Backend)
            .OrderBy(group => group.Key)
            .Select(group => $"{BackendInfo.DisplayName(group.Key)} {group.Count()}"));
        var iconCount = snapshot.Packages.Count(entry => entry.IconFile.Length > 0);
        IconText = iconCount > 0 ? Loc.T("%1 icons", iconCount) : string.Empty;
    }

    public PackageSnapshot Snapshot { get; }

    public string TimeText => Snapshot.CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");

    public string CountText { get; }

    public string BackendText { get; }

    public string IconText { get; }

    public bool HasIcons => IconText.Length > 0;
}

/// <summary>A package row in the single-snapshot detail view.</summary>
public sealed class SnapshotPackageViewModel : IDisposable
{
    private readonly PackageSnapshot _snapshot;
    private readonly SnapshotEntry _entry;
    private readonly IReadOnlyList<DetailFieldViewModel> _fields;
    private Bitmap? _icon;
    private bool _iconLoaded;

    public SnapshotPackageViewModel(PackageSnapshot snapshot, SnapshotEntry entry)
    {
        _snapshot = snapshot;
        _entry = entry;
        var fields = new List<DetailFieldViewModel>();
        if (entry.Origin.Length > 0)
            fields.Add(DetailFieldViewModel.Plain(Loc.T("Origin"), entry.Origin));
        if (entry.Explicit.HasValue)
        {
            fields.Add(DetailFieldViewModel.Plain(
                Loc.T("Install reason"),
                entry.Explicit.Value ? Loc.T("Explicit") : Loc.T("Dependency")));
        }
        if (entry.Size.Length > 0)
            fields.Add(DetailFieldViewModel.Plain(Loc.T("Size"), entry.Size));
        if (entry.InstallDate.Length > 0)
            fields.Add(DetailFieldViewModel.Plain(
                Loc.T("Install date"), HumanDate.Format(entry.InstallDate)));
        if (entry.Architecture.Length > 0)
            fields.Add(DetailFieldViewModel.Plain(Loc.T("Architecture"), entry.Architecture));
        if (entry.Orphan)
            fields.Add(DetailFieldViewModel.Plain(Loc.T("Status"), Loc.T("Orphan")));
        _fields = fields;
    }

    public string Name => _entry.Name;

    public string VersionText => _entry.Version.Length > 0
        ? _entry.Version
        : Loc.T("Unknown version");

    public string BackendText => BackendInfo.DisplayName(_entry.Backend);

    public string MetadataText
    {
        get
        {
            var text = BackendText;
            if (_entry.Origin.Length > 0)
                text += " · " + _entry.Origin;
            if (_entry.Version.Length > 0)
                text += " · " + _entry.Version;
            return text;
        }
    }

    public string ReasonText => _entry.Explicit switch
    {
        true => Loc.T("Explicit"),
        false => Loc.T("Dependency"),
        null => string.Empty,
    };

    public bool ShowReason => _entry.Explicit.HasValue;

    public IBrush? ReasonForeground => _entry.Explicit switch
    {
        true => AddedBrush,
        false => UpdatedBrush,
        null => null,
    };

    public bool ShowOrphan => _entry.Orphan;

    public string OrphanText => Loc.T("Orphan");

    public string DescriptionText => _entry.Description.Length > 0
        ? _entry.Description
        : Loc.T("No description");

    public string Initial => Name.Length > 0
        ? Name[..1].ToUpperInvariant()
        : "?";

    public Bitmap? Icon
    {
        get
        {
            if (!_iconLoaded)
            {
                _iconLoaded = true;
                _icon = LoadIcon();
            }
            return _icon;
        }
    }

    public bool HasIcon => Icon is not null;

    public bool ShowPlaceholder => Icon is null;

    public IReadOnlyList<DetailFieldViewModel> Fields => _fields;

    public void Dispose()
    {
        _icon?.Dispose();
        _icon = null;
    }

    private Bitmap? LoadIcon()
    {
        var path = SnapshotStore.GetIconPath(_snapshot, _entry);
        if (path.Length == 0)
            return null;
        try
        {
            return new Bitmap(path);
        }
        catch
        {
            return null;
        }
    }

    private static IBrush AddedBrush => Brush("#57C99A", "#2E9E6B");
    private static IBrush UpdatedBrush => Brush("#F0A44A", "#D97706");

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

    private static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
}

/// <summary>One difference row in the comparison view.</summary>
public sealed class SnapshotCompareRowViewModel : IDisposable
{
    private readonly PackageSnapshot _iconSnapshot;
    private readonly SnapshotEntry? _iconEntry;
    private Bitmap? _icon;
    private bool _iconLoaded;

    public SnapshotCompareRowViewModel(
        string statusKey, string statusText, IBrush statusBrush,
        string name, string backendText, string? baseVersion, string? targetVersion,
        string description, PackageSnapshot iconSnapshot, SnapshotEntry? iconEntry)
    {
        StatusKey = statusKey;
        StatusText = statusText;
        StatusBrush = statusBrush;
        Name = name;
        BackendText = backendText;
        BaseVersionText = baseVersion is null
            ? "—"
            : baseVersion.Length > 0 ? baseVersion : Loc.T("Unknown version");
        TargetVersionText = targetVersion is null
            ? "—"
            : targetVersion.Length > 0 ? targetVersion : Loc.T("Unknown version");
        DescriptionText = description.Length > 0 ? description : Loc.T("No description");
        _iconSnapshot = iconSnapshot;
        _iconEntry = iconEntry;
    }

    public string StatusKey { get; }

    public string StatusText { get; }

    public IBrush StatusBrush { get; }

    public string Name { get; }

    public string BackendText { get; }

    public string BaseVersionText { get; }

    public string TargetVersionText { get; }

    public string DescriptionText { get; }

    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";

    public Bitmap? Icon
    {
        get
        {
            if (!_iconLoaded)
            {
                _iconLoaded = true;
                _icon = LoadIcon();
            }
            return _icon;
        }
    }

    public bool HasIcon => Icon is not null;

    public bool ShowPlaceholder => Icon is null;

    public void Dispose()
    {
        _icon?.Dispose();
        _icon = null;
    }

    private Bitmap? LoadIcon()
    {
        if (_iconEntry is null)
            return null;
        var path = SnapshotStore.GetIconPath(_iconSnapshot, _iconEntry);
        if (path.Length == 0)
            return null;
        try
        {
            return new Bitmap(path);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Lists saved snapshots, inspects one in detail and compares two of them.
/// The newest snapshot is compared with the previous one by default.
/// </summary>
public sealed partial class SnapshotsViewModel : ObservableObject, IDisposable
{
    private const string StatusAll = "all";
    private const string StatusChanged = "changed";
    private const string StatusAdded = "added";
    private const string StatusRemoved = "removed";
    private const string StatusUpdated = "updated";
    private const string StatusUnchanged = "unchanged";

    private readonly PackageManager _manager;
    private readonly Func<IReadOnlyList<Package>, Task<bool>>? _restorePackages;
    private bool _suppressCompareRebuild;
    private int _addedCount;
    private int _removedCount;
    private int _updatedCount;
    private int _unchangedCount;

    public SnapshotsViewModel(
        PackageManager manager,
        Func<IReadOnlyList<Package>, Task<bool>>? restorePackages = null)
    {
        _manager = manager;
        _restorePackages = restorePackages;

        DetailBackendFilters.Add(new OptionItem { Value = "all", Label = Loc.T("All backends") });
        CompareBackendFilters.Add(new OptionItem { Value = "all", Label = Loc.T("All backends") });
        foreach (var backend in new[]
                 {
                     Backend.Pacman, Backend.Aur, Backend.Apt, Backend.Flatpak, Backend.Cargo,
                     Backend.Mise, Backend.Rustup, Backend.Fvm, Backend.AppImage,
                 })
        {
            var option = new OptionItem
            {
                Value = backend.ToString(),
                Label = BackendInfo.DisplayName(backend),
            };
            DetailBackendFilters.Add(option);
            CompareBackendFilters.Add(new OptionItem
            {
                Value = backend.ToString(),
                Label = BackendInfo.DisplayName(backend),
            });
        }

        DetailReasonFilters.Add(new OptionItem { Value = "all", Label = Loc.T("All reasons") });
        DetailReasonFilters.Add(new OptionItem { Value = "explicit", Label = Loc.T("Explicit") });
        DetailReasonFilters.Add(new OptionItem { Value = "dependency", Label = Loc.T("Dependency") });
        DetailReasonFilters.Add(new OptionItem { Value = "orphan", Label = Loc.T("Orphan") });

        _selectedDetailBackendFilter = DetailBackendFilters[0];
        _selectedCompareBackendFilter = CompareBackendFilters[0];
        _selectedDetailReasonFilter = DetailReasonFilters[0];
        _saveIcons = SnapshotStore.LoadSaveIcons();

        var snapshots = SnapshotStore.Load()
            .OrderByDescending(snapshot => snapshot.CreatedAt)
            .ToList();
        foreach (var snapshot in snapshots)
            Items.Add(new SnapshotListItemViewModel(snapshot));
        // Do not prune when an existing snapshot file failed to parse, since
        // that would discard icons for snapshots that are still on disk.
        if (snapshots.Count > 0 || !File.Exists(SnapshotStore.FilePath))
            SnapshotStore.PruneIcons(snapshots.Select(snapshot => snapshot.Id));

        ShowEmptyList = Items.Count == 0;
        // Opening the window on the newest snapshot and its predecessor makes
        // the added / removed / updated view immediately useful.
        IsCompareMode = Items.Count >= 2;
        IsDetailMode = !IsCompareMode;
        if (Items.Count > 0)
            SelectedItem = Items[0];
    }

    public ObservableCollection<SnapshotListItemViewModel> Items { get; } = [];

    public ObservableCollection<SnapshotPackageViewModel> DetailRows { get; } = [];

    public ObservableCollection<SnapshotCompareRowViewModel> CompareRows { get; } = [];

    public ObservableCollection<SnapshotListItemViewModel> CompareCandidates { get; } = [];

    public ObservableCollection<OptionItem> DetailBackendFilters { get; } = [];

    public ObservableCollection<OptionItem> DetailReasonFilters { get; } = [];

    public ObservableCollection<OptionItem> CompareBackendFilters { get; } = [];

    [ObservableProperty]
    private SnapshotListItemViewModel? _selectedItem;

    [ObservableProperty]
    private SnapshotListItemViewModel? _compareBase;

    [ObservableProperty]
    private SnapshotPackageViewModel? _selectedPackage;

    [ObservableProperty]
    private bool _isDetailMode;

    [ObservableProperty]
    private bool _isCompareMode;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _saveIcons;

    [ObservableProperty]
    private bool _showEmptyList;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string _detailSearchText = string.Empty;

    [ObservableProperty]
    private OptionItem? _selectedDetailBackendFilter;

    [ObservableProperty]
    private OptionItem? _selectedDetailReasonFilter;

    [ObservableProperty]
    private string _compareSearchText = string.Empty;

    [ObservableProperty]
    private OptionItem? _selectedCompareBackendFilter;

    [ObservableProperty]
    private string _statusFilter = StatusChanged;

    [ObservableProperty]
    private string _detailStats = string.Empty;

    [ObservableProperty]
    private string _detailBackendText = string.Empty;

    [ObservableProperty]
    private bool _detailHasRows;

    [ObservableProperty]
    private string _compareSummary = string.Empty;

    [ObservableProperty]
    private string _compareStats = string.Empty;

    [ObservableProperty]
    private string _compareDirection = string.Empty;

    [ObservableProperty]
    private bool _compareHasRows;

    public string Title => Loc.T("Package snapshots");
    public string Subtitle => Loc.T("Inspect a snapshot and compare it with an earlier one");
    public string CreateText => Loc.T("Create snapshot");
    public string DeleteText => Loc.T("Delete snapshot");
    public string ExportText => Loc.T("Export");
    public string ImportText => Loc.T("Import");
    public string RestoreText => Loc.T("Restore missing");
    public string DetailText => Loc.T("Details");
    public string CompareText => Loc.T("Compare");
    public string CompareBaseLabel => Loc.T("Compare with");
    public string SearchPackagesPlaceholder => Loc.T("Filter packages…");
    public string SearchChangesPlaceholder => Loc.T("Filter changes…");
    public string PackageHeader => Loc.T("Package");
    public string BackendHeader => Loc.T("Backend");
    public string StatusHeader => Loc.T("Change");
    public string BaseVersionHeader => Loc.T("Before");
    public string TargetVersionHeader => Loc.T("After");
    public string SaveIconsText => Loc.T("Save icons with the snapshot");
    public string SaveIconsHint => Loc.T("Icons are stored locally and are not part of exported JSON.");
    public string LegendText => Loc.T("Added = green · Updated = orange · Removed = red");
    public string NoSnapshotsText => Loc.T("No snapshots yet. Create one to start viewing or comparing.");
    public string SelectSnapshotText => Loc.T("Select a snapshot on the left to inspect it.");
    public string DetailNoMatchesText => Loc.T("No packages match the current filters.");
    public string CompareNoMatchesText => Loc.T("No changes match the current filters.");
    public string SelectPackageText => Loc.T("Select a package to see its details.");

    public string AllStatusText => Loc.T("All %1", _addedCount + _removedCount + _updatedCount + _unchangedCount);
    public string ChangedStatusText => Loc.T("Changes %1", _addedCount + _removedCount + _updatedCount);
    public string AddedStatusText => Loc.T("Added %1", _addedCount);
    public string RemovedStatusText => Loc.T("Removed %1", _removedCount);
    public string UpdatedStatusText => Loc.T("Updated %1", _updatedCount);
    public string UnchangedStatusText => Loc.T("Unchanged %1", _unchangedCount);

    public bool IsStatusAll => StatusFilter == StatusAll;
    public bool IsStatusChanged => StatusFilter == StatusChanged;
    public bool IsStatusAdded => StatusFilter == StatusAdded;
    public bool IsStatusRemoved => StatusFilter == StatusRemoved;
    public bool IsStatusUpdated => StatusFilter == StatusUpdated;
    public bool IsStatusUnchanged => StatusFilter == StatusUnchanged;

    public bool HasSelection => SelectedItem is not null;
    public bool HasItems => Items.Count > 0;
    public bool CanDelete => SelectedItem is not null && !IsBusy;
    public bool CanExport => SelectedItem is not null;
    public bool CanRestore => SelectedItem is not null && !IsBusy;
    public bool CanCompare => SelectedItem is not null && CompareCandidates.Count > 0;
    public bool HasPackageSelection => SelectedPackage is not null;
    public bool HasCompareBase => CompareBase is not null;

    public string SelectedTimeText => SelectedItem?.TimeText ?? string.Empty;
    public string SelectedCountText => SelectedItem?.CountText ?? string.Empty;
    public string SelectedBackendText => SelectedItem?.BackendText ?? string.Empty;
    public string SelectedIconText => SelectedItem?.IconText ?? string.Empty;
    public bool SelectedHasIcons => SelectedItem?.HasIcons == true;

    partial void OnSelectedItemChanged(SnapshotListItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanRestore));
        OnPropertyChanged(nameof(SelectedTimeText));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(SelectedBackendText));
        OnPropertyChanged(nameof(SelectedIconText));
        OnPropertyChanged(nameof(SelectedHasIcons));
        RebuildCompareCandidates(value);
        RebuildDetail();
        RebuildCompare();
    }

    partial void OnCompareBaseChanged(SnapshotListItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasCompareBase));
        if (!_suppressCompareRebuild)
            RebuildCompare();
    }

    partial void OnSelectedPackageChanged(SnapshotPackageViewModel? value)
        => OnPropertyChanged(nameof(HasPackageSelection));

    partial void OnDetailSearchTextChanged(string value) => RebuildDetail();

    partial void OnSelectedDetailBackendFilterChanged(OptionItem? value) => RebuildDetail();

    partial void OnSelectedDetailReasonFilterChanged(OptionItem? value) => RebuildDetail();

    partial void OnCompareSearchTextChanged(string value) => RebuildCompare();

    partial void OnSelectedCompareBackendFilterChanged(OptionItem? value) => RebuildCompare();

    partial void OnStatusFilterChanged(string value)
    {
        NotifyStatusFilters();
        RebuildCompare();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanRestore));
    }

    partial void OnSaveIconsChanged(bool value) => SnapshotStore.SaveSaveIcons(value);

    [RelayCommand]
    private void ShowDetail()
    {
        IsDetailMode = true;
        IsCompareMode = false;
        NotifyModes();
    }

    [RelayCommand]
    private void ShowCompare()
    {
        if (!CanCompare)
            return;
        IsCompareMode = true;
        IsDetailMode = false;
        NotifyModes();
        RebuildCompare();
    }

    [RelayCommand]
    private void SetStatusFilter(string? value)
    {
        StatusFilter = value is StatusChanged or StatusAdded or StatusRemoved
            or StatusUpdated or StatusUnchanged
            ? value
            : StatusAll;
        NotifyStatusFilters();
    }

    private void NotifyModes()
    {
        OnPropertyChanged(nameof(IsDetailMode));
        OnPropertyChanged(nameof(IsCompareMode));
    }

    private void NotifyStatusFilters()
    {
        OnPropertyChanged(nameof(IsStatusAll));
        OnPropertyChanged(nameof(IsStatusChanged));
        OnPropertyChanged(nameof(IsStatusAdded));
        OnPropertyChanged(nameof(IsStatusRemoved));
        OnPropertyChanged(nameof(IsStatusUpdated));
        OnPropertyChanged(nameof(IsStatusUnchanged));
        OnPropertyChanged(nameof(AllStatusText));
        OnPropertyChanged(nameof(ChangedStatusText));
        OnPropertyChanged(nameof(AddedStatusText));
        OnPropertyChanged(nameof(RemovedStatusText));
        OnPropertyChanged(nameof(UpdatedStatusText));
        OnPropertyChanged(nameof(UnchangedStatusText));
    }

    [RelayCommand]
    private async Task CreateSnapshotAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        StatusText = SaveIcons
            ? Loc.T("Capturing packages and icons…")
            : Loc.T("Capturing packages from every enabled backend…");
        try
        {
            var snapshot = await _manager.CaptureSnapshotAsync(
                CancellationToken.None, SaveIcons);
            var item = new SnapshotListItemViewModel(snapshot);
            Items.Insert(0, item);
            ShowEmptyList = false;
            Persist();

            SelectedItem = item;
            if (Items.Count > 1)
            {
                IsCompareMode = true;
                IsDetailMode = false;
                CompareBase = Items[1];
                NotifyModes();
                RebuildCompare();
            }
            else
            {
                IsDetailMode = true;
                IsCompareMode = false;
                NotifyModes();
            }
            StatusText = snapshot.IconsSaved
                ? Loc.T("Snapshot created with %1 packages and icons", snapshot.Packages.Count)
                : Loc.T("Snapshot created with %1 packages", snapshot.Packages.Count);
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Writes the selected snapshot to a portable JSON file.</summary>
    public async Task ExportSelectedAsync(string path)
    {
        var selected = SelectedItem;
        if (selected is null)
            return;
        await File.WriteAllTextAsync(path,
            SnapshotStore.Serialize([SnapshotStore.ForExport(selected.Snapshot)]));
        StatusText = Loc.T("Snapshot exported");
    }

    /// <summary>Imports snapshots from a JSON file and keeps the current set intact.</summary>
    public async Task ImportAsync(string path)
    {
        var imported = SnapshotStore.Deserialize(await File.ReadAllTextAsync(path));
        var existing = Items.Select(item => item.Snapshot).ToList();
        var added = 0;
        SnapshotListItemViewModel? first = null;
        foreach (var snapshot in imported)
        {
            if (existing.Any(other => other.Id == snapshot.Id))
                snapshot.Id = Guid.NewGuid().ToString("N");
            // Icons live next to the local snapshot store, so imported JSON
            // never carries usable icon files.
            snapshot.IconsSaved = false;
            foreach (var entry in snapshot.Packages)
                entry.IconFile = string.Empty;
            var item = new SnapshotListItemViewModel(snapshot);
            Items.Add(item);
            first ??= item;
            ++added;
        }

        ShowEmptyList = Items.Count == 0;
        Persist();
        SortItems();
        if (first is not null)
        {
            SelectedItem = first;
            IsDetailMode = true;
            IsCompareMode = false;
            NotifyModes();
        }
        StatusText = Loc.T("Imported %1 snapshots", added);
    }

    /// <summary>
    /// Installs packages present in the selected snapshot but missing now.
    /// Versions are not pinned; the backends install their current candidate
    /// for each name.
    /// </summary>
    public async Task<int> RestoreMissingAsync()
    {
        var snapshot = SelectedItem?.Snapshot;
        if (snapshot is null || IsBusy)
            return 0;

        IsBusy = true;
        var count = 0;
        try
        {
            StatusText = Loc.T("Loading the installed package set…");
            var installed = await _manager.LoadPackagesAsync(CancellationToken.None);
            // Flatpak packages store the display name in Name and the
            // application id in PackageId, while snapshots use the application
            // id. Index both so a Flatpak app is not treated as missing.
            // pacman and AUR form one family: a package that moved between
            // them is still the same installed package.
            static Backend Family(Backend backend)
                => backend == Backend.Aur ? Backend.Pacman : backend;
            static string SnapshotId(SnapshotEntry entry)
                => entry.PackageId.Length > 0 ? entry.PackageId : entry.Name;
            var present = installed
                .Where(package => package.Installed)
                .SelectMany(package => new[]
                {
                    (Family(package.Backend), package.Name),
                    (Family(package.Backend), package.PackageId),
                })
                .Where(key => key.Item2.Length > 0)
                .ToHashSet();

            var missing = snapshot.Packages
                .Where(entry => _manager.IsBackendEnabled(entry.Backend))
                .Where(entry =>
                {
                    var family = Family(entry.Backend);
                    var id = SnapshotId(entry);
                    // A backend-specific id (ABI/architecture/version) must
                    // match exactly; a plain name may still match the live
                    // name for older snapshots.
                    return !string.Equals(id, entry.Name, StringComparison.Ordinal)
                        ? !present.Contains((family, id))
                        : !present.Contains((family, entry.Name))
                            && !present.Contains((family, entry.PackageId));
                })
                .GroupBy(entry => (Family(entry.Backend), SnapshotId(entry)))
                .Select(group => group.First())
                .Select(entry => new Package
                {
                    Name = entry.Name,
                    PackageId = SnapshotId(entry),
                    Version = entry.Version,
                    Origin = entry.Origin,
                    Backend = entry.Backend,
                    Installed = false,
                })
                .ToList();

            if (missing.Count == 0)
            {
                StatusText = Loc.T("Everything in this snapshot is already installed.");
                return 0;
            }

            count = missing.Count;
            StatusText = Loc.T("Installing %1 missing packages…", count);
            var ok = _restorePackages is not null
                ? await _restorePackages(missing)
                : await RunFallbackRestoreAsync(missing);
            if (!ok)
            {
                StatusText = Loc.T("Restore failed");
                return 0;
            }
            StatusText = Loc.T("Restore requested for %1 packages", count);
            return count;
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            return 0;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> RunFallbackRestoreAsync(IReadOnlyList<Package> missing)
    {
        var ok = true;
        void OnFinished(bool success, string _) => ok = success;
        _manager.OperationFinished += OnFinished;
        try
        {
            await _manager.RunOperationAsync(
                PackageOperation.Install, missing, CancellationToken.None);
        }
        finally
        {
            _manager.OperationFinished -= OnFinished;
        }
        return ok;
    }

    /// <summary>Removes the selected snapshot after the window confirms it.</summary>
    public void DeleteSelected()
    {
        var item = SelectedItem;
        if (item is null)
            return;
        var index = Items.IndexOf(item);
        Items.Remove(item);
        SnapshotStore.DeleteIcons(item.Snapshot.Id);
        ShowEmptyList = Items.Count == 0;
        Persist();
        SnapshotStore.PruneIcons(Items.Select(other => other.Snapshot.Id));

        if (Items.Count == 0)
        {
            SelectedItem = null;
            IsCompareMode = false;
            IsDetailMode = true;
            NotifyModes();
        }
        else
        {
            SelectedItem = Items[Math.Min(index, Items.Count - 1)];
            if (Items.Count < 2)
            {
                IsCompareMode = false;
                IsDetailMode = true;
                NotifyModes();
            }
        }
        StatusText = Loc.T("Snapshot deleted");
    }

    private void RebuildCompareCandidates(SnapshotListItemViewModel? target)
    {
        _suppressCompareRebuild = true;
        try
        {
            CompareCandidates.Clear();
            if (target is null)
            {
                CompareBase = null;
                return;
            }

            // Only older snapshots are offered, so "Before" and "After"
            // always follow the timeline. The list itself is newest-first, so
            // the entries after the target are the earlier snapshots.
            var index = Items.IndexOf(target);
            for (var i = Math.Max(index + 1, 0); i < Items.Count; ++i)
                CompareCandidates.Add(Items[i]);

            if (CompareCandidates.Count == 0)
            {
                CompareBase = null;
                if (IsCompareMode)
                {
                    IsCompareMode = false;
                    IsDetailMode = true;
                    NotifyModes();
                }
                return;
            }

            CompareBase = CompareBase is not null && CompareCandidates.Contains(CompareBase)
                ? CompareBase
                : CompareCandidates[0];
        }
        finally
        {
            _suppressCompareRebuild = false;
            OnPropertyChanged(nameof(CanCompare));
            OnPropertyChanged(nameof(HasCompareBase));
        }
    }

    private void RebuildDetail()
    {
        var previousName = SelectedPackage?.Name;
        SelectedPackage = null;
        foreach (var row in DetailRows)
            row.Dispose();
        DetailRows.Clear();

        var snapshot = SelectedItem?.Snapshot;
        if (snapshot is null)
        {
            DetailStats = string.Empty;
            DetailBackendText = string.Empty;
            DetailHasRows = false;
            return;
        }

        var backendFilter = SelectedDetailBackendFilter?.Value ?? "all";
        var reasonFilter = SelectedDetailReasonFilter?.Value ?? "all";
        var search = DetailSearchText.Trim();
        var rows = new List<SnapshotPackageViewModel>(snapshot.Packages.Count);
        var visibleIconCount = 0;
        foreach (var entry in snapshot.Packages)
        {
            if (backendFilter != "all" && entry.Backend.ToString() != backendFilter)
                continue;
            if (reasonFilter switch
                {
                    "explicit" => entry.Explicit != true,
                    "dependency" => entry.Explicit != false,
                    "orphan" => !entry.Orphan,
                    _ => false,
                })
            {
                continue;
            }
            if (search.Length > 0
                && !entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !entry.Description.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            rows.Add(new SnapshotPackageViewModel(snapshot, entry));
            if (entry.IconFile.Length > 0)
                ++visibleIconCount;
        }

        rows.Sort((left, right) =>
        {
            var backend = string.Compare(left.BackendText, right.BackendText,
                StringComparison.CurrentCultureIgnoreCase);
            return backend != 0
                ? backend
                : string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
        });
        foreach (var row in rows)
            DetailRows.Add(row);

        DetailStats = Loc.T("%1 packages · %2 with icons", rows.Count, visibleIconCount);
        DetailBackendText = string.Join(" · ", snapshot.Packages
            .GroupBy(entry => entry.Backend)
            .OrderBy(group => group.Key)
            .Select(group => $"{BackendInfo.DisplayName(group.Key)} {group.Count()}"));
        DetailHasRows = rows.Count > 0;
        SelectedPackage = rows.FirstOrDefault(row => row.Name == previousName)
            ?? rows.FirstOrDefault();
    }

    private void RebuildCompare()
    {
        _addedCount = 0;
        _removedCount = 0;
        _updatedCount = 0;
        _unchangedCount = 0;
        foreach (var row in CompareRows)
            row.Dispose();
        CompareRows.Clear();

        var targetItem = SelectedItem;
        var baseItem = CompareBase;
        if (targetItem is null || baseItem is null)
        {
            CompareSummary = string.Empty;
            CompareStats = string.Empty;
            CompareDirection = string.Empty;
            CompareHasRows = false;
            NotifyStatusFilters();
            return;
        }

        var baseMap = MapOf(baseItem.Snapshot);
        var targetMap = MapOf(targetItem.Snapshot);
        var keys = baseMap.Keys.Concat(targetMap.Keys).Distinct().ToList();
        var backendFilter = SelectedCompareBackendFilter?.Value ?? "all";
        var search = CompareSearchText.Trim();
        var rows = new List<SnapshotCompareRowViewModel>();

        foreach (var key in keys)
        {
            baseMap.TryGetValue(key, out var baseEntry);
            targetMap.TryGetValue(key, out var targetEntry);
            var representative = targetEntry ?? baseEntry;
            if (representative is null)
                continue;

            string statusKey;
            string statusText;
            IBrush statusBrush;
            if (baseEntry is null)
            {
                ++_addedCount;
                statusKey = StatusAdded;
                statusText = Loc.T("Added");
                statusBrush = AddedBrush;
            }
            else if (targetEntry is null)
            {
                ++_removedCount;
                statusKey = StatusRemoved;
                statusText = Loc.T("Removed");
                statusBrush = RemovedBrush;
            }
            else if (!string.Equals(
                         baseEntry.Version, targetEntry.Version, StringComparison.Ordinal))
            {
                ++_updatedCount;
                statusKey = StatusUpdated;
                statusText = Loc.T("Updated");
                statusBrush = UpdatedBrush;
            }
            else
            {
                ++_unchangedCount;
                statusKey = StatusUnchanged;
                statusText = Loc.T("Unchanged");
                statusBrush = AbsentBrush;
            }

            if (StatusFilter == StatusChanged)
            {
                if (statusKey == StatusUnchanged)
                    continue;
            }
            else if (StatusFilter != StatusAll && StatusFilter != statusKey)
            {
                continue;
            }
            if (backendFilter != "all" && representative.Backend.ToString() != backendFilter)
                continue;
            if (search.Length > 0
                && !representative.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !representative.Description.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var backendText = BackendInfo.DisplayName(representative.Backend);
            if (representative.Origin.Length > 0)
                backendText += " · " + representative.Origin;
            var description = targetEntry?.Description ?? baseEntry?.Description ?? string.Empty;
            var iconSnapshot = targetEntry is not null
                ? targetItem.Snapshot
                : baseItem.Snapshot;
            rows.Add(new SnapshotCompareRowViewModel(
                statusKey, statusText, statusBrush,
                representative.Name, backendText,
                baseEntry?.Version,
                targetEntry?.Version,
                description, iconSnapshot, targetEntry ?? baseEntry));
        }

        foreach (var row in rows
            .OrderBy(item => StatusOrder(item.StatusKey))
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            CompareRows.Add(row);
        }

        CompareSummary = Loc.T("%1 added · %2 removed · %3 updated",
            _addedCount, _removedCount, _updatedCount);
        CompareStats = Loc.T("Before: %1 packages · After: %2 packages",
            baseItem.Snapshot.Packages.Count, targetItem.Snapshot.Packages.Count);
        CompareDirection = baseItem.TimeText + "  →  " + targetItem.TimeText;
        CompareHasRows = rows.Count > 0;
        NotifyStatusFilters();
    }

    private static int StatusOrder(string status) => status switch
    {
        StatusAdded => 0,
        StatusRemoved => 1,
        StatusUpdated => 2,
        _ => 3,
    };

    private static Dictionary<(Backend, string), SnapshotEntry> MapOf(PackageSnapshot snapshot)
    {
        var map = new Dictionary<(Backend, string), SnapshotEntry>();
        foreach (var entry in snapshot.Packages)
        {
            var id = entry.PackageId.Length > 0 ? entry.PackageId : entry.Name;
            map.TryAdd((entry.Backend, id), entry);
        }
        return map;
    }

    private void SortItems()
    {
        var ordered = Items.OrderByDescending(item => item.Snapshot.CreatedAt).ToList();
        Items.Clear();
        foreach (var item in ordered)
            Items.Add(item);
    }

    private void Persist()
        => SnapshotStore.Save(Items
            .Select(item => item.Snapshot)
            .OrderByDescending(snapshot => snapshot.CreatedAt));

    public void Dispose()
    {
        foreach (var row in DetailRows)
            row.Dispose();
        foreach (var row in CompareRows)
            row.Dispose();
        DetailRows.Clear();
        CompareRows.Clear();
    }

    private static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    private static IBrush AbsentBrush => Brush("#6B7280", "#8A9099");
    private static IBrush AddedBrush => Brush("#57C99A", "#2E9E6B");
    private static IBrush RemovedBrush => Brush("#FF6B6B", "#C63B3B");
    private static IBrush UpdatedBrush => Brush("#F0A44A", "#D97706");

    private static readonly Dictionary<string, SolidColorBrush> Brushes = [];

    /// <summary>Returns the dark-theme colour first and the light one second.</summary>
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
}
