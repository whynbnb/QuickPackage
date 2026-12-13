using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>One remembered software entry in the history centre.</summary>
public sealed class SoftwareHistoryItemViewModel
{
    public SoftwareHistoryItemViewModel(PackageCatalogEntry entry, PackageTagStore tags)
    {
        Entry = entry;
        TagPills = tags
            .TagsFor(entry.Backend, entry.PackageId, entry.Name)
            .Select(tag => new PackageTagViewModel(tag))
            .ToList();
    }

    public PackageCatalogEntry Entry { get; }

    /// <summary>
    /// Tags are looked up from the persistent store, not the live package
    /// list, so they remain visible after the package was uninstalled.
    /// </summary>
    public IReadOnlyList<PackageTagViewModel> TagPills { get; }

    public bool HasTags => TagPills.Count > 0;

    public string TagsText => string.Join(", ", TagPills.Select(tag => tag.Text));

    public string Name => Entry.Name;

    public string BackendText => BackendInfo.DisplayName(Entry.Backend);

    public string MetadataText
    {
        get
        {
            var text = BackendText;
            if (Entry.Origin.Length > 0)
                text += " · " + Entry.Origin;
            return text;
        }
    }

    public string DescriptionText => Entry.Description.Length > 0
        ? Entry.Description
        : Loc.T("No description");

    public string VersionText
    {
        get
        {
            var version = Entry.InstalledVersion.Length > 0
                ? Entry.InstalledVersion
                : Entry.LatestVersion;
            return version.Length > 0 ? version : Loc.T("Unknown version");
        }
    }

    public string StateText => !Entry.StateConfirmed
        ? Loc.T("Unknown state")
        : Entry.Installed
            ? Loc.T("Installed")
            : Loc.T("Uninstalled");

    public IBrush StateForeground => !Entry.StateConfirmed
        ? UnknownBrush
        : Entry.Installed ? AddedBrush : RemovedBrush;

    public string LastSeenText => Loc.T("%1: %2", Loc.T("Last seen"),
        Entry.LastSeen.LocalDateTime.ToString("yyyy-MM-dd HH:mm"));

    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";

    private static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    private static IBrush AddedBrush => Brush("#57C99A", "#2E9E6B");
    private static IBrush RemovedBrush => Brush("#FF6B6B", "#C63B3B");
    private static IBrush UnknownBrush => Brush("#8A9099", "#6B7280");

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
}

public sealed class SoftwareHistoryVersionViewModel
{
    public required string Version { get; init; }
    public required string FirstSeenText { get; init; }
    public required string LastSeenText { get; init; }
}

/// <summary>
/// Read-only history of every package QuickPackage has recorded as installed,
/// including packages that have since been uninstalled.
/// </summary>
public partial class SoftwareHistoryViewModel : ObservableObject
{
    private readonly List<SoftwareHistoryItemViewModel> _all;

    public SoftwareHistoryViewModel(PackageCatalog catalog, PackageTagStore tags)
    {
        _all = catalog.Packages
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => new SoftwareHistoryItemViewModel(entry, tags))
            .ToList();

        BackendFilters.Add(new OptionItem { Value = "all", Label = Loc.T("All backends") });
        foreach (var backend in _all
                     .Select(item => item.Entry.Backend)
                     .Distinct()
                     .OrderBy(BackendInfo.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            BackendFilters.Add(new OptionItem
            {
                Value = backend.ToString(),
                Label = BackendInfo.DisplayName(backend),
            });
        }

        StateFilters.Add(new OptionItem { Value = "all", Label = Loc.T("All software") });
        StateFilters.Add(new OptionItem { Value = "installed", Label = Loc.T("Installed software") });
        StateFilters.Add(new OptionItem { Value = "uninstalled", Label = Loc.T("Uninstalled software") });
        StateFilters.Add(new OptionItem { Value = "unknown", Label = Loc.T("Unknown state") });

        SortOptions.Add(new OptionItem { Value = "name", Label = Loc.T("Name") });
        SortOptions.Add(new OptionItem { Value = "lastseen", Label = Loc.T("Last seen") });
        SortOptions.Add(new OptionItem { Value = "lastinstalled", Label = Loc.T("Last installed") });
        SortOptions.Add(new OptionItem { Value = "lastremoved", Label = Loc.T("Last removed") });

        _selectedBackendFilter = BackendFilters[0];
        _selectedStateFilter = StateFilters[0];
        _selectedSortOption = SortOptions[0];
        Apply();
    }

    public ObservableCollection<SoftwareHistoryItemViewModel> Entries { get; } = [];

    public ObservableCollection<OptionItem> BackendFilters { get; } = [];

    public ObservableCollection<OptionItem> StateFilters { get; } = [];

    public ObservableCollection<OptionItem> SortOptions { get; } = [];

    public ObservableCollection<DetailFieldViewModel> DetailFields { get; } = [];

    public ObservableCollection<SoftwareHistoryVersionViewModel> Versions { get; } = [];

    [ObservableProperty]
    private SoftwareHistoryItemViewModel? _selectedEntry;

    [ObservableProperty]
    private OptionItem? _selectedBackendFilter;

    [ObservableProperty]
    private OptionItem? _selectedStateFilter;

    [ObservableProperty]
    private OptionItem? _selectedSortOption;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _countText = string.Empty;

    [ObservableProperty]
    private bool _hasEntries;

    [ObservableProperty]
    private bool _hasSelection;

    [ObservableProperty]
    private bool _hasVersions;

    public string Title => Loc.T("Software history center");
    public string Subtitle => Loc.T("Every package QuickPackage has seen installed, including removed ones");
    public string SearchPlaceholder => Loc.T("Filter software…");
    public string BackendLabel => Loc.T("Backend");
    public string StateLabel => Loc.T("State");
    public string SortLabel => Loc.T("Sort by");
    public string EmptyText => Loc.T("No software history yet.");
    public string SelectHint => Loc.T("Select software to see its remembered details.");
    public string VersionHistoryHeader => Loc.T("Version history");
    public string NoVersionsText => Loc.T("No versions recorded.");
    public string CloseText => Loc.T("Close");
    public string VersionHeader => Loc.T("Version");
    public string FirstSeenHeader => Loc.T("First seen");
    public string LastSeenHeader => Loc.T("Last seen");

    partial void OnSelectedEntryChanged(SoftwareHistoryItemViewModel? value)
        => RebuildDetail(value);

    partial void OnSelectedBackendFilterChanged(OptionItem? value) => Apply();

    partial void OnSelectedStateFilterChanged(OptionItem? value) => Apply();

    partial void OnSelectedSortOptionChanged(OptionItem? value) => Apply();

    partial void OnSearchTextChanged(string value) => Apply();

    private void Apply()
    {
        var search = SearchText.Trim();
        var backend = SelectedBackendFilter?.Value ?? "all";
        var state = SelectedStateFilter?.Value ?? "all";
        var sort = SelectedSortOption?.Value ?? "name";

        var filtered = new List<SoftwareHistoryItemViewModel>(_all.Count);
        foreach (var item in _all)
        {
            if (backend != "all" && item.Entry.Backend.ToString() != backend)
                continue;
            if (state == "installed" && !item.Entry.Installed)
                continue;
            if (state == "uninstalled"
                && (item.Entry.Installed || !item.Entry.StateConfirmed))
            {
                continue;
            }
            if (state == "unknown" && item.Entry.StateConfirmed)
                continue;
            if (search.Length > 0 && !Matches(item, search))
                continue;
            filtered.Add(item);
        }

        filtered.Sort((left, right) => sort switch
        {
            "lastseen" => right.Entry.LastSeen.CompareTo(left.Entry.LastSeen),
            "lastinstalled" => (right.Entry.LastInstalled ?? DateTimeOffset.MinValue)
                .CompareTo(left.Entry.LastInstalled ?? DateTimeOffset.MinValue),
            "lastremoved" => (right.Entry.LastRemoved ?? DateTimeOffset.MinValue)
                .CompareTo(left.Entry.LastRemoved ?? DateTimeOffset.MinValue),
            _ => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase),
        });

        Entries.Clear();
        foreach (var item in filtered)
            Entries.Add(item);

        HasEntries = Entries.Count > 0;
        var installed = _all.Count(item => item.Entry.Installed);
        var uninstalled = _all.Count(item =>
            item.Entry.StateConfirmed && !item.Entry.Installed);
        var unknown = _all.Count(item => !item.Entry.StateConfirmed);
        CountText = Loc.T(
            "%1 packages · %2 installed · %3 uninstalled · %4 unknown",
            _all.Count, installed, uninstalled, unknown);

        if (SelectedEntry is null || !Entries.Contains(SelectedEntry))
            SelectedEntry = Entries.FirstOrDefault();
    }

    private static bool Matches(SoftwareHistoryItemViewModel item, string search)
    {
        static bool Contains(string value, string search)
            => value.Length > 0 && value.Contains(search, StringComparison.OrdinalIgnoreCase);
        var entry = item.Entry;
        return Contains(entry.Name, search)
            || Contains(entry.PackageId, search)
            || Contains(entry.Description, search)
            || Contains(entry.Origin, search)
            || Contains(entry.Groups, search)
            || Contains(item.TagsText, search);
    }

    private void RebuildDetail(SoftwareHistoryItemViewModel? item)
    {
        DetailFields.Clear();
        Versions.Clear();
        HasSelection = item is not null;
        HasVersions = false;
        if (item is null)
            return;

        var entry = item.Entry;
        void Add(string label, string value)
        {
            if (value.Length > 0)
                DetailFields.Add(DetailFieldViewModel.Plain(label, value));
        }

        if (entry.PackageId.Length > 0 && entry.PackageId != entry.Name)
            Add(Loc.T("Package ID"), entry.PackageId);
        Add(Loc.T("State"), item.StateText);
        if (!entry.StateConfirmed)
        {
            Add(Loc.T("Note"),
                Loc.T("Last seen in a snapshot; no live backend has confirmed the current state."));
        }
        Add(entry.Installed ? Loc.T("Installed version") : Loc.T("Last installed version"),
            entry.InstalledVersion);
        if (entry.LatestVersion.Length > 0
            && entry.LatestVersion != entry.InstalledVersion)
        {
            Add(Loc.T("Latest version"), entry.LatestVersion);
        }
        Add(Loc.T("Origin"), entry.Origin);
        Add(Loc.T("Architecture"), entry.Architecture);
        Add(Loc.T("Size"), entry.Size);
        Add(Loc.T("Download size"), entry.DownloadSize);
        Add(Loc.T("Install date"), HumanDate.Format(entry.InstallDate));
        if (entry.Backend is Backend.Pacman or Backend.Aur or Backend.Apt)
        {
            Add(Loc.T("Install reason"),
                entry.Explicit ? Loc.T("Explicitly installed") : Loc.T("Installed as a dependency"));
        }
        if (entry.Orphan)
            Add(Loc.T("Status"), Loc.T("Orphan"));
        Add(Loc.T("Licenses"), entry.Licenses);
        Add(Loc.T("Groups"), entry.Groups);
        if (entry.Url.Length > 0)
            DetailFields.Add(DetailFieldViewModel.Link(Loc.T("URL"), entry.Url));
        Add(Loc.T("First seen"), FormatDate(entry.FirstSeen));
        Add(Loc.T("Last seen"), FormatDate(entry.LastSeen));
        if (entry.LastInstalled is { } installed)
            Add(Loc.T("Last installed"), FormatDate(installed));
        if (entry.LastRemoved is { } removed)
            Add(Loc.T("Last removed"), FormatDate(removed));

        foreach (var version in entry.Versions.OrderByDescending(item => item.LastSeen))
        {
            Versions.Add(new SoftwareHistoryVersionViewModel
            {
                Version = version.Version,
                FirstSeenText = FormatDate(version.FirstSeen),
                LastSeenText = FormatDate(version.LastSeen),
            });
        }
        HasVersions = Versions.Count > 0;
    }

    private static string FormatDate(DateTimeOffset value)
        => value.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
}
