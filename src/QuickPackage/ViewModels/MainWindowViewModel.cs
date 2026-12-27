using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly Config _config;
    private readonly ProxySettings _proxy = new();
    private readonly PackageManager _manager = new();
    private readonly OnlineService _online;
    private readonly PackageCatalog _catalog;
    private readonly PackageTagStore _tagStore;
    private readonly List<PackageItemViewModel> _all = [];
    private readonly Dictionary<ChipKind, ChipViewModel> _chipByKind = [];
    private readonly Dictionary<string, SidebarItemViewModel> _sidebarItems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _descriptionCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FlatpakDetails> _flatpakDetailsCache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _flatpakDetailsLoading = new(StringComparer.Ordinal);
    private bool _checkUpdatesOnStart;
    private readonly ConcurrentQueue<Action> _pendingLog = new();
    private readonly Dictionary<long, LogItemViewModel> _commandsByActivity = [];
    private readonly Dictionary<long, string> _activeCommands = [];
    private string _languageSetting = "system";
    private int _logFlushScheduled;
    private bool _logDirty;

    private const int MaxLogItems = 40;
    private const double MinLogPanelHeight = 90;
    private const double MaxLogPanelHeight = 600;

    /// <summary>Backends that are not part of the main pacman/AUR scope.</summary>
    private static readonly Backend[] OtherBackends =
        [Backend.Flatpak, Backend.Cargo, Backend.Mise, Backend.Rustup, Backend.Fvm];

    private Dictionary<Backend, Dictionary<string, string>> _updates = [];
    private bool _updatesLoaded;
    private int _scopedUpdateCount;
    private bool _suppressChipEvents;
    private Backend? _activeBackend;
    private ChipKind _selectedChip = ChipKind.All;
    private CancellationTokenSource? _operationCts;
    private CancellationTokenSource? _remoteSearchCts;

    // Detail-pane navigation history (dependency links and list selections).
    private readonly List<PackageItemViewModel> _navigation = [];
    private int _navigationIndex = -1;
    private bool _suppressNavigation;

    private bool _pacmanEnabled = true;
    private bool _aurEnabled = true;
    private bool _aptEnabled;
    private bool _flatpakEnabled = true;
    private bool _cargoEnabled = true;
    private bool _miseEnabled;
    private bool _rustupEnabled;
    private bool _fvmEnabled;
    private bool _showBuildAgeTag = true;
    private bool _showDesktopAppTag = true;
    private bool _showLanguageTags = true;
    private bool _enableRepoNewFilter = true;
    private bool _enableFullAur = true;
    private IReadOnlyList<AurIndexEntry> _aurIndexEntries = [];
    private Task? _aurIndexTask;
    private CancellationTokenSource? _aurIndexCts;
    private int _aurIndexGeneration;
    private DesktopAppIndex _desktopApps = DesktopAppIndex.Empty;
    private readonly RepoPackageIndex _repoNewIndex;
    private HashSet<string>? _repoBaselineNames;
    private HashSet<string>? _repoBaselineSeenNames;
    private readonly HashSet<string> _repoBaselineRepos = new(StringComparer.OrdinalIgnoreCase);
    private bool _repoBaselineLoaded;
    private bool _repoBaselineLoading;
    private bool _repoBaselineFailed;
    private bool _disposed;
    private CancellationTokenSource? _repoBaselineCts;
    private int _repoBaselineGeneration;

    /// <summary>The Arch Linux Archive only carries x86_64 repositories.</summary>
    private static bool SupportsRepoBaseline
        => RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private readonly HashSet<string> _ignoredPackages = new(StringComparer.Ordinal);
    private readonly ObservableCollection<string> _searchHistory = [];

    public MainWindowViewModel(IDialogService dialogs)
    {
        _dialogs = dialogs;
        _config = Config.Load();
        _proxy.Load(_config);
        _online = new OnlineService(_proxy);
        _catalog = PackageCatalogStore.Load();
        _tagStore = PackageTagStore.Load();
        _repoNewIndex = RepoPackageIndex.Load();
        // Existing snapshots are a safe source of historical packages with a
        // known backend, so seed the catalogue before the first live refresh.
        if (PackageCatalogMerger.SeedFromSnapshots(_catalog, SnapshotStore.Load()))
            PackageCatalogStore.Save(_catalog);

        // Sudo needs a password when no ticket is cached; the manager asks
        // back through this callback so the prompt lives in the UI.
        _manager.SetPasswordProvider(AskSudoPasswordAsync);

        _checkUpdatesOnStart = _config.GetBool("General", "CheckUpdatesOnStart", true);
        _showBuildAgeTag = _config.GetBool("General", "ShowBuildAgeTag", true);
        _showDesktopAppTag = _config.GetBool("General", "ShowDesktopAppTag", true);
        _showLanguageTags = _config.GetBool("General", "ShowLanguageTags", true);
        _enableRepoNewFilter = _config.GetBool("General", "EnableRepoNewFilter", true);
        _enableFullAur = _config.GetBool("General", "EnableFullAur", true);
        _languageSetting = _config.GetString("General", "Language", "system");
        LoadBackendSettings();
        LoadIgnoredPackages();
        ApplyBackendSettings();
        RefreshBackendHealth();

        _isLogExpanded = _config.GetBool("General", "LogPanelExpanded", false);
        _isLogDetailed = _config.GetBool("General", "LogDetails", true);
        _isSidebarCollapsed = _config.GetBool("General", "SidebarCollapsed", false);
        _logPanelHeight = Math.Clamp(
            _config.GetInt("General", "LogPanelHeight", 170), (int)MinLogPanelHeight, (int)MaxLogPanelHeight);
        _contentSplitRatio = LoadContentSplitRatio();
        _sidebarWidth = LoadSidebarWidth();

        _manager.Message += OnManagerMessage;
        CommandActivity.Started += OnCommandStarted;
        CommandActivity.Output += OnCommandOutput;
        CommandActivity.Finished += OnCommandFinished;

        L = new LocStrings();
        _allOriginsLabel = Loc.T("All origins");
        _suppressOriginChange = true;
        SelectedOrigin = _allOriginsLabel;
        _suppressOriginChange = false;
        StatusMessage = Loc.T("Ready");
        AppImages = new AppImagesViewModel(
            new AppImageManager(), _tagStore, ShowTagEditorAsync);
        AppImages.InstalledSetChanged += MergeAppImagesAfterChange;
        AppImages.TagsChanged += RefreshGlobalTags;
        MaintenanceCache = new CacheViewModel(_manager, refreshOnCreate: false);
        MaintenanceHistory = new HistoryViewModel(SystemBackend, _tagStore);
        MaintenanceNews = new NewsViewModel(_online, _config, refreshOnCreate: false);
        MaintenanceMirrors = new MirrorStatusViewModel(_online, refreshOnCreate: false);
        BuildChips();
        BuildSortOptions();
        BuildReasonOptions();
        BuildTagOptions();
        BuildRepoNewOptions();
        BuildSidebar();
        LoadSearchHistory();
        RefreshBackendUi();
        UpdateCounters();
        // The footer mirrors the visible rows, so keep it in sync even when a
        // batch operation removes rows without re-running the full filter.
        Packages.CollectionChanged += (_, _) =>
            OnPropertyChanged(nameof(VisibleCountText));
    }

    private void OnManagerMessage(string message)
    {
        AddLog(() =>
        {
            LogItems.Add(LogItemViewModel.CreateInfo(message));
            TrimLog();
            _logDirty = true;
        });
        Dispatcher.UIThread.Post(() => StatusMessage = message);
    }

    public LocStrings L { get; }

    /// <summary>
    /// Inline AppImage manager. AppImages are a special backend scope with
    /// their own list instead of the package-manager list.
    /// </summary>
    public AppImagesViewModel AppImages { get; }

    /// <summary>Inline software history centre, built on first use.</summary>
    public SoftwareHistoryViewModel? SoftwareHistoryPage { get; private set; }

    /// <summary>Inline snapshot manager, built on first use.</summary>
    public SnapshotsViewModel? SnapshotsPage { get; private set; }

    /// <summary>The system package manager in use on this machine (pacman or APT).</summary>
    public Backend SystemBackend => _manager.SystemBackend;

    public bool IsAptSystem => SystemBackend == Backend.Apt;

    /// <summary>
    /// Arch news applies to Arch Linux and its derivatives. The real pacman
    /// database check keeps an unrelated executable named pacman (the game
    /// packaged by Debian) from exposing Arch-only tools.
    /// </summary>
    public bool ShowArchNews => SystemBackend == Backend.Pacman
        && SystemInfo.HasPacmanManager;

    /// <summary>
    /// The mirror status feed only describes Arch Linux mirrors. Derivatives
    /// such as Manjaro and CachyOS use their own mirror sets, so the entry is
    /// hidden unless the configured mirrorlist points at Arch mirrors.
    /// </summary>
    public bool ShowMirrorStatus => ShowArchNews
        && (SystemInfo.IsArch || SystemInfo.UsesArchMirrors);

    /// <summary>File picker patterns for the active system package manager.</summary>
    public bool UsesDebPackages => IsAptSystem;

    public BulkObservableCollection<PackageItemViewModel> Packages { get; } = [];

    public ObservableCollection<ChipViewModel> Chips { get; } = [];

    public ObservableCollection<SidebarItemViewModel> PackageNavItems { get; } = [];

    /// <summary>Isolated scopes for Flatpak, cargo and the toolchain backends.</summary>
    public ObservableCollection<SidebarItemViewModel> BackendNavItems { get; } = [];

    public ObservableCollection<SidebarItemViewModel> ToolNavItems { get; } = [];

    public ObservableCollection<DetailFieldViewModel> DetailFields { get; } = [];

    public ObservableCollection<PackageTagViewModel> SelectedTags { get; } = [];

    [ObservableProperty]
    private bool _hasSelectedTags;

    [ObservableProperty]
    private bool _isSelectedFavorite;

    public string FavoriteToggleText => IsSelectedFavorite
        ? Loc.T("Remove from favorites")
        : Loc.T("Add to favorites");

    partial void OnIsSelectedFavoriteChanged(bool value)
        => OnPropertyChanged(nameof(FavoriteToggleText));

    public ObservableCollection<DependencyViewModel> ForwardDependencies { get; } = [];

    public ObservableCollection<DependencyViewModel> ReverseDependencies { get; } = [];

    public ObservableCollection<LogItemViewModel> LogItems { get; } = [];

    /// <summary>Raised after a batch of log changes has been applied on the UI thread.</summary>
    public event Action? LogUpdated;

    /// <summary>Raised when navigation needs the list to reveal a package.</summary>
    public event Action<PackageItemViewModel>? PackageNavigationRequested;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _groupFilter = string.Empty;

    public bool HasGroupFilter => GroupFilter.Length > 0;

    public string GroupFilterText => HasGroupFilter
        ? Loc.T("Group: %1", GroupFilter) + "  ✕"
        : string.Empty;

    [ObservableProperty]
    private bool _showUpdatesOnly;

    [ObservableProperty]
    private bool _showOrphansOnly;

    /// <summary>Shows checkboxes on every visible row for batch install/remove.</summary>
    [ObservableProperty]
    private bool _isSelectionMode;

    [ObservableProperty]
    private bool _isSearchingRemote;

    private bool SearchAurInScope => _aurEnabled
        && _activeBackend == Backend.Aur
        && SystemBackend == Backend.Pacman;
    private bool SearchFlatpakInScope => _flatpakEnabled && _activeBackend == Backend.Flatpak;

    private bool SearchCratesInScope => _cargoEnabled && _activeBackend == Backend.Cargo;

    public bool ShowSearchAur => SearchAurInScope;

    public bool ShowSearchFlatpak => SearchFlatpakInScope;

    public bool ShowSearchCrates => SearchCratesInScope;

    public bool CanSearchAur =>
        SearchAurInScope && !IsBusy && !IsSearchingRemote
        && SearchText.Trim().Length >= 2;

    public bool CanSearchFlatpak =>
        SearchFlatpakInScope && !IsBusy && !IsSearchingRemote
        && SearchText.Trim().Length >= 2;

    public bool CanSearchCrates =>
        SearchCratesInScope && !IsBusy && !IsSearchingRemote
        && SearchText.Trim().Length >= 2;

    public bool CanSearchOnline =>
        (CanSearchAur || CanSearchFlatpak || CanSearchCrates);

    private void NotifySearchAvailability()
    {
        OnPropertyChanged(nameof(ShowSearchAur));
        OnPropertyChanged(nameof(ShowSearchFlatpak));
        OnPropertyChanged(nameof(ShowSearchCrates));
        OnPropertyChanged(nameof(CanSearchAur));
        OnPropertyChanged(nameof(CanSearchFlatpak));
        OnPropertyChanged(nameof(CanSearchCrates));
        OnPropertyChanged(nameof(CanSearchOnline));
    }

    [ObservableProperty]
    private PackageItemViewModel? _selectedPackage;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _hasProgress;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private string _selectionText = string.Empty;

    [ObservableProperty]
    private string _updatesChipText = string.Empty;

    [ObservableProperty]
    private string _updateSelectedText = string.Empty;

    [ObservableProperty]
    private string _removeSelectedText = string.Empty;

    [ObservableProperty]
    private string _installSelectedText = string.Empty;

    [ObservableProperty]
    private string _uninstallSelectedText = string.Empty;

    [ObservableProperty]
    private bool _hasInstallSelection;

    [ObservableProperty]
    private bool _hasUninstallSelection;

    [ObservableProperty]
    private string _orphansChipText = string.Empty;

    [ObservableProperty]
    private bool _hasOrphans;

    [ObservableProperty]
    private bool _hasUpdates;

    [ObservableProperty]
    private bool _hasAnyUpdates;

    [ObservableProperty]
    private string _updateAllText = string.Empty;

    [ObservableProperty]
    private bool _hasSelection;

    [ObservableProperty]
    private string _detailDescription = string.Empty;

    [ObservableProperty]
    private bool _hasDetailDescription;

    [ObservableProperty]
    private bool _isPackageSelected;

    [ObservableProperty]
    private bool _canInstallSelectedPackage;

    [ObservableProperty]
    private bool _canUpdateSelectedPackage;

    [ObservableProperty]
    private bool _canUninstallSelectedPackage;

    [ObservableProperty]
    private bool _canMakeExplicit;

    [ObservableProperty]
    private bool _canMakeDependency;

    [ObservableProperty]
    private bool _canShowPackageFiles;

    [ObservableProperty]
    private bool _canShowFlatpakPermissions;

    [ObservableProperty]
    private bool _canToggleIgnore;

    [ObservableProperty]
    private bool _canDownload;

    [ObservableProperty]
    private bool _canReinstall;

    [ObservableProperty]
    private bool _canDowngrade;

    [ObservableProperty]
    private bool _canShowDependencyTree;

    [ObservableProperty]
    private string _ignoreMenuText = string.Empty;

    public bool CanMoreActions =>
        CanMakeExplicit || CanMakeDependency || CanShowPackageFiles || CanToggleIgnore
        || CanDownload || CanReinstall || CanDowngrade || CanShowDependencyTree
        || CanShowFlatpakPermissions;

    partial void OnCanMakeExplicitChanged(bool value)
        => OnPropertyChanged(nameof(CanMoreActions));

    partial void OnCanMakeDependencyChanged(bool value)
        => OnPropertyChanged(nameof(CanMoreActions));

    partial void OnCanShowPackageFilesChanged(bool value)
        => OnPropertyChanged(nameof(CanMoreActions));

    partial void OnCanShowFlatpakPermissionsChanged(bool value)
        => OnPropertyChanged(nameof(CanMoreActions));

    partial void OnCanToggleIgnoreChanged(bool value)
        => OnPropertyChanged(nameof(CanMoreActions));

    partial void OnCanDownloadChanged(bool value)
        => OnPropertyChanged(nameof(CanMoreActions));

    partial void OnCanReinstallChanged(bool value)
        => OnPropertyChanged(nameof(CanMoreActions));

    partial void OnCanDowngradeChanged(bool value)
        => OnPropertyChanged(nameof(CanMoreActions));

    partial void OnCanShowDependencyTreeChanged(bool value)
        => OnPropertyChanged(nameof(CanMoreActions));

    [ObservableProperty]
    private bool _isInstalledSelectedPackage;

    [ObservableProperty]
    private bool _hasBackendIssues;

    [ObservableProperty]
    private string _backendIssueText = string.Empty;

    [ObservableProperty]
    private bool _isLogExpanded;

    [ObservableProperty]
    private bool _isLogDetailed = true;

    [ObservableProperty]
    private double _logPanelHeight = 170;

    private double _contentSplitRatio = 2.0 / 3.0;
    private const double MinSidebarWidth = 150;
    private const double MaxSidebarWidth = 360;
    private double _sidebarWidth = 208;

    public bool RememberWindowSize
        => _config.GetBool("General", "RememberWindowSize", true);

    /// <summary>
    /// Reads the last normal window size. Zero means no usable saved size;
    /// the view falls back to its default when the value cannot be restored.
    /// </summary>
    public (int Width, int Height) LoadWindowSize()
        => (_config.GetInt("General", "WindowWidth", 0),
            _config.GetInt("General", "WindowHeight", 0));

    public void SaveWindowSize(double width, double height)
    {
        _config.Set("General", "WindowWidth", (int)Math.Round(width));
        _config.Set("General", "WindowHeight", (int)Math.Round(height));
        _config.Save();
    }

    private double LoadSidebarWidth()
    {
        var width = _config.GetInt("General", "SidebarWidth", 208);
        return width is >= (int)MinSidebarWidth and <= (int)MaxSidebarWidth
            ? width
            : 208;
    }

    /// <summary>Fraction of the master/detail width given to the package list.</summary>
    public double ContentSplitRatio => _contentSplitRatio;

    /// <summary>
    /// Starts at a 2:1 list/detail split. Older builds defaulted to 60%
    /// (3:2) and briefly to 50% (1:1); migrate those untouched defaults once
    /// so existing installs pick up the new layout, while leaving a width the
    /// user actually dragged alone.
    /// </summary>
    private double LoadContentSplitRatio()
    {
        var percent = _config.GetInt("General", "SplitRatioPercent", 67);
        if (_config.GetInt("General", "SplitLayoutVersion", 0) < 2)
        {
            if (percent is 50 or 60)
                percent = 67;
            _config.Set("General", "SplitRatioPercent", percent);
            _config.Set("General", "SplitLayoutVersion", 2);
        }
        return Math.Clamp(percent, 30, 70) / 100.0;
    }

    public void SaveContentSplitRatio(double ratio)
    {
        _contentSplitRatio = Math.Clamp(ratio, 0.3, 0.7);
        _config.Set("General", "SplitRatioPercent",
            (int)Math.Round(_contentSplitRatio * 100));
        _config.Save();
    }

    [ObservableProperty]
    private string _currentCommand = string.Empty;

    [ObservableProperty]
    private LogItemViewModel? _logContext;

    public bool IsNotBusy => !IsBusy;

    /// <summary>Single-line footer: the live command while busy, otherwise the last status.</summary>
    public string FooterText => CurrentCommand.Length > 0 ? CurrentCommand : StatusMessage;

    public string LogChevron => IsLogExpanded ? "▾" : "▸";

    public bool ShowLogContext => IsLogDetailed && LogContext is not null;

    public bool CanBulkUpdate => HasSelection && !IsBusy;

    public bool CanBulkInstall => HasInstallSelection && !IsBusy;

    public bool CanBulkUninstall => HasUninstallSelection && !IsBusy;

    public bool ShowBulkInstall => IsSelectionMode && HasInstallSelection;

    public bool ShowBulkUninstall => IsSelectionMode && HasUninstallSelection;

    public bool ShowActionBar => IsSelectionMode || ShowUpdatesOnly || ShowOrphansOnly;

    public bool ShowUpdateAction => ShowUpdatesOnly && !IsSelectionMode;

    public bool ShowOrphanAction => ShowOrphansOnly && !IsSelectionMode;

    public string SelectModeText => IsSelectionMode
        ? Loc.T("Exit selection")
        : Loc.T("Select");

    public bool HasActiveFilters =>
        SearchText.Length > 0
        || GroupFilter.Length > 0
        || ShowUpdatesOnly
        || ShowOrphansOnly
        || IsSelectionMode
        || (_activeBackend is null && _installState != InstallStateFilter.Installed)
        || ReasonFilterValue != "any"
        || RepoNewFilterValue != "any"
        || AurNewFilterValue != "any"
        || TagFilterValue.Length > 0
        || HasOriginFilter;

    [ObservableProperty]
    private string _actionBarText = string.Empty;

    [ObservableProperty]
    private int _selectedCount;

    private void NotifyFilterState()
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(ShowActionBar));
        OnPropertyChanged(nameof(ShowUpdateAction));
        OnPropertyChanged(nameof(ShowOrphanAction));
        OnPropertyChanged(nameof(SelectModeText));
    }

    private void UpdateActionBar()
    {
        NotifyFilterState();
        ActionBarText = IsSelectionMode
            ? Loc.T("Selected: %1", SelectedCount)
            : ShowUpdatesOnly
                ? UpdatesChipText
                : ShowOrphansOnly ? OrphansChipText : string.Empty;
    }

    [RelayCommand]
    private void ClearFilters()
    {
        if (SearchText.Length > 0)
            SearchText = string.Empty;
        if (GroupFilter.Length > 0)
            GroupFilter = string.Empty;
        if (ShowUpdatesOnly)
            ShowUpdatesOnly = false;
        if (ShowOrphansOnly)
            ShowOrphansOnly = false;
        if (_activeBackend is null && _installState != InstallStateFilter.Installed)
            SetInstallState(InstallStateFilter.Installed);
        if (!string.Equals(SelectedOrigin, _allOriginsLabel, StringComparison.Ordinal))
            SelectedOrigin = _allOriginsLabel;
        if (IsSelectionMode)
            IsSelectionMode = false;
        if (TagFilterValue.Length > 0 && TagOptions.Count > 0)
            SelectedTagOption = TagOptions[0];
        _suppressReasonChange = true;
        SelectedReasonOption = ReasonOptions[0];
        _suppressReasonChange = false;
        _suppressRepoNewChange = true;
        SelectedRepoNewOption = RepoNewOptions[0];
        _suppressRepoNewChange = false;
        ResetAurNewFilter();
        SelectChip(ChipKind.All);
        UpdateActionBar();
        UpdateSidebarState();
    }

    [ObservableProperty]
    private bool _isSidebarCollapsed;

    public bool ShowSidebarLabels => !IsSidebarCollapsed;

    public bool ShowSidebarResize => !IsSidebarCollapsed;

    public double SidebarWidth => IsSidebarCollapsed ? 60 : _sidebarWidth;

    public string SidebarToggleText => IsSidebarCollapsed ? "»" : "«";

    public string SidebarToggleTip => IsSidebarCollapsed
        ? Loc.T("Expand sidebar")
        : Loc.T("Collapse sidebar");

    partial void OnIsSidebarCollapsedChanged(bool value)
    {
        _config.Set("General", "SidebarCollapsed", value);
        _config.Save();
        foreach (var item in PackageNavItems)
            item.ShowLabels = !value;
        foreach (var item in BackendNavItems)
            item.ShowLabels = !value;
        foreach (var item in ToolNavItems)
            item.ShowLabels = !value;
        OnPropertyChanged(nameof(ShowSidebarLabels));
        OnPropertyChanged(nameof(ShowSidebarResize));
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(SidebarToggleText));
        OnPropertyChanged(nameof(SidebarToggleTip));
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    /// <summary>Drags the sidebar edge while keeping enough room for content.</summary>
    public void ResizeSidebar(double delta, double windowWidth)
    {
        var width = Math.Clamp(
            _sidebarWidth + delta, MinSidebarWidth, MaximumSidebarWidth(windowWidth));
        if (Math.Abs(width - _sidebarWidth) < 0.5)
            return;
        _sidebarWidth = width;
        OnPropertyChanged(nameof(SidebarWidth));
    }

    /// <summary>
    /// Keeps a saved sidebar width from squeezing the package list below its
    /// minimum after the window was restored at a smaller size.
    /// </summary>
    public void ClampSidebarWidth(double windowWidth)
    {
        var maximum = MaximumSidebarWidth(windowWidth);
        if (_sidebarWidth <= maximum)
            return;
        _sidebarWidth = maximum;
        OnPropertyChanged(nameof(SidebarWidth));
    }

    private static double MaximumSidebarWidth(double windowWidth)
        => Math.Min(
            MaxSidebarWidth, Math.Max(MinSidebarWidth, windowWidth - 740));

    public void SaveSidebarWidth()
    {
        _config.Set("General", "SidebarWidth", (int)Math.Round(_sidebarWidth));
        _config.Save();
    }

    private void BuildSidebar()
    {
        // Browse scopes first, then the derived update view. The main package
        // scope is pacman and AUR only; every other backend gets its own entry
        // below.
        AddSidebarItem(PackageNavItems, "all", "▦", "All packages",
            new RelayCommand(() => SelectPackagesSection("all")));
        AddSidebarItem(PackageNavItems, "installed", "✓", "Installed",
            new RelayCommand(() => SelectPackagesSection("installed")));
        AddSidebarItem(PackageNavItems, "not-installed", "○", "Not installed",
            new RelayCommand(() => SelectPackagesSection("not-installed")));
        // AUR is its own browse scope: the repository scopes above are pacman
        // only, while Installed still includes installed AUR packages.
        AddSidebarItem(PackageNavItems, "aur", "◍", "AUR",
            new RelayCommand(SelectAurSection), packageBackend: Backend.Aur);
        AddSidebarItem(PackageNavItems, "updates", "↑", "Updates",
            new RelayCommand(() => SelectPackagesSection("updates")));

        BuildBackendNavItems();

        // Universal tools first; the entries below the divider depend on the
        // system package manager or the distribution.
        AddSidebarItem(ToolNavItems, "maintenance", "⚒", "System maintenance",
            ShowMaintenanceCommand);
        AddSidebarItem(ToolNavItems, "software-history", "◷", "Software history center",
            SoftwareHistoryCommand);
        AddSidebarItem(ToolNavItems, "snapshots", "◈", "Snapshots", SnapshotsCommand);
        UpdateSidebarState();
    }

    /// <summary>
    /// Each enabled non-core backend is an independent navigation scope, so its
    /// packages never mix with the pacman/AUR list or with another backend.
    /// </summary>
    private void BuildBackendNavItems()
    {
        BackendNavItems.Clear();
        foreach (var backend in OtherBackends)
        {
            if (!IsOtherBackendEnabled(backend))
                continue;
            var target = backend;
            AddSidebarItem(BackendNavItems, BackendKey(backend), BackendGlyph(backend),
                BackendInfo.NameKey(backend),
                new RelayCommand(() => SelectBackendSection(target)),
                packageBackend: backend);
        }

        // AppImages are not a package manager, but they are managed in the
        // same place as the other backends: selecting the entry shows the
        // inline manager instead of opening a separate window.
        AddSidebarItem(BackendNavItems, BackendKey(Backend.AppImage), "◉",
            BackendInfo.NameKey(Backend.AppImage),
            ShowAppImagesCommand, packageBackend: Backend.AppImage);
        OnPropertyChanged(nameof(ShowBackendSources));
        UpdateSidebarState();
    }

    private static string BackendKey(Backend backend) => "backend:" + backend;

    private static string BackendGlyph(Backend backend) => backend switch
    {
        Backend.Flatpak => "⬢",
        Backend.Cargo => "▣",
        Backend.Mise => "◆",
        Backend.Rustup => "⚙",
        Backend.Fvm => "❖",
        _ => "▦",
    };

    private bool IsOtherBackendEnabled(Backend backend) => backend switch
    {
        // AUR is an isolated browse scope too, but it lives with the package
        // scopes instead of the other-backends group.
        Backend.Aur => _aurEnabled && SystemBackend == Backend.Pacman,
        Backend.Flatpak => _flatpakEnabled,
        Backend.Cargo => _cargoEnabled,
        Backend.Mise => _miseEnabled,
        Backend.Rustup => _rustupEnabled,
        Backend.Fvm => _fvmEnabled,
        _ => false,
    };

    public bool ShowBackendSources => BackendNavItems.Count > 0;

    private void AddSidebarItem(ObservableCollection<SidebarItemViewModel> target,
        string key, string glyph, string labelKey, ICommand? command,
        bool separatorBefore = false, Backend? packageBackend = null)
    {
        var item = new SidebarItemViewModel(key, glyph, labelKey, command, separatorBefore,
            packageBackend)
        {
            ShowLabels = ShowSidebarLabels,
        };
        target.Add(item);
        _sidebarItems[key] = item;
    }

    /// <summary>Set while a sidebar section rewrites several filters at once.</summary>
    private bool _suppressSectionEvents;
    private Backend? _chipSystem;
    private bool _chipAur;

    /// <summary>Opens the AUR scope and starts loading the full index if needed.</summary>
    private void SelectAurSection()
    {
        SelectBackendSection(Backend.Aur);
        _ = EnsureAurIndexAsync();
    }

    /// <summary>
    /// Sidebar sections are exclusive navigation entries, never toggles:
    /// picking one always replaces the previous filter. Update and orphan
    /// views are scopes of installed packages; Not installed is an
    /// independent scope and switches directly without disabling anything.
    /// </summary>
    private void SelectPackagesSection(string section)
    {
        var state = section switch
        {
            "installed" or "updates" or "orphans" => InstallStateFilter.Installed,
            "not-installed" => InstallStateFilter.NotInstalled,
            _ => InstallStateFilter.All,
        };

        ApplySection(state, updates: section == "updates", orphans: section == "orphans");
    }

    /// <summary>
    /// Applies one navigation section in a single pass so intermediate filter
    /// combinations (for example updates still on while switching to Not
    /// installed) never reach the list or the sidebar.
    /// </summary>
    private void ApplySection(InstallStateFilter state, bool updates, bool orphans)
    {
        CancelRemoteSearch();
        RemoveAllRemoteResults();
        var stateChanged = _installState != state;
        var scopeChanged = _activeBackend is not null;
        var leavingAur = _activeBackend == Backend.Aur;
        ResetAurNewFilter();
        _activeBackend = null;
        ClearInlineScopes();
        if (leavingAur)
        {
            RefreshSortOptionLabels();
            ApplySortSuppressed(_sortBeforeAur, _sortDescendingBeforeAur);
        }
        _suppressSectionEvents = true;
        _installState = state;
        // "New in repository" is about discovering packages that are not
        // installed yet, so the installed scope neither shows nor keeps it.
        if (state == InstallStateFilter.Installed && RepoNewFilterValue != "any")
        {
            _suppressRepoNewChange = true;
            SelectedRepoNewOption = RepoNewOptions[0];
            _suppressRepoNewChange = false;
        }
        ShowUpdatesOnly = updates;
        ShowOrphansOnly = orphans;
        _suppressSectionEvents = false;

        OnPropertyChanged(nameof(IsInstalledFilter));
        OnPropertyChanged(nameof(IsNotInstalledFilter));
        OnPropertyChanged(nameof(IsAllPackagesFilter));
        OnPropertyChanged(nameof(ShowRepoNewFilter));
        if (stateChanged || scopeChanged)
            RebuildOriginChips();
        SyncFilterSelection();
        ApplyFilter();
        UpdateCounters();
        UpdateSidebarState();
        NotifyFilterState();
        if (scopeChanged)
            NotifyScopeUi();
    }

    /// <summary>
    /// Switches to an isolated backend scope. The pacman/AUR chips, install
    /// reason and update/orphan sections do not carry over, so this view only
    /// ever lists the packages of the chosen backend.
    /// </summary>
    private void SelectBackendSection(Backend backend)
    {
        if (!IsOtherBackendEnabled(backend))
            return;

        var enteringAur = backend == Backend.Aur && _activeBackend != Backend.Aur;
        var leavingAur = _activeBackend == Backend.Aur && backend != Backend.Aur;
        if (backend != Backend.Aur)
            ResetAurNewFilter();
        if (enteringAur)
        {
            _sortBeforeAur = SelectedSortOption?.Value ?? "name";
            _sortDescendingBeforeAur = SortDescending;
        }

        CancelRemoteSearch();
        RemoveAllRemoteResults();
        _activeBackend = backend;
        ClearInlineScopes();
        _suppressSectionEvents = true;
        _installState = InstallStateFilter.All;
        ShowUpdatesOnly = false;
        ShowOrphansOnly = false;
        _suppressSectionEvents = false;

        _suppressChipEvents = true;
        _selectedChip = ChipKind.All;
        _suppressOriginChange = true;
        SelectedOrigin = _allOriginsLabel;
        _suppressOriginChange = false;
        _suppressChipEvents = false;
        SyncChipSelection();

        if (GroupFilter.Length > 0)
            GroupFilter = string.Empty;
        if (ReasonFilterValue != "any")
        {
            _suppressReasonChange = true;
            SelectedReasonOption = ReasonOptions.FirstOrDefault(option => option.Value == "any")
                ?? ReasonOptions.FirstOrDefault();
            _suppressReasonChange = false;
        }
        if (RepoNewFilterValue != "any")
        {
            _suppressRepoNewChange = true;
            SelectedRepoNewOption = RepoNewOptions.FirstOrDefault(
                    option => option.Value == "any")
                ?? RepoNewOptions.FirstOrDefault();
            _suppressRepoNewChange = false;
        }

        OnPropertyChanged(nameof(IsInstalledFilter));
        OnPropertyChanged(nameof(IsNotInstalledFilter));
        OnPropertyChanged(nameof(IsAllPackagesFilter));
        RefreshSortOptionLabels();
        if (enteringAur)
            ApplySortSuppressed("popularity", descending: true);
        else if (leavingAur)
            ApplySortSuppressed(_sortBeforeAur, _sortDescendingBeforeAur);
        RebuildOriginChips();
        SyncFilterSelection();
        ApplyFilter();
        UpdateCounters();
        UpdateSidebarState();
        NotifyFilterState();
        NotifyScopeUi();
    }

    private void NotifyScopeUi()
    {
        OnPropertyChanged(nameof(IsCoreScope));
        OnPropertyChanged(nameof(ShowSourceChips));
        OnPropertyChanged(nameof(ShowBackendScope));
        OnPropertyChanged(nameof(ActiveBackendName));
        OnPropertyChanged(nameof(ShowBackendHint));
        OnPropertyChanged(nameof(ShowReasonFilter));
        OnPropertyChanged(nameof(ShowRepoNewFilter));
        OnPropertyChanged(nameof(ShowAurNewFilter));
        OnPropertyChanged(nameof(HasOriginFilter));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(HasActiveFilters));
        NotifySearchAvailability();
    }

    public bool IsCoreScope => _activeBackend is null;

    /// <summary>
    /// The package list, its filters and the search bar are hidden on the
    /// inline tool pages and the inline AppImage manager.
    /// </summary>
    public bool ShowPackageUi =>
        !IsAppImageScope && !IsMaintenanceScope && !IsSoftwareHistoryScope && !IsSnapshotsScope;

    /// <summary>
    /// AppImages have their own inline manager instead of the package list,
    /// so the package scopes hide while this scope is active.
    /// </summary>
    [ObservableProperty]
    private bool _isAppImageScope;

    partial void OnIsAppImageScopeChanged(bool value)
    {
        UpdateSidebarState();
        OnPropertyChanged(nameof(ShowPackageUi));
    }

    [ObservableProperty]
    private bool _isSoftwareHistoryScope;

    partial void OnIsSoftwareHistoryScopeChanged(bool value)
    {
        UpdateSidebarState();
        OnPropertyChanged(nameof(ShowPackageUi));
    }

    [ObservableProperty]
    private bool _isSnapshotsScope;

    partial void OnIsSnapshotsScopeChanged(bool value)
    {
        UpdateSidebarState();
        OnPropertyChanged(nameof(ShowPackageUi));
    }

    /// <summary>Leaves every inline page so exactly one scope is active.</summary>
    private void ClearInlineScopes()
    {
        IsAppImageScope = false;
        IsMaintenanceScope = false;
        IsSoftwareHistoryScope = false;
        IsSnapshotsScope = false;
    }

    public bool ShowSourceChips => _activeBackend is null;

    public bool ShowBackendScope => _activeBackend is not null;

    public string ActiveBackendName => _activeBackend is { } backend
        ? BackendInfo.DisplayName(backend)
        : string.Empty;

    private void UpdateSidebarState()
    {
        if (_sidebarItems.Count == 0)
            return;

        var section = ShowUpdatesOnly ? "updates"
            : ShowOrphansOnly ? "orphans"
            : _installState switch
            {
                InstallStateFilter.Installed => "installed",
                InstallStateFilter.NotInstalled => "not-installed",
                _ => "all",
            };

        var toolScope = IsMaintenanceScope || IsSoftwareHistoryScope || IsSnapshotsScope;
        foreach (var item in PackageNavItems)
            item.IsActive = !toolScope && !IsAppImageScope
                && (_activeBackend is null
                    ? item.Key == section
                    : item.PackageBackend == _activeBackend);
        foreach (var item in BackendNavItems)
            item.IsActive = !toolScope
                && (IsAppImageScope
                    ? item.PackageBackend == Backend.AppImage
                    : item.PackageBackend == _activeBackend);
        if (_sidebarItems.TryGetValue("maintenance", out var maintenance))
            maintenance.IsActive = IsMaintenanceScope;
        if (_sidebarItems.TryGetValue("software-history", out var softwareHistory))
            softwareHistory.IsActive = IsSoftwareHistoryScope;
        if (_sidebarItems.TryGetValue("snapshots", out var snapshots))
            snapshots.IsActive = IsSnapshotsScope;
    }

    /// <summary>Menu shortcut for the Updates sidebar section.</summary>
    [RelayCommand]
    private void SelectUpdatesSection() => SelectPackagesSection("updates");

    private void RefreshSidebarLabels()
    {
        foreach (var item in PackageNavItems)
            item.RefreshLabel();
        foreach (var item in BackendNavItems)
            item.RefreshLabel();
        foreach (var item in ToolNavItems)
            item.RefreshLabel();
        OnPropertyChanged(nameof(SidebarToggleTip));
    }

    public bool CanGoBack => _navigationIndex > 0;

    public bool CanGoForward =>
        _navigationIndex >= 0 && _navigationIndex + 1 < _navigation.Count;

    [ObservableProperty]
    private bool _hasForwardDependencies;

    [ObservableProperty]
    private bool _hasReverseDependencies;

    public bool ShowBackendHint =>
        !_pacmanEnabled && !_aurEnabled && !_aptEnabled
        && !_flatpakEnabled && !_cargoEnabled
        && !_miseEnabled && !_rustupEnabled && !_fvmEnabled;

    public bool ShowEmpty => Packages.Count == 0 && !ShowBackendHint;

    /// <summary>The number of rows the current filters leave visible.</summary>
    public string VisibleCountText => Loc.T("%1 packages", Packages.Count);

    // ------------------------------------------------------- install / origin

    private InstallStateFilter _installState = InstallStateFilter.Installed;
    private string _allOriginsLabel = "All origins";
    private bool _suppressOriginChange;

    public ObservableCollection<OptionItem> SortOptions { get; } = [];

    public ObservableCollection<OptionItem> ReasonOptions { get; } = [];

    private bool _suppressReasonChange;

    [ObservableProperty]
    private OptionItem? _selectedReasonOption;

    /// <summary>
    /// Install reason is meaningful for every main-scope chip, including
    /// "All": that scope is still made of installed pacman/AUR packages.
    /// </summary>
    public bool ShowReasonFilter => _activeBackend is null;

    /// <summary>
    /// True while a repository/origin chip narrows the main scope. The origin
    /// chips share the backend chip row, so this is also what keeps the
    /// install-reason filter available for repository filters.
    /// </summary>
    public bool HasOriginFilter =>
        !string.Equals(SelectedOrigin, _allOriginsLabel, StringComparison.Ordinal);

    public string ReasonFilterValue => SelectedReasonOption?.Value ?? "any";

    partial void OnSelectedReasonOptionChanged(OptionItem? value)
    {
        if (_suppressReasonChange)
            return;
        if (value?.Value is "explicit" or "dependency"
            && _installState != InstallStateFilter.Installed)
        {
            SetInstallState(InstallStateFilter.Installed);
        }
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
    }

    private void BuildReasonOptions()
    {
        AddReasonOptions();
        _suppressReasonChange = true;
        SelectedReasonOption = ReasonOptions[0];
        _suppressReasonChange = false;
    }

    private void AddReasonOptions()
    {
        ReasonOptions.Add(new OptionItem { Value = "any", Label = Loc.T("Any reason") });
        ReasonOptions.Add(new OptionItem { Value = "explicit", Label = Loc.T("Explicit") });
        ReasonOptions.Add(new OptionItem { Value = "dependency", Label = Loc.T("Dependency") });
    }

    private void RefreshReasonOptionLabels()
    {
        var selected = ReasonFilterValue;
        _suppressReasonChange = true;
        ReasonOptions.Clear();
        AddReasonOptions();
        SelectedReasonOption = ReasonOptions.FirstOrDefault(
            option => option.Value == selected) ?? ReasonOptions[0];
        _suppressReasonChange = false;
    }

    // --------------------------------------------------------- new package filter

    public ObservableCollection<OptionItem> RepoNewOptions { get; } = [];

    [ObservableProperty]
    private OptionItem? _selectedRepoNewOption;

    private bool _suppressRepoNewChange;

    /// <summary>Independent "first submitted" window for the AUR scope.</summary>
    [ObservableProperty]
    private OptionItem? _selectedAurNewOption;

    private bool _suppressAurNewChange;

    public string AurNewFilterValue => SelectedAurNewOption?.Value ?? "any";

    public bool ShowAurNewFilter =>
        _enableFullAur
        && _activeBackend == Backend.Aur
        && _aurIndexEntries.Count > 0;

    /// <summary>
    /// Repository addition dates only make sense for the pacman/AUR scope.
    /// APT and the isolated backend lists hide this filter.
    /// </summary>
    public bool ShowRepoNewFilter =>
        _enableRepoNewFilter
        && _activeBackend is null
        && SystemBackend == Backend.Pacman
        && _installState != InstallStateFilter.Installed;

    public string RepoNewFilterValue => SelectedRepoNewOption?.Value ?? "any";

    partial void OnSelectedRepoNewOptionChanged(OptionItem? value)
    {
        if (_suppressRepoNewChange)
            return;
        if (value is { Value: not "any" })
            _repoBaselineFailed = false;
        EnsureRepoBaseline();
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
    }

    private void BuildRepoNewOptions()
    {
        AddRepoNewOptions();
        _suppressRepoNewChange = true;
        SelectedRepoNewOption = RepoNewOptions[0];
        _suppressRepoNewChange = false;
        _suppressAurNewChange = true;
        SelectedAurNewOption = RepoNewOptions[0];
        _suppressAurNewChange = false;
    }

    private void AddRepoNewOptions()
    {
        RepoNewOptions.Add(new OptionItem { Value = "any", Label = Loc.T("Any addition time") });
        RepoNewOptions.Add(new OptionItem { Value = "7", Label = Loc.T("New in the last 7 days") });
        RepoNewOptions.Add(new OptionItem { Value = "30", Label = Loc.T("New in the last 30 days") });
        RepoNewOptions.Add(new OptionItem { Value = "60", Label = Loc.T("New in the last 60 days") });
    }

    private void RefreshRepoNewOptionLabels()
    {
        var selected = RepoNewFilterValue;
        var aurSelected = AurNewFilterValue;
        _suppressRepoNewChange = true;
        _suppressAurNewChange = true;
        RepoNewOptions.Clear();
        AddRepoNewOptions();
        SelectedRepoNewOption = RepoNewOptions.FirstOrDefault(
            option => option.Value == selected) ?? RepoNewOptions[0];
        SelectedAurNewOption = RepoNewOptions.FirstOrDefault(
            option => option.Value == aurSelected) ?? RepoNewOptions[0];
        _suppressRepoNewChange = false;
        _suppressAurNewChange = false;
    }

    partial void OnSelectedAurNewOptionChanged(OptionItem? value)
    {
        if (_suppressAurNewChange)
            return;
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
    }

    /// <summary>
    /// AUR's FirstSubmitted timestamp is the equivalent of a repository
    /// addition date. Installed rows receive it when the archive is merged.
    /// </summary>
    private bool MatchesAurNew(PackageItemViewModel item)
    {
        var value = AurNewFilterValue;
        if (value == "any")
            return true;
        if (item.Model.Backend != Backend.Aur)
            return false;
        if (!int.TryParse(value, out var days))
            return true;
        if (item.Model.FirstSubmitted <= 0)
            return false;
        var added = DateTimeOffset.FromUnixTimeSeconds(item.Model.FirstSubmitted);
        return DateTimeOffset.Now - added <= TimeSpan.FromDays(days);
    }

    private void ResetAurNewFilter()
    {
        if (AurNewFilterValue == "any")
            return;
        _suppressAurNewChange = true;
        SelectedAurNewOption = RepoNewOptions.FirstOrDefault()
            ?? SelectedAurNewOption;
        _suppressAurNewChange = false;
    }

    /// <summary>
    /// Shows repository packages that were first observed inside the selected
    /// window. A snapshot of the repository from 60 days ago provides the
    /// authoritative "did not exist then" answer; the build date then
    /// separates a brand-new package from one added earlier in the window.
    /// The local first-seen index is the offline fallback.
    /// </summary>
    private bool MatchesRepoNew(PackageItemViewModel item)
    {
        var value = RepoNewFilterValue;
        if (value == "any" || !_enableRepoNewFilter)
            return true;
        if (item.Model.Backend != Backend.Pacman)
            return false;
        if (!int.TryParse(value, out var days))
            return true;

        var cutoff = DateTimeOffset.Now.AddDays(-days);
        var repo = item.Model.Origin;
        if (!RepoBaseline.IsSupportedRepository(repo))
            return false;
        if (_repoBaselineLoaded
            && _repoBaselineNames is not null
            && repo.Length > 0
            && _repoBaselineRepos.Contains(repo))
        {
            if (_repoBaselineNames.Contains(item.Model.Name))
                return false;
            // Everything absent from the 60-day snapshot was added inside
            // that window; shorter windows use the build date as a proxy.
            return days >= 60 || LocalFirstSeen(item) >= cutoff;
        }

        // While the snapshot downloads, an unfiltered list would be
        // misleading, so keep it empty until the result arrives.
        if (_repoBaselineLoading)
            return false;

        return _repoNewIndex.TryGetFirstSeen(item.Model.Name, out var firstSeen)
            && firstSeen >= cutoff;
    }

    private DateTimeOffset LocalFirstSeen(PackageItemViewModel item)
    {
        if (_repoNewIndex.TryGetFirstSeen(item.Model.Name, out var firstSeen))
            return firstSeen;
        return HumanDate.TryParse(item.Model.BuildDate, out var built)
            ? new DateTimeOffset(built)
            : DateTimeOffset.MinValue;
    }

    /// <summary>
    /// Starts downloading the 60-day repository snapshot the first time a
    /// "new packages" window is selected.
    /// </summary>
    private void EnsureRepoBaseline()
    {
        if (RepoNewFilterValue == "any"
            || !_enableRepoNewFilter
            || !SupportsRepoBaseline
            || !ShowRepoNewFilter
            || _repoBaselineLoading
            || _repoBaselineFailed)
        {
            return;
        }

        var currentNames = CurrentOfficialNames();
        if (_repoBaselineLoaded
            && _repoBaselineSeenNames is not null
            && currentNames.All(name => _repoBaselineSeenNames.Contains(name)))
        {
            return;
        }

        // New package names invalidate the cached baseline even within the
        // same session, so the next comparison uses a fresh reference date.
        _repoBaselineLoaded = false;
        _repoBaselineNames = null;
        _repoBaselineCts?.Cancel();
        var cts = new CancellationTokenSource();
        _repoBaselineCts = cts;
        var generation = ++_repoBaselineGeneration;
        _repoBaselineLoading = true;
        StatusMessage = Loc.T("Loading repository history…");
        _ = LoadRepoBaselineAsync(generation, cts);
    }

    private HashSet<string> CurrentOfficialNames()
        => _all
            .Where(item => item.Model.Backend == Backend.Pacman
                && item.Model.Origin.Length > 0
                && RepoBaseline.IsSupportedRepository(item.Model.Origin))
            .Select(item => item.Model.Name)
            .ToHashSet(StringComparer.Ordinal);

    private async Task LoadRepoBaselineAsync(
        int generation, CancellationTokenSource cts)
    {
        var token = cts.Token;
        var repositories = _all
            .Where(item => item.Model.Backend == Backend.Pacman)
            .Select(item => item.Model.Origin)
            .Where(origin => RepoBaseline.IsSupportedRepository(origin))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(origin => origin, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (repositories.Count == 0)
        {
            // No package list yet; a later refresh retries the download.
            if (generation == _repoBaselineGeneration)
                _repoBaselineLoading = false;
            if (ReferenceEquals(_repoBaselineCts, cts))
                _repoBaselineCts = null;
            cts.Dispose();
            return;
        }
        var currentNames = CurrentOfficialNames();
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-60));
        try
        {
            var baseline = await RepoBaseline.LoadOrFetchAsync(
                _online, date, repositories, currentNames, token);
            if (generation != _repoBaselineGeneration || token.IsCancellationRequested)
                return;
            _repoBaselineNames = baseline.Names;
            _repoBaselineRepos.Clear();
            _repoBaselineRepos.UnionWith(baseline.Repos);
            _repoBaselineSeenNames = currentNames;
            _repoBaselineLoaded = baseline.Repos.Count > 0;
            _repoBaselineFailed = !_repoBaselineLoaded;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            if (generation == _repoBaselineGeneration)
                _repoBaselineFailed = true;
        }
        finally
        {
            if (generation == _repoBaselineGeneration)
            {
                _repoBaselineLoading = false;
                StatusMessage = _repoBaselineLoaded
                    ? Loc.T("Repository history loaded")
                    : Loc.T("Could not load repository history");
                ApplyFilter();
                SyncFilterSelection();
                UpdateCounters();
                NotifyFilterState();
            }
            if (ReferenceEquals(_repoBaselineCts, cts))
                _repoBaselineCts = null;
            cts.Dispose();
        }
    }

    // --------------------------------------------------------------- AUR index

    /// <summary>
    /// Starts the full AUR index download once per session. The index powers
    /// the isolated AUR scope; installed AUR rows keep working without it.
    /// </summary>
    private Task EnsureAurIndexAsync()
    {
        if (!_enableFullAur || !_aurEnabled || SystemBackend != Backend.Pacman)
            return Task.CompletedTask;
        if (_aurIndexEntries.Count > 0)
            return Task.CompletedTask;
        if (_aurIndexTask is { IsCompleted: false })
            return _aurIndexTask;
        _aurIndexCts?.Cancel();
        var cts = new CancellationTokenSource();
        _aurIndexCts = cts;
        var generation = ++_aurIndexGeneration;
        _aurIndexTask = LoadAurIndexAsync(generation, cts);
        return _aurIndexTask;
    }

    private async Task LoadAurIndexAsync(int generation, CancellationTokenSource cts)
    {
        var token = cts.Token;
        var announce = _activeBackend == Backend.Aur;
        if (announce)
            StatusMessage = Loc.T("Loading the AUR index…");
        try
        {
            // The archive download and the JSON/TSV parsing are CPU and disk
            // work; keep them off the UI thread and merge the finished list once.
            var entries = await Task.Run(
                () => AurIndexStore.LoadOrFetchAsync(_online, token), token);
            // The feature, backend or scope generation may have changed while
            // the archive was downloading; discard stale results.
            if (generation != _aurIndexGeneration || token.IsCancellationRequested)
                return;
            if (!_enableFullAur || !_aurEnabled || SystemBackend != Backend.Pacman)
            {
                _aurIndexTask = null;
                return;
            }
            if (entries.Count == 0)
            {
                _aurIndexTask = null;
                if (announce || _activeBackend == Backend.Aur)
                    StatusMessage = Loc.T("Could not load the AUR index");
                return;
            }
            _aurIndexEntries = entries;
            OnPropertyChanged(nameof(ShowAurNewFilter));
            MergeFullAurEntries();
            ApplyFilter();
            SyncFilterSelection();
            UpdateCounters();
            UpdateSidebarState();
            NotifyFilterState();
            if (SelectedPackage is { Model.Backend: Backend.Aur })
                RebuildDetail(SelectedPackage);
            if (announce || _activeBackend == Backend.Aur)
                StatusMessage = Loc.T("Loaded %1 AUR packages", entries.Count);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            if (generation == _aurIndexGeneration)
                _aurIndexTask = null;
            if (announce || _activeBackend == Backend.Aur)
                StatusMessage = exception.Message;
        }
        finally
        {
            if (ReferenceEquals(_aurIndexCts, cts))
                _aurIndexCts = null;
            cts.Dispose();
        }
    }

    /// <summary>
    /// Adds the uninstalled AUR index rows to the shared package list. Installed
    /// AUR rows are kept as-is, but gain the votes/popularity metadata that only
    /// the AUR archive carries.
    /// </summary>
    private void MergeFullAurEntries()
    {
        if (!_enableFullAur || !_aurEnabled || _aurIndexEntries.Count == 0)
            return;

        var existing = new Dictionary<string, PackageItemViewModel>(
            StringComparer.Ordinal);
        foreach (var item in _all)
        {
            if (item.Model.Backend == Backend.Aur)
                existing[item.Model.Name] = item;
        }

        foreach (var entry in _aurIndexEntries)
        {
            if (existing.TryGetValue(entry.Name, out var item))
            {
                if (!item.Model.Installed)
                {
                    if (item.Model.RemoteSearch)
                    {
                        // Replace an RPC-search row with the full archive row so
                        // it gains first-submission metadata and is not removed
                        // when the remote search results are cleared.
                        var index = _all.IndexOf(item);
                        item.PropertyChanged -= OnPackagePropertyChanged;
                        var replacement = CreatePackageItem(entry.ToPackage());
                        replacement.PropertyChanged += OnPackagePropertyChanged;
                        if (index >= 0)
                            _all[index] = replacement;
                        else
                            _all.Add(replacement);
                        existing[entry.Name] = replacement;
                        continue;
                    }
                    ApplyAurMetadata(item, entry, updatePackageFields: true);
                    continue;
                }
                ApplyAurMetadata(item, entry, updatePackageFields: false);
                continue;
            }
            var row = CreatePackageItem(entry.ToPackage());
            row.PropertyChanged += OnPackagePropertyChanged;
            _all.Add(row);
            existing[entry.Name] = row;
        }
    }

    private static void ApplyAurMetadata(
        PackageItemViewModel item, AurIndexEntry entry, bool updatePackageFields)
    {
        var model = item.Model;
        model.Votes = entry.Votes;
        model.Popularity = entry.Popularity;
        model.FirstSubmitted = entry.FirstSubmitted;
        model.LastModified = entry.LastModified;
        model.OutOfDate = entry.OutOfDate > 0;
        if (model.Maintainer.Length == 0)
            model.Maintainer = entry.Maintainer;
        if (model.Url.Length == 0)
            model.Url = entry.Url;
        if (updatePackageFields)
        {
            if (entry.Version.Length > 0)
                model.Version = entry.Version;
            if (entry.Description.Length > 0)
                model.Description = entry.Description;
        }
        item.RefreshAurMetadata();
    }

    private void RemoveFullAurEntries()
    {
        for (var i = _all.Count - 1; i >= 0; --i)
        {
            var model = _all[i].Model;
            if (model.Backend != Backend.Aur || model.Installed || model.RemoteSearch)
                continue;
            _all[i].PropertyChanged -= OnPackagePropertyChanged;
            _all.RemoveAt(i);
        }
        _aurIndexGeneration++;
        _aurIndexCts?.Cancel();
        _aurIndexCts = null;
        _aurIndexEntries = [];
        _aurIndexTask = null;
        if (SelectedPackage is not null && !_all.Contains(SelectedPackage))
            SelectedPackage = null;
    }

    // -------------------------------------------------------------- tag filter

    public ObservableCollection<OptionItem> TagOptions { get; } = [];

    [ObservableProperty]
    private OptionItem? _selectedTagOption;

    private bool _suppressTagChange;

    /// <summary>Filter value for packages that do not have any tag yet.</summary>
    private const string NoTagsFilterValue = "\u0000untagged";

    public string TagFilterValue => SelectedTagOption?.Value ?? string.Empty;

    /// <summary>
    /// Show the filter when custom tags exist or the automatic desktop tag is
    /// enabled, because that tag is useful even on a system with no custom
    /// tags yet.
    /// </summary>
    public bool HasTagOptions
        => _showDesktopAppTag || _showLanguageTags || TagOptions.Count > 2;

    /// <summary>True when the item satisfies the active tag filter.</summary>
    private bool MatchesTagFilter(PackageItemViewModel item)
    {
        var tag = TagFilterValue;
        if (tag.Length == 0)
            return true;
        if (tag == NoTagsFilterValue)
            return !item.HasTags;
        return item.HasTag(tag);
    }

    partial void OnSelectedTagOptionChanged(OptionItem? value)
    {
        if (_suppressTagChange)
            return;
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
    }

    private void BuildTagOptions()
    {
        _suppressTagChange = true;
        TagOptions.Clear();
        AddTagOptions();
        SelectedTagOption = TagOptions[0];
        _suppressTagChange = false;
        OnPropertyChanged(nameof(HasTagOptions));
        OnPropertyChanged(nameof(TagFilterValue));
    }

    private void AddTagOptions()
    {
        TagOptions.Add(new OptionItem { Value = string.Empty, Label = Loc.T("Any tag") });
        if (_showDesktopAppTag)
        {
            TagOptions.Add(new OptionItem
            {
                Value = PackageTagStore.DesktopApp,
                Label = Loc.T("Desktop app"),
            });
        }
        if (_showLanguageTags)
        {
            foreach (var language in PackageLanguages.All)
            {
                TagOptions.Add(new OptionItem
                {
                    Value = PackageLanguages.TagPrefix + language.Id,
                    Label = language.Label,
                });
            }
        }
        TagOptions.Add(new OptionItem
        {
            Value = NoTagsFilterValue,
            Label = Loc.T("No tags"),
        });
        foreach (var tag in _tagStore.AllTags())
            TagOptions.Add(new OptionItem { Value = tag, Label = PackageTagStore.DisplayTag(tag) });
    }

    /// <summary>Rebuilds the tag choices while keeping the active selection.</summary>
    private void RefreshTagOptions()
    {
        var selected = TagFilterValue;
        _suppressTagChange = true;
        TagOptions.Clear();
        AddTagOptions();
        SelectedTagOption = TagOptions.FirstOrDefault(
                option => string.Equals(
                    option.Value, selected, StringComparison.OrdinalIgnoreCase))
            ?? TagOptions[0];
        _suppressTagChange = false;
        OnPropertyChanged(nameof(HasTagOptions));
        OnPropertyChanged(nameof(TagFilterValue));
    }

    public ObservableCollection<string> SearchHistory => _searchHistory;

    public bool HasSearchHistory => _searchHistory.Count > 0;

    public bool HasSearchText => SearchText.Length > 0;

    private void LoadSearchHistory()
    {
        foreach (var entry in _config.GetString("General", "SearchHistory")
                     .Split('\u001f', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            _searchHistory.Add(entry);
        }
        OnPropertyChanged(nameof(HasSearchHistory));
    }

    /// <summary>Remembers the current query for the search history flyout.</summary>
    public void RememberSearch()
    {
        var text = SearchText.Trim();
        if (text.Length < 2)
            return;
        _searchHistory.Remove(text);
        _searchHistory.Insert(0, text);
        while (_searchHistory.Count > 10)
            _searchHistory.RemoveAt(_searchHistory.Count - 1);
        _config.Set("General", "SearchHistory", string.Join('\u001f', _searchHistory));
        _config.Save();
        OnPropertyChanged(nameof(HasSearchHistory));
    }

    public void ApplySearch(string query) => SearchText = query;

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    private bool _suppressSortChange;

    [ObservableProperty]
    private OptionItem? _selectedSortOption;

    [ObservableProperty]
    private bool _sortDescending;

    public string SortDirectionText => SortDescending ? "↓" : "↑";

    partial void OnSelectedSortOptionChanged(OptionItem? value)
    {
        if (_suppressSortChange)
            return;
        SaveSort();
        ApplyFilter();
    }

    partial void OnSortDescendingChanged(bool value)
    {
        OnPropertyChanged(nameof(SortDirectionText));
        if (_suppressSortChange)
            return;
        SaveSort();
        ApplyFilter();
    }

    private void BuildSortOptions()
    {
        AddSortOptions();

        var saved = _config.GetString("General", "SortKey", "name");
        _suppressSortChange = true;
        SelectedSortOption = SortOptions.FirstOrDefault(option => option.Value == saved) ?? SortOptions[0];
        SortDescending = _config.GetBool("General", "SortDescending", false);
        _suppressSortChange = false;
    }

    private void AddSortOptions()
    {
        SortOptions.Add(new OptionItem { Value = "name", Label = Loc.T("Name") });
        if (_activeBackend == Backend.Aur)
        {
            // AUR rows have no repository size or install date. Votes,
            // popularity and age are the useful ordering signals instead.
            SortOptions.Add(new OptionItem { Value = "popularity", Label = Loc.T("Popularity") });
            SortOptions.Add(new OptionItem { Value = "votes", Label = Loc.T("Votes") });
            SortOptions.Add(new OptionItem { Value = "lastmodified", Label = Loc.T("Last modified") });
            return;
        }
        SortOptions.Add(new OptionItem { Value = "size", Label = Loc.T("Installed size") });
        SortOptions.Add(new OptionItem { Value = "download", Label = Loc.T("Download size") });
        SortOptions.Add(new OptionItem { Value = "installdate", Label = Loc.T("Install date") });
        SortOptions.Add(new OptionItem { Value = "builddate", Label = Loc.T("Build date") });
        SortOptions.Add(new OptionItem { Value = "origin", Label = Loc.T("Origin") });
        SortOptions.Add(new OptionItem { Value = "updates", Label = Loc.T("Update status") });
    }

    private string _sortBeforeAur = "name";
    private bool _sortDescendingBeforeAur;

    /// <summary>Applies a scope-specific sort without saving it to the config.</summary>
    private void ApplySortSuppressed(string key, bool descending)
    {
        _suppressSortChange = true;
        SelectedSortOption = SortOptions.FirstOrDefault(option => option.Value == key)
            ?? SortOptions[0];
        SortDescending = descending;
        _suppressSortChange = false;
    }

    private void RefreshSortOptionLabels()
    {
        var selected = SelectedSortOption?.Value ?? "name";
        var descending = SortDescending;
        _suppressSortChange = true;
        SortOptions.Clear();
        AddSortOptions();
        SelectedSortOption = SortOptions.FirstOrDefault(
            option => option.Value == selected) ?? SortOptions[0];
        SortDescending = descending;
        _suppressSortChange = false;
    }

    private void SaveSort()
    {
        // AUR sorting is a view of the AUR scope; keep the main scope's saved
        // preference instead of persisting a key that does not exist there.
        if (_activeBackend == Backend.Aur)
            return;
        _config.Set("General", "SortKey", SelectedSortOption?.Value ?? "name");
        _config.Set("General", "SortDescending", SortDescending);
        _config.Save();
    }

    [RelayCommand]
    private void ToggleSortDirection() => SortDescending = !SortDescending;

    public string AllOriginsLabel => _allOriginsLabel;

    [ObservableProperty]
    private string _selectedOrigin = string.Empty;

    partial void OnSelectedOriginChanged(string value)
    {
        if (_suppressOriginChange)
            return;
        SyncChipSelection();
        OnPropertyChanged(nameof(HasOriginFilter));
        OnPropertyChanged(nameof(ShowReasonFilter));
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
        NotifySearchAvailability();
    }

    public bool IsInstalledFilter
    {
        get => _installState == InstallStateFilter.Installed;
        set
        {
            if (value)
                SetInstallState(InstallStateFilter.Installed);
            else
                OnPropertyChanged();
        }
    }

    public bool IsNotInstalledFilter
    {
        get => _installState == InstallStateFilter.NotInstalled;
        set
        {
            if (value)
                SetInstallState(InstallStateFilter.NotInstalled);
            else
                OnPropertyChanged();
        }
    }

    public bool IsAllPackagesFilter
    {
        get => _installState == InstallStateFilter.All;
        set
        {
            if (value)
                SetInstallState(InstallStateFilter.All);
            else
                OnPropertyChanged();
        }
    }

    private void SetInstallState(InstallStateFilter state)
    {
        if (_installState != state)
        {
            _installState = state;
            if (state == InstallStateFilter.Installed && RepoNewFilterValue != "any")
            {
                _suppressRepoNewChange = true;
                SelectedRepoNewOption = RepoNewOptions[0];
                _suppressRepoNewChange = false;
            }
            RebuildOriginChips();
            SyncFilterSelection();
            ApplyFilter();
        }
        OnPropertyChanged(nameof(IsInstalledFilter));
        OnPropertyChanged(nameof(IsNotInstalledFilter));
        OnPropertyChanged(nameof(IsAllPackagesFilter));
        OnPropertyChanged(nameof(ShowRepoNewFilter));
        UpdateCounters();
        UpdateSidebarState();
        NotifyFilterState();
    }

    private bool MatchesInstallState(PackageItemViewModel item) => _installState switch
    {
        InstallStateFilter.Installed => item.Model.Installed,
        InstallStateFilter.NotInstalled => !item.Model.Installed,
        _ => true,
    };

    /// <summary>
    /// Applies the explicit/dependency install-reason filter. Both pacman and
    /// AUR rows carry pacman's "Install Reason" field, so the filter is not
    /// limited to repository packages.
    /// </summary>
    private bool MatchesReason(PackageItemViewModel item)
    {
        var reason = ReasonFilterValue;
        if (reason is not ("explicit" or "dependency"))
            return true;
        if (!item.Model.Installed)
            return false;
        return reason == "explicit" ? item.Model.Explicit : !item.Model.Explicit;
    }

    private bool MatchesOrigin(PackageItemViewModel item)
    {
        var selected = SelectedOrigin;
        if (string.IsNullOrEmpty(selected)
            || string.Equals(selected, _allOriginsLabel, StringComparison.Ordinal))
            return true;
        return string.Equals(item.Model.Origin, selected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Rebuilds the repository/origin chips from the loaded packages. The
    /// chips share the backend row but form a second group: origin filters are
    /// sub-filters of the system backend, so the AUR/local origin is dropped
    /// when the AUR chip already describes it.
    /// </summary>
    private void RebuildOriginChips()
    {
        var previous = SelectedOrigin ?? string.Empty;
        _allOriginsLabel = Loc.T("All origins");
        var origins = _all
            .Where(MatchesScope)
            .Where(item => item.Model.Origin.Length > 0)
            .GroupBy(item => item.Model.Origin, StringComparer.OrdinalIgnoreCase)
            // The backend chip already covers an origin that only contains
            // AUR packages; showing both would duplicate the same 15 rows.
            .Where(group => group.Any(item => item.Model.Backend != Backend.Aur))
            .Select(group => group.Key)
            .OrderBy(origin => origin, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _suppressOriginChange = true;
        SelectedOrigin = origins.Contains(previous, StringComparer.OrdinalIgnoreCase)
            ? previous
            : _allOriginsLabel;
        _suppressOriginChange = false;

        _suppressChipEvents = true;
        for (var i = Chips.Count - 1; i >= 0; --i)
        {
            var chip = Chips[i];
            if (chip.IsOriginChip
                && !origins.Contains(chip.OriginValue!, StringComparer.OrdinalIgnoreCase))
                Chips.RemoveAt(i);
        }
        foreach (var origin in origins)
        {
            if (Chips.Any(chip => chip.IsOriginChip
                    && string.Equals(chip.OriginValue, origin, StringComparison.OrdinalIgnoreCase)))
                continue;
            var chip = new ChipViewModel(ChipKind.Origin, origin, origin);
            chip.PropertyChanged += OnChipPropertyChanged;
            Chips.Add(chip);
        }

        // Keep the origin chips sorted after the backend chips.
        var insertAt = Chips.Count(chip => !chip.IsOriginChip);
        foreach (var chip in Chips.Where(chip => chip.IsOriginChip)
                     .OrderBy(chip => chip.OriginValue, StringComparer.OrdinalIgnoreCase)
                     .ToList())
        {
            Chips.Remove(chip);
            Chips.Insert(insertAt++, chip);
        }
        var divider = true;
        foreach (var chip in Chips.Where(chip => chip.IsOriginChip))
        {
            chip.ShowGroupDivider = divider;
            divider = false;
        }
        _suppressChipEvents = false;

        SyncChipSelection();
        OnPropertyChanged(nameof(AllOriginsLabel));
        OnPropertyChanged(nameof(HasOriginFilter));
        NotifyFilterState();
    }

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchText));
        if (value.Trim().Length == 0)
        {
            CancelRemoteSearch();
            RemoveAllRemoteResults();
        }
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifySearchAvailability();
        NotifyFilterState();
        ScheduleAurSearch(value);
    }

    partial void OnIsSearchingRemoteChanged(bool value)
        => NotifySearchAvailability();

    partial void OnGroupFilterChanged(string value)
    {
        OnPropertyChanged(nameof(HasGroupFilter));
        OnPropertyChanged(nameof(GroupFilterText));
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
    }

    partial void OnShowUpdatesOnlyChanged(bool value)
    {
        if (_suppressSectionEvents)
            return;
        if (value && ShowOrphansOnly)
            ShowOrphansOnly = false;
        SyncFilterSelection();
        ApplyFilter();
        UpdateCounters();
        UpdateSidebarState();
    }

    partial void OnShowOrphansOnlyChanged(bool value)
    {
        if (_suppressSectionEvents)
            return;
        if (value && ShowUpdatesOnly)
            ShowUpdatesOnly = false;
        SyncFilterSelection();
        ApplyFilter();
        UpdateCounters();
        UpdateSidebarState();
    }

    partial void OnIsSelectionModeChanged(bool value)
    {
        if (!value)
        {
            _suppressSelectionCounters = true;
            foreach (var item in _all)
                item.IsSelected = false;
            _suppressSelectionCounters = false;
        }
        SyncFilterSelection();
        UpdateCounters();
        OnPropertyChanged(nameof(ShowBulkInstall));
        OnPropertyChanged(nameof(ShowBulkUninstall));
        NotifyFilterState();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotBusy));
        OnPropertyChanged(nameof(CanBulkUpdate));
        OnPropertyChanged(nameof(CanBulkInstall));
        OnPropertyChanged(nameof(CanBulkUninstall));
        OnPropertyChanged(nameof(CanRemoveMaintenanceOrphans));
        NotifySearchAvailability();
    }

    partial void OnHasSelectionChanged(bool value) => OnPropertyChanged(nameof(CanBulkUpdate));

    partial void OnHasInstallSelectionChanged(bool value)
    {
        OnPropertyChanged(nameof(CanBulkInstall));
        OnPropertyChanged(nameof(ShowBulkInstall));
    }

    partial void OnHasUninstallSelectionChanged(bool value)
    {
        OnPropertyChanged(nameof(CanBulkUninstall));
        OnPropertyChanged(nameof(ShowBulkUninstall));
    }

    partial void OnSelectedPackageChanged(PackageItemViewModel? value)
    {
        RebuildDetail(value);
        if (!_suppressNavigation && value is not null)
            PushNavigation(value);
        if (value?.Model is { Backend: Backend.Flatpak, Installed: true } package)
            _ = LoadFlatpakDetailsAsync(package);
    }

    private void OnPackagePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PackageItemViewModel.IsSelected))
        {
            // Bulk selection syncs touch every row; recounting the whole list
            // for each one turned switching scopes into an O(n²) freeze.
            if (_suppressSelectionCounters)
                return;
            UpdateCounters();
        }
    }

    /// <summary>Set while selection is rewritten in bulk.</summary>
    private bool _suppressSelectionCounters;

    partial void OnCurrentCommandChanged(string value) => OnPropertyChanged(nameof(FooterText));

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(FooterText));

    partial void OnIsLogExpandedChanged(bool value) => OnPropertyChanged(nameof(LogChevron));

    partial void OnIsLogDetailedChanged(bool value)
    {
        foreach (var item in LogItems)
            item.ShowDetails = value;
        OnPropertyChanged(nameof(ShowLogContext));
    }

    partial void OnLogContextChanged(LogItemViewModel? value)
        => OnPropertyChanged(nameof(ShowLogContext));

    public async Task InitializeAsync()
    {
        // Apply the saved theme before the first paint already happened in App;
        // re-applying here keeps the view models and the shell in sync.
        App.ApplyTheme(_config.GetString("General", "Theme", "system"));

        await Task.Delay(350);
        await RefreshAsync();
        // The AUR archive is only loaded when the AUR scope is first opened;
        // users who never browse it pay neither the download nor the memory.
        if (_checkUpdatesOnStart)
            await CheckUpdatesAsync();
    }

    /// <summary>Cancels a running operation (called when the window closes).</summary>
    public void CancelCurrentOperation() => _operationCts?.Cancel();

    /// <summary>Releases inline view models, bitmaps and event subscriptions.</summary>
    public void Dispose()
    {
        _disposed = true;
        _operationCts?.Cancel();
        _remoteSearchCts?.Cancel();
        _repoBaselineGeneration++;
        _repoBaselineCts?.Cancel();
        _repoBaselineCts = null;
        _aurIndexGeneration++;
        _aurIndexCts?.Cancel();
        _aurIndexCts = null;
        CommandActivity.Started -= OnCommandStarted;
        CommandActivity.Output -= OnCommandOutput;
        CommandActivity.Finished -= OnCommandFinished;
        _manager.Message -= OnManagerMessage;
        AppImages.InstalledSetChanged -= MergeAppImagesAfterChange;
        AppImages.TagsChanged -= RefreshGlobalTags;
        AppImages.Dispose();
        SnapshotsPage?.Dispose();
    }

    // -------------------------------------------------------------- navigation

    /// <summary>
    /// Rebuilds the isolated backend entries after backend settings change and
    /// keeps the pacman/AUR chips limited to the enabled core backends.
    /// </summary>
    private void RefreshBackendUi()
    {
        var previousSystem = _chipSystem;
        var leavingAur = _activeBackend == Backend.Aur;
        if (_activeBackend is { } active && !IsOtherBackendEnabled(active))
        {
            _activeBackend = null;
            _installState = InstallStateFilter.Installed;
            ShowUpdatesOnly = false;
            ShowOrphansOnly = false;
            ResetAurNewFilter();
            if (leavingAur)
            {
                RefreshSortOptionLabels();
                ApplySortSuppressed(_sortBeforeAur, _sortDescendingBeforeAur);
            }
        }

        // pacman and APT are alternative system managers. Rebuilding the chips
        // keeps the main scope limited to the one this machine actually uses.
        BuildBackendNavItems();
        if (_chipSystem != SystemBackend || _chipAur != _aurEnabled)
        {
            _selectedChip = ChipKind.All;
            BuildChips();
        }
        OnPropertyChanged(nameof(SystemBackend));
        OnPropertyChanged(nameof(IsAptSystem));
        OnPropertyChanged(nameof(ShowArchNews));
        OnPropertyChanged(nameof(ShowMirrorStatus));
        OnPropertyChanged(nameof(UsesDebPackages));
        OnPropertyChanged(nameof(ShowBackendHint));
        OnPropertyChanged(nameof(ShowEmpty));
        if (_sidebarItems.TryGetValue("aur", out var aurNav))
            aurNav.IsVisible = _aurEnabled && SystemBackend == Backend.Pacman;
        if (previousSystem is { } oldSystem && oldSystem != SystemBackend)
        {
            OnPropertyChanged(nameof(ShowMaintenanceOrphans));
            MaintenanceHistory = new HistoryViewModel(SystemBackend, _tagStore);
            MaintenanceCache = new CacheViewModel(_manager, refreshOnCreate: false);
            OnPropertyChanged(nameof(MaintenanceHistory));
            OnPropertyChanged(nameof(MaintenanceCache));
            if (!ShowMaintenanceOrphans && MaintenanceTabIndex == 0)
                MaintenanceTabIndex = 1;
            if (IsMaintenanceScope)
                _ = LoadMaintenanceAsync();
        }
        NotifyScopeUi();
    }


    private void SetChipVisible(ChipKind kind, bool visible)
    {
        if (_chipByKind.TryGetValue(kind, out var chip))
            chip.IsVisible = visible;
    }

    private void BuildChips()
    {
        Chips.Clear();
        _chipByKind.Clear();
        AddChip(ChipKind.All, Loc.T("All"));
        if (SystemBackend == Backend.Apt)
        {
            AddChip(ChipKind.Apt, BackendInfo.DisplayName(Backend.Apt));
        }
        else
        {
            // AUR has its own sidebar scope, so the main chips only describe
            // the system repository packages.
            AddChip(ChipKind.Pacman, BackendInfo.DisplayName(Backend.Pacman));
        }
        SelectChip(ChipKind.All);
        _chipSystem = SystemBackend;
        _chipAur = _aurEnabled;
    }

    private void AddChip(ChipKind kind, string label)
    {
        var chip = new ChipViewModel(kind, label) { IsChecked = kind == ChipKind.All };
        chip.PropertyChanged += OnChipPropertyChanged;
        _chipByKind[kind] = chip;
        Chips.Add(chip);
    }

    private void OnChipPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ChipViewModel.IsChecked) || _suppressChipEvents
            || sender is not ChipViewModel chip)
            return;
        if (chip.IsChecked)
        {
            if (chip.IsOriginChip)
                SelectOriginChip(chip.OriginValue!);
            else
                SelectChip(chip.Kind);
            return;
        }

        if (chip.IsOriginChip
            && string.Equals(chip.OriginValue, SelectedOrigin, StringComparison.OrdinalIgnoreCase))
        {
            // Clearing the active repository keeps its parent backend chip.
            ClearOriginFilter();
            return;
        }

        if (!chip.IsOriginChip && chip.Kind == _selectedChip && HasOriginFilter)
        {
            // Clicking the system backend while a repository is active drops
            // the repository filter and widens the list to that backend.
            ClearOriginFilter();
            return;
        }

        if (!chip.IsOriginChip && chip.Kind == _selectedChip)
        {
            // A chip cannot be deselected directly; fall back to "All".
            _suppressChipEvents = true;
            chip.IsChecked = true;
            _suppressChipEvents = false;
        }
    }

    /// <summary>
    /// Keeps the chip check marks in sync with the two filter values. The
    /// backend chip stays active while one of its repository chips narrows
    /// the list, so the row reads as "Pacman · core" rather than two peers.
    /// </summary>
    private void SyncChipSelection()
    {
        var originActive = HasOriginFilter;
        _suppressChipEvents = true;
        foreach (var chip in Chips)
        {
            chip.IsChecked = chip.IsOriginChip
                ? originActive && string.Equals(
                    chip.OriginValue, SelectedOrigin, StringComparison.OrdinalIgnoreCase)
                : chip.Kind == _selectedChip;
        }
        _suppressChipEvents = false;
    }

    private void SelectChip(ChipKind kind)
    {
        if (_activeBackend is not null)
            return;
        _selectedChip = kind;
        _suppressOriginChange = true;
        SelectedOrigin = _allOriginsLabel;
        _suppressOriginChange = false;
        SyncChipSelection();
        OnPropertyChanged(nameof(HasOriginFilter));
        OnPropertyChanged(nameof(ShowReasonFilter));
        RebuildOriginChips();
        ApplyFilter();
        // Keep the bulk-selection checkboxes and counters aligned with the
        // rows currently visible after any filter change.
        SyncFilterSelection();
        UpdateCounters();
        NotifySearchAvailability();
        if (kind == ChipKind.Aur)
            ScheduleAurSearch(SearchText);
        else
            CancelRemoteSearch();
    }

    /// <summary>
    /// Selects a repository filter. Repositories belong to the system backend,
    /// so the parent chip stays active and the list narrows to that origin.
    /// </summary>
    private void SelectOriginChip(string origin)
    {
        if (_activeBackend is not null)
            return;
        _selectedChip = SystemBackend == Backend.Apt ? ChipKind.Apt : ChipKind.Pacman;
        _suppressOriginChange = true;
        SelectedOrigin = origin;
        _suppressOriginChange = false;
        SyncChipSelection();
        OnPropertyChanged(nameof(HasOriginFilter));
        OnPropertyChanged(nameof(ShowReasonFilter));
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
        NotifySearchAvailability();
        CancelRemoteSearch();
    }

    /// <summary>Clears only the repository part of the active filter.</summary>
    private void ClearOriginFilter()
    {
        if (!HasOriginFilter)
            return;
        _suppressOriginChange = true;
        SelectedOrigin = _allOriginsLabel;
        _suppressOriginChange = false;
        SyncChipSelection();
        OnPropertyChanged(nameof(HasOriginFilter));
        OnPropertyChanged(nameof(ShowReasonFilter));
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
        NotifySearchAvailability();
    }

    // --------------------------------------------------------------- filtering

    /// <summary>True when the item belongs to the currently selected backend chip.</summary>
    private bool MatchesChip(PackageItemViewModel item)
        => _selectedChip == ChipKind.All || (Backend)_selectedChip == item.Model.Backend;

    /// <summary>The active system backend plus AUR when pacman is in use.</summary>
    private bool IsCoreBackend(Backend backend) => _manager.IsCoreBackend(backend);

    /// <summary>True when the item belongs to the active navigation scope.</summary>
    private bool MatchesScope(PackageItemViewModel item)
    {
        if (_activeBackend is { } backend)
            return item.Model.Backend == backend && MatchesInstallState(item);
        return IsCoreBackend(item.Model.Backend)
            && MatchesChip(item)
            && MatchesInstallState(item);
    }

    /// <summary>
    /// Shows checkboxes only on rows the active filter can act on and checks
    /// them all; rows outside the selected backend are left alone so bulk
    /// actions only ever touch what is currently visible.
    /// </summary>
    private void SyncFilterSelection()
    {
        var filtered = (ShowUpdatesOnly || ShowOrphansOnly) && !IsSelectionMode;
        _suppressSelectionCounters = true;
        try
        {
            foreach (var item in _all)
            {
                var accepted = Accepts(item);
                var selectable = filtered && accepted;
                item.ShowSelection = IsSelectionMode ? accepted : selectable;
                if (filtered)
                    item.IsSelected = selectable;
                else if (!IsSelectionMode)
                    item.IsSelected = false;
            }
        }
        finally
        {
            _suppressSelectionCounters = false;
        }
    }

    [RelayCommand]
    private void FilterByGroup(string? group)
    {
        if (string.IsNullOrWhiteSpace(group))
            return;
        // A group view is a fresh scope: drop text and update/orphan filters
        // so an unrelated previous filter cannot silently narrow it.
        if (SearchText.Length > 0)
            SearchText = string.Empty;
        if (ShowUpdatesOnly)
            ShowUpdatesOnly = false;
        if (ShowOrphansOnly)
            ShowOrphansOnly = false;
        GroupFilter = group;
        StatusMessage = Loc.T("%1 packages in group %2", Packages.Count, group);
    }

    [RelayCommand]
    private void ClearGroupFilter()
    {
        GroupFilter = string.Empty;
        StatusMessage = Loc.T("Loaded %1 packages", _all.Count);
    }

    private void ApplyFilter()
    {
        var filtered = new List<PackageItemViewModel>(_all.Count);
        foreach (var item in _all)
        {
            if (Accepts(item))
                filtered.Add(item);
        }

        var query = SearchText.Trim();
        // The mixed main scopes label the installed minority instead of the
        // uninstalled majority, which would otherwise tag nearly every row.
        var labelInstalledOnly = _activeBackend is null
            && _installState is InstallStateFilter.All or InstallStateFilter.NotInstalled;
        foreach (var item in filtered)
        {
            item.IsExactMatch = query.Length > 0
                && string.Equals(item.Model.Name, query, StringComparison.OrdinalIgnoreCase);
            item.LabelInstalledOnly = labelInstalledOnly;
            // A single-backend scope has one origin; the main scope mixes
            // repositories, so it keeps the per-row origin.
            item.HideOrigin = _activeBackend is not null;
            // The list only shows one backend at a time, so repeating it on
            // every row is noise. The main scope hides its system backend but
            // keeps AUR rows labelled because those are mixed in.
            item.HideBackendTag = _activeBackend is not null
                || item.Model.Backend is Backend.Pacman or Backend.Apt;
            item.ShowBuildAge = _showBuildAgeTag && item.BuildIsOld;
        }

        // Sorting performs O(n log n) comparisons, and searching re-runs this on
        // every keystroke. Parse each size or date once up front instead of
        // re-parsing the same strings for every comparison.
        var key = SelectedSortOption?.Value ?? "name";
        var numericKeys = key switch
        {
            "size" => filtered.ToDictionary(
                item => item, item => HumanSize.Parse(item.Model.Size)),
            "download" => filtered.ToDictionary(
                item => item, item => HumanSize.Parse(item.Model.DownloadSize)),
            _ => null,
        };
        var dateKeys = key switch
        {
            "installdate" => filtered.ToDictionary(
                item => item, item => ParseDate(item.Model.InstallDate)),
            "builddate" => filtered.ToDictionary(
                item => item, item => ParseDate(item.Model.BuildDate)),
            _ => null,
        };

        filtered.Sort((left, right) => ComparePackages(key, numericKeys, dateKeys, left, right));
        // The complete AUR scope holds six figures of rows. Synchronizing that
        // item by item would raise one notification per row; replace it once.
        // The current list matters too: narrowing 130,000 rows to 10,000 would
        // otherwise remove 120,000 items one notification at a time.
        if (filtered.Count > 20_000 || Packages.Count > 20_000)
            Packages.ReplaceAll(filtered);
        else
            SynchronizePackages(filtered);
        OnPropertyChanged(nameof(ShowEmpty));
    }

    /// <summary>
    /// Rewrites <see cref="Packages"/> in place instead of clearing it, so a
    /// background update check or remote search keeps the selected row. A
    /// Clear would make the ListBox drop its selection and close the details.
    /// </summary>
    private void SynchronizePackages(IReadOnlyList<PackageItemViewModel> desired)
    {
        var keep = new HashSet<PackageItemViewModel>(desired);
        for (var i = Packages.Count - 1; i >= 0; --i)
        {
            if (!keep.Contains(Packages[i]))
                Packages.RemoveAt(i);
        }

        for (var i = 0; i < desired.Count; ++i)
        {
            var item = desired[i];
            if (i < Packages.Count && ReferenceEquals(Packages[i], item))
                continue;

            var current = Packages.IndexOf(item);
            if (current >= 0)
                Packages.Move(current, i);
            else
                Packages.Insert(i, item);
        }
    }

    private int ComparePackages(
        string key,
        Dictionary<PackageItemViewModel, long>? numericKeys,
        Dictionary<PackageItemViewModel, DateTime>? dateKeys,
        PackageItemViewModel left,
        PackageItemViewModel right)
    {
        var a = left.Model;
        var b = right.Model;
        var result = key switch
        {
            "size" or "download" => numericKeys![left].CompareTo(numericKeys[right]),
            "installdate" or "builddate" => dateKeys![left].CompareTo(dateKeys[right]),
            "origin" => string.Compare(a.Origin, b.Origin, StringComparison.OrdinalIgnoreCase),
            "updates" => (a.Status == PackageStatus.NeedsUpdate ? 1 : 0)
                .CompareTo(b.Status == PackageStatus.NeedsUpdate ? 1 : 0),
            "popularity" => a.Popularity.CompareTo(b.Popularity),
            "votes" => a.Votes.CompareTo(b.Votes),
            "lastmodified" => a.LastModified.CompareTo(b.LastModified),
            _ => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
        };
        if (result == 0)
            result = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        return SortDescending ? -result : result;
    }

    private static DateTime ParseDate(string value)
        => HumanDate.TryParse(value, out var date) ? date : DateTime.MinValue;

    // --------------------------------------------------------- remote search

    [RelayCommand]
    private Task SearchAurAsync()
        => StartRemoteSearch(Backend.Aur, Loc.T("Searching the AUR…"),
            (query, token) => _online.SearchAurAsync(query, token));

    [RelayCommand]
    private Task SearchFlatpakAsync()
        => StartRemoteSearch(Backend.Flatpak, Loc.T("Searching Flatpak…"),
            (query, token) => _manager.SearchFlatpakAsync(query, token));

    [RelayCommand]
    private Task SearchCratesAsync()
        => StartRemoteSearch(Backend.Cargo, Loc.T("Searching crates.io…"),
            (query, token) => _online.SearchCratesAsync(query, token));

    private Task StartRemoteSearch(
        Backend backend,
        string status,
        Func<string, CancellationToken, Task<List<Package>>> search)
    {
        var query = SearchText.Trim();
        if (query.Length < 2)
            return Task.CompletedTask;
        CancelRemoteSearch();
        var cts = new CancellationTokenSource();
        _remoteSearchCts = cts;
        return RunRemoteSearchAsync(backend, query, cts, status, search);
    }

    private void ScheduleAurSearch(string text)
    {
        CancelRemoteSearch();
        var query = text.Trim();
        if (!_aurEnabled || _activeBackend is not null
            || _selectedChip != ChipKind.Aur || query.Length < 2)
            return;

        var cts = new CancellationTokenSource();
        _remoteSearchCts = cts;
        _ = DebouncedAurSearchAsync(query, cts);
    }

    private async Task DebouncedAurSearchAsync(string query, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(700, cts.Token);
            if (cts.IsCancellationRequested)
                return;
            await RunRemoteSearchAsync(
                Backend.Aur, query, cts, Loc.T("Searching the AUR…"),
                (text, token) => _online.SearchAurAsync(text, token));
        }
        catch (OperationCanceledException)
        {
            // A newer query replaced this one.
        }
        finally
        {
            // RunRemoteSearchAsync disposes the source when it is started; a
            // debounce that was cancelled before that still owns it.
            if (ReferenceEquals(_remoteSearchCts, cts))
                _remoteSearchCts = null;
            cts.Dispose();
        }
    }

    private async Task RunRemoteSearchAsync(
        Backend backend,
        string query,
        CancellationTokenSource cts,
        string status,
        Func<string, CancellationToken, Task<List<Package>>> search)
    {
        IsSearchingRemote = true;
        try
        {
            StatusMessage = status;
            var results = await search(query, cts.Token);
            if (cts.IsCancellationRequested)
                return;
            RemoveRemoteResults(backend);
            if (backend == Backend.Aur)
                MergeFullAurEntries();
            if (_installState == InstallStateFilter.Installed)
                SetInstallState(InstallStateFilter.All);

            var existing = _all
                .Where(item => item.Model.Backend == backend)
                .SelectMany(item => new[] { item.Model.Name, item.Model.EffectiveId })
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = 0;
            foreach (var package in results)
            {
                if (existing.Contains(package.Name) || existing.Contains(package.EffectiveId))
                    continue;
                existing.Add(package.Name);
                existing.Add(package.EffectiveId);
                var item = CreatePackageItem(package);
                item.PropertyChanged += OnPackagePropertyChanged;
                _all.Add(item);
                ++added;
            }

            RebuildOriginChips();
            ApplyFilter();
            SyncFilterSelection();
            UpdateCounters();
            StatusMessage = Loc.T("Found %1 %2 packages", added, BackendInfo.DisplayName(backend));
        }
        catch (OperationCanceledException)
        {
            // A newer query replaced this one.
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            if (ReferenceEquals(_remoteSearchCts, cts))
            {
                _remoteSearchCts = null;
                IsSearchingRemote = false;
            }
            cts.Dispose();
        }
    }

    private void CancelRemoteSearch()
    {
        _remoteSearchCts?.Cancel();
        _remoteSearchCts = null;
        IsSearchingRemote = false;
    }

    private void RemoveRemoteResults(Backend backend)
    {
        for (var i = _all.Count - 1; i >= 0; --i)
        {
            var item = _all[i];
            if (!item.Model.RemoteSearch || item.Model.Backend != backend)
                continue;
            item.PropertyChanged -= OnPackagePropertyChanged;
            _all.RemoveAt(i);
        }
    }

    private void RemoveAllRemoteResults()
    {
        for (var i = _all.Count - 1; i >= 0; --i)
        {
            if (!_all[i].Model.RemoteSearch)
                continue;
            _all[i].PropertyChanged -= OnPackagePropertyChanged;
            _all.RemoveAt(i);
        }
    }

    private bool Accepts(PackageItemViewModel item)
    {
        var model = item.Model;
        var backend = model.Backend;

        if (_activeBackend is { } activeBackend)
        {
            // An isolated backend scope never borrows filters from pacman/AUR.
            if (backend != activeBackend)
                return false;
            if (backend == Backend.Aur && !MatchesAurNew(item))
                return false;
        }
        else
        {
            // The main package list is pacman and AUR only; every other
            // backend has its own sidebar scope.
            if (!IsCoreBackend(backend))
                return false;

            // "All packages" and "Not installed" describe repository packages.
            // AUR has its own scope; only installed AUR rows join Installed and
            // Updates, where the user expects to see everything installed.
            if (backend == Backend.Aur
                && _installState != InstallStateFilter.Installed)
            {
                return false;
            }

            if (!MatchesReason(item))
                return false;

            if (!MatchesRepoNew(item))
                return false;

            if (_selectedChip != ChipKind.All && (Backend)_selectedChip != backend)
                return false;

            if (ShowUpdatesOnly && model.Status != PackageStatus.NeedsUpdate)
                return false;

            if (ShowOrphansOnly && !model.Orphan)
                return false;

            if (GroupFilter.Length > 0 && !item.HasGroup(GroupFilter))
                return false;
        }

        if (!MatchesInstallState(item))
            return false;

        if (!MatchesOrigin(item))
            return false;

        if (!MatchesTagFilter(item))
            return false;

        var query = SearchText.Trim();
        if (query.Length > 0)
        {
            bool Matches(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (!Matches(model.Name) && !Matches(model.PackageId) && !Matches(model.Description)
                && !Matches(model.Provides) && !Matches(model.Groups))
                return false;
        }
        return true;
    }

    // --------------------------------------------------------------- counters

    private void UpdateCounters()
    {
        int system = 0, aur = 0, systemUpdates = 0, aurUpdates = 0;
        int selected = 0, orphans = 0;
        int selectedInstall = 0, selectedRemove = 0;

        foreach (var item in _all)
        {
            var model = item.Model;
            // The system-backend chips describe the rows the current install-
            // state filter can show, so the default view keeps installed counts.
            // Uninstalled AUR rows belong to the separate AUR scope and must
            // not inflate the repository counters.
            var countedByMainChips = _activeBackend is not null
                || model.Backend != Backend.Aur
                || _installState == InstallStateFilter.Installed;
            if (MatchesInstallState(item) && IsCoreBackend(model.Backend)
                && countedByMainChips)
            {
                if (model.Backend == Backend.Aur)
                {
                    ++aur;
                    if (model.Status == PackageStatus.NeedsUpdate)
                        ++aurUpdates;
                }
                else
                {
                    ++system;
                    if (model.Status == PackageStatus.NeedsUpdate)
                        ++systemUpdates;
                }
            }

            // Only rows the user can currently see take part in selection
            // counts; hidden filters must not leak into the toolbar.
            var inScope = Accepts(item);
            if (model.Selected && inScope)
            {
                ++selected;
                if (model.Installed)
                    ++selectedRemove;
                else
                    ++selectedInstall;
            }
            if (model.Orphan && inScope)
                ++orphans;
        }

        // Sidebar counts ignore the browsing filters: updates and orphans are
        // always installed system packages, so they stay meaningful while
        // another scope or the not-installed section is open.
        var coreUpdates = SystemBackend == Backend.Apt
            ? CountUpdates(Backend.Apt)
            : CountUpdates(Backend.Pacman) + CountUpdates(Backend.Aur);
        var coreOrphans = _all.Count(item =>
            item.Model.Orphan && IsCoreBackend(item.Model.Backend));
        var scopedUpdates = _activeBackend is { } activeBackend
            ? CountUpdates(activeBackend)
            : CountMainUpdates();

        static string ChipText(string label, int total, int updates)
            => updates > 0
                ? Loc.T("%1 (%2, %3 updates)", label, total, updates)
                : Loc.T("%1 (%2)", label, total);

        SetChipLabel(ChipKind.All,
            ChipText(Loc.T("All"), system + aur, systemUpdates + aurUpdates));
        if (SystemBackend == Backend.Apt)
        {
            SetChipLabel(ChipKind.Apt,
                ChipText(BackendInfo.DisplayName(Backend.Apt), system, systemUpdates));
        }
        else
        {
            SetChipLabel(ChipKind.Pacman,
                ChipText(Loc.T("Pacman"), system, systemUpdates));
        }

        // Origin chips sit in the same row and count the rows their own filter
        // would show, following the install-state and backend chip filters.
        var originTotals = new Dictionary<string, (int Total, int Updates)>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var item in _all)
        {
            var model = item.Model;
            if (!IsCoreBackend(model.Backend) || !MatchesChip(item)
                || !MatchesInstallState(item) || model.Origin.Length == 0)
                continue;
            // The origin chips live in the main scope; the AUR scope hides them.
            if (_activeBackend is null && model.Backend == Backend.Aur
                && _installState != InstallStateFilter.Installed)
                continue;
            originTotals.TryGetValue(model.Origin, out var totals);
            originTotals[model.Origin] = (
                totals.Total + 1,
                totals.Updates + (model.Status == PackageStatus.NeedsUpdate ? 1 : 0));
        }
        foreach (var chip in Chips)
        {
            if (!chip.IsOriginChip || chip.OriginValue is not { } origin)
                continue;
            originTotals.TryGetValue(origin, out var totals);
            chip.Label = ChipText(origin, totals.Total, totals.Updates);
        }

        _scopedUpdateCount = scopedUpdates;

        UpdatesChipText = Loc.T("Updates (%1)",
            _activeBackend is null ? scopedUpdates : coreUpdates);
        UpdateSelectedText = Loc.T("Update Selected (%1)", selected);
        RemoveSelectedText = Loc.T("Remove Selected (%1)", selected);
        InstallSelectedText = Loc.T("Install Selected (%1)", selectedInstall);
        UninstallSelectedText = Loc.T("Uninstall Selected (%1)", selectedRemove);
        HasInstallSelection = selectedInstall > 0;
        HasUninstallSelection = selectedRemove > 0;
        OrphansChipText = Loc.T("Orphans (%1)", orphans);
        HasUpdates = scopedUpdates > 0;
        HasOrphans = coreOrphans > 0;

        if (_sidebarItems.TryGetValue("updates", out var updatesNav))
            updatesNav.Badge = coreUpdates > 0
                ? coreUpdates.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        if (_sidebarItems.TryGetValue("orphans", out var orphansNav))
            orphansNav.Badge = coreOrphans > 0
                ? coreOrphans.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        foreach (var nav in BackendNavItems)
        {
            if (nav.PackageBackend is not { } backend)
                continue;
            var updates = CountUpdates(backend);
            nav.Badge = updates > 0
                ? updates.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        }
        UpdateSidebarState();

        var anyUpdates = _all.Count(item =>
            MatchesInstallState(item) && item.Model.Status == PackageStatus.NeedsUpdate);
        HasAnyUpdates = anyUpdates > 0;
        UpdateAllText = Loc.T("Update all (%1)", anyUpdates);

        SelectionText = selected > 0 ? Loc.T("Selected: %1", selected) : string.Empty;
        HasSelection = selected > 0;
        SelectedCount = selected;
        UpdateActionBar();
    }

    private int CountMainUpdates()
    {
        var count = 0;
        var hasOrigin = HasOriginFilter;
        foreach (var item in _all)
        {
            var model = item.Model;
            if (model.Status != PackageStatus.NeedsUpdate
                || !IsCoreBackend(model.Backend)
                || !MatchesInstallState(item))
            {
                continue;
            }
            if (model.Backend == Backend.Aur
                && _installState != InstallStateFilter.Installed)
            {
                continue;
            }
            if (_selectedChip != ChipKind.All && (Backend)_selectedChip != model.Backend)
                continue;
            if (hasOrigin && !MatchesOrigin(item))
                continue;
            ++count;
        }
        return count;
    }

    private int CountUpdates(Backend backend)
    {
        var count = 0;
        foreach (var item in _all)
        {
            if (item.Model.Backend == backend && item.Model.Status == PackageStatus.NeedsUpdate)
                ++count;
        }
        return count;
    }

    private void SetChipLabel(ChipKind kind, string label)
    {
        if (_chipByKind.TryGetValue(kind, out var chip))
            chip.Label = label;
    }

    // -------------------------------------------------------------- operations

    private void BeginBusy()
    {
        IsBusy = true;
        ProgressPercent = 0;
        HasProgress = false;
        ProgressText = string.Empty;
        foreach (var chip in Chips)
            chip.IsEnabled = false;
    }

    private void EndBusy()
    {
        IsBusy = false;
        ProgressPercent = 0;
        HasProgress = false;
        ProgressText = string.Empty;
        _operationCts?.Dispose();
        _operationCts = null;
        foreach (var chip in Chips)
            chip.IsEnabled = true;
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy)
            return;
        BeginBusy();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        CancelRemoteSearch();
        StatusMessage = Loc.T("Loading package lists…");
        _repoBaselineFailed = false;
        try
        {
            // Detect desktop applications while the package lists load: the
            // scan only needs the installed files and the menu directories.
            var desktopTask = _showDesktopAppTag
                ? DesktopAppIndex.DetectAsync(cts.Token)
                : Task.FromResult(DesktopAppIndex.Empty);
            var load = await _manager.LoadPackagesWithStatusAsync(cts.Token);
            var packages = load.Packages;
            if (cts.IsCancellationRequested)
            {
                StatusMessage = Loc.T("Cancelled");
                return;
            }
            try
            {
                _desktopApps = await desktopTask;
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                StatusMessage = Loc.T("Cancelled");
                return;
            }
            catch (OperationCanceledException)
            {
                _desktopApps = DesktopAppIndex.Empty;
            }
            if (cts.IsCancellationRequested)
            {
                StatusMessage = Loc.T("Cancelled");
                return;
            }
            if (load.LoadedBackends.Count == 0 && _manager.HasEnabledBackends)
            {
                StatusMessage = Loc.T("Could not refresh the package list.");
                return;
            }
            UpdateCatalog(packages, load.LoadedBackends, includeAppImages: true);
            if (_enableRepoNewFilter
                && _repoNewIndex.Observe(packages, DateTimeOffset.Now))
            {
                _repoNewIndex.Save();
            }
            var selection = CaptureSelection();
            _all.Clear();
            foreach (var package in packages.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                package.Ignored = IsIgnored(package);
                var item = CreatePackageItem(package);
                // Keep the footer selection count and action buttons in sync
                // when a card's checkbox is toggled.
                item.PropertyChanged += OnPackagePropertyChanged;
                _all.Add(item);
            }
            if (_updatesLoaded)
                ApplyUpdatesToModels();
            // A group can disappear between refreshes; drop the filter rather
            // than leaving the list silently empty.
            if (GroupFilter.Length > 0 && !_all.Any(item => item.HasGroup(GroupFilter)))
                GroupFilter = string.Empty;
            MergeFullAurEntries();
            RebuildOriginChips();
            EnsureRepoBaseline();
            ApplyFilter();
            SyncFilterSelection();
            UpdateCounters();
            if (IsMaintenanceScope)
                RefreshMaintenanceOrphans();
            var previousNavigation = _suppressNavigation;
            _suppressNavigation = true;
            RestoreSelection(selection);
            _suppressNavigation = previousNavigation;
            RebuildDetail(SelectedPackage);
            ResetNavigation(SelectedPackage);
            StatusMessage = Loc.T("Loaded %1 packages", packages.Count);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.T("Cancelled");
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            EndBusy();
        }
    }

    /// <summary>
    /// Reloads only the backends touched by an operation. Uninstalls use this
    /// so one removal does not re-query every enabled backend, and no network
    /// update check is started for a purely destructive action.
    /// </summary>
    private async Task<bool> RefreshBackendsAsync(IReadOnlyCollection<Backend> requested)
    {
        var affected = new HashSet<Backend>();
        foreach (var backend in requested)
        {
            affected.Add(backend);
            // pacman and AUR share a single local query.
            if (backend is Backend.Pacman or Backend.Aur)
            {
                affected.Add(Backend.Pacman);
                affected.Add(Backend.Aur);
            }
        }
        if (affected.Count == 0 || IsBusy)
            return false;

        BeginBusy();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        CancelRemoteSearch();
        StatusMessage = Loc.T("Loading package lists…");
        try
        {
            var load = await _manager.LoadPackagesWithStatusAsync(cts.Token, affected);
            var packages = load.Packages;
            if (cts.IsCancellationRequested)
            {
                StatusMessage = Loc.T("Cancelled");
                return false;
            }
            var refreshedBackends = load.LoadedBackends;
            if (refreshedBackends.Count == 0)
            {
                StatusMessage = Loc.T("Could not refresh the package list.");
                return false;
            }
            UpdateCatalog(packages, refreshedBackends, includeAppImages: false);
            if (_enableRepoNewFilter
                && _repoNewIndex.Observe(packages, DateTimeOffset.Now))
            {
                _repoNewIndex.Save();
            }

            var selection = CaptureSelection();
            for (var i = _all.Count - 1; i >= 0; --i)
            {
                var item = _all[i];
                if (!refreshedBackends.Contains(item.Model.Backend))
                    continue;
                item.PropertyChanged -= OnPackagePropertyChanged;
                _all.RemoveAt(i);
            }
            foreach (var package in packages.OrderBy(
                         p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                package.Ignored = IsIgnored(package);
                var item = CreatePackageItem(package);
                item.PropertyChanged += OnPackagePropertyChanged;
                _all.Add(item);
            }

            if (_updatesLoaded)
                ApplyUpdatesToModels();
            if (GroupFilter.Length > 0 && !_all.Any(item => item.HasGroup(GroupFilter)))
                GroupFilter = string.Empty;
            MergeFullAurEntries();
            RebuildOriginChips();
            EnsureRepoBaseline();
            ApplyFilter();
            SyncFilterSelection();
            UpdateCounters();
            if (IsMaintenanceScope)
                RefreshMaintenanceOrphans();
            var previousNavigation = _suppressNavigation;
            _suppressNavigation = true;
            RestoreSelection(selection);
            _suppressNavigation = previousNavigation;
            // The selected row may have been one of the removed packages.
            if (SelectedPackage is not null && !_all.Contains(SelectedPackage))
                SelectedPackage = null;
            RebuildDetail(SelectedPackage);
            ResetNavigation(SelectedPackage);
            StatusMessage = Loc.T("Loaded %1 packages", _all.Count);
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.T("Cancelled");
            return false;
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
            return false;
        }
        finally
        {
            EndBusy();
        }
    }

    private void UpdateCatalog(
        IReadOnlyList<Package> packages, IReadOnlyCollection<Backend> scope,
        bool includeAppImages)
    {
        var changed = PackageCatalogMerger.Merge(
            _catalog, packages, scope, DateTimeOffset.Now);
        if (includeAppImages)
            changed |= MergeAppImagesIntoCatalog();
        if (changed)
            PackageCatalogStore.Save(_catalog);
    }

    /// <summary>Adds current AppImages and marks missing ones as removed.</summary>
    private bool MergeAppImagesIntoCatalog()
    {
        var packages = new AppImageManager().LoadInstalled().Select(entry => new Package
        {
            Name = entry.Name.Length > 0 ? entry.Name : entry.Id,
            PackageId = entry.Id,
            Version = entry.Version,
            Description = entry.Description,
            Origin = entry.OriginalFileName,
            Architecture = entry.Architecture,
            Size = HumanSize.Format(entry.Size),
            InstallDate = entry.InstalledAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
            Backend = Backend.AppImage,
            Installed = true,
        }).ToList();
        return PackageCatalogMerger.Merge(
            _catalog, packages, [Backend.AppImage], DateTimeOffset.Now);
    }

    /// <summary>Keeps snapshots in sync after an AppImage is installed or removed.</summary>
    private void MergeAppImagesAfterChange()
    {
        if (MergeAppImagesIntoCatalog())
            PackageCatalogStore.Save(_catalog);
    }

    [RelayCommand]
    private async Task SyncDatabasesAsync()
    {
        if (IsBusy)
            return;
        var confirmed = await _dialogs.ConfirmAsync(
            Loc.T("Sync databases"),
            IsAptSystem
                ? Loc.T("Download fresh APT package lists now?")
                : Loc.T("Download fresh repository metadata now? Syncing and then installing only some packages can cause a partial upgrade, so run a full system upgrade afterwards."),
            Loc.T("OK"), Loc.T("Cancel"));
        if (!confirmed)
            return;

        BeginBusy();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        var ok = false;
        try
        {
            StatusMessage = Loc.T("Syncing package databases…");
            var run = await _manager.SyncDatabasesAsync(cts.Token);
            ok = run.Ok;
            StatusMessage = ok
                ? Loc.T("Databases synced")
                : Loc.T("Failed: %1", run.Output.Trim());
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.T("Cancelled");
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            EndBusy();
        }

        if (!ok)
            return;
        await RefreshAsync();
        await CheckUpdatesAsync();
    }

    [RelayCommand]
    private async Task CheckUpdatesAsync()
    {
        if (IsBusy)
            return;
        BeginBusy();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        StatusMessage = Loc.T("Checking for updates…");
        try
        {
            var check = await _manager.CheckUpdatesAsync(cts.Token);
            if (cts.IsCancellationRequested)
            {
                StatusMessage = Loc.T("Cancelled");
                return;
            }
            // Preserve the previous markers for a backend whose check failed:
            // a network or tool failure must not look like "no updates".
            foreach (var backend in check.FailedBackends)
            {
                if (_updates.TryGetValue(backend, out var previous))
                    check.Updates[backend] = previous;
            }
            _updates = check.Updates;
            _updatesLoaded = true;
            ApplyUpdatesToModels();
            ApplyFilter();
            SyncFilterSelection();
            UpdateCounters();
            RebuildDetail(SelectedPackage);
            var failed = check.FailedBackends
                .Where(backend => _all.Any(item =>
                    item.Model.Backend == backend && item.Model.Installed))
                .Select(BackendInfo.DisplayName)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            StatusMessage = failed.Count > 0
                ? Loc.T("Some update checks failed: %1", string.Join(", ", failed))
                : HasUpdates
                    ? Loc.T("%1 updates available", _scopedUpdateCount)
                    : Loc.T("All packages are up to date");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.T("Cancelled");
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            EndBusy();
        }
    }

    private void ApplyUpdatesToModels()
    {
        // Drop markers from the previous check first. Otherwise a refresh
        // re-applies the old map and a later check that returns no entries
        // leaves packages looking updatable until another manual refresh.
        foreach (var item in _all)
        {
            if (item.Model.Status != PackageStatus.NeedsUpdate)
                continue;
            item.Model.Status = PackageStatus.Idle;
            item.Model.NewVersion = string.Empty;
            item.Refresh();
        }

        // Index the installed packages once instead of scanning the whole
        // list for every update entry; large systems have thousands of rows.
        var lookup = new Dictionary<(Backend, string), PackageItemViewModel>();
        foreach (var item in _all)
        {
            if (!item.Model.Installed || item.Model.Ignored)
                continue;
            lookup.TryAdd((item.Model.Backend, item.Model.Name), item);
            if (item.Model.PackageId.Length > 0)
                lookup.TryAdd((item.Model.Backend, item.Model.PackageId), item);
        }

        foreach (var (backend, entries) in _updates)
        {
            foreach (var (name, newVersion) in entries)
            {
                if (!lookup.TryGetValue((backend, name), out var item))
                    continue;
                item.Model.Status = PackageStatus.NeedsUpdate;
                if (newVersion.Length > 0)
                    item.Model.NewVersion = newVersion;
                item.Refresh();
            }
        }
    }

    private (Backend Backend, string Id)? CaptureSelection()
        => SelectedPackage is { } item
            ? (item.Model.Backend, item.Model.EffectiveId)
            : null;

    private void RestoreSelection((Backend Backend, string Id)? key)
    {
        if (key is null)
            return;

        SelectedPackage = Packages.FirstOrDefault(item =>
            item.Model.Backend == key.Value.Backend
            && item.Model.EffectiveId == key.Value.Id);
    }

    /// <summary>Drops update entries for packages that a successful operation touched.</summary>
    private void ForgetUpdates(IReadOnlyList<Package> packages)
    {
        foreach (var package in packages)
        {
            if (!_updates.TryGetValue(package.Backend, out var entries))
                continue;
            entries.Remove(package.Name);
            entries.Remove(package.EffectiveId);
        }
    }

    // ------------------------------------------------------------- navigation

    /// <summary>
    /// Resolves a pacman/AUR dependency name. Dependency chips and trees are
    /// only built for the shared pacman/AUR family, so a developer tool with
    /// the same name must never be picked as the dependency target.
    /// </summary>
    private PackageItemViewModel? FindCorePackage(string name)
    {
        PackageItemViewModel? provider = null;
        foreach (var item in _all)
        {
            if (!IsCoreBackend(item.Model.Backend))
                continue;
            if (string.Equals(item.Model.Name, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Model.PackageId, name, StringComparison.OrdinalIgnoreCase))
                return item;
            if (provider is null && PackageProvides(item.Model, name))
                provider = item;
        }
        return provider;
    }

    private static bool PackageProvides(Package model, string name)
    {
        foreach (var raw in model.Provides.Split(
                     [',', '|', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cut = raw.IndexOfAny(['<', '>', '=', ':']);
            var provided = (cut >= 0 ? raw[..cut] : raw).Trim();
            if (string.Equals(provided, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Resolves one dependency token, which may contain "a|b" alternatives.
    /// Prefers an installed match, then any available package, and otherwise
    /// keeps all alternatives in the displayed label.
    /// </summary>
    private (string Name, PackageItemViewModel? Target) ResolveDependencyToken(string token)
    {
        var alternatives = new List<string>();
        foreach (var raw in token.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cut = raw.IndexOfAny(['<', '>', '=']);
            var name = (cut >= 0 ? raw[..cut] : raw).Trim();
            if (name.Length > 0 && !alternatives.Contains(name, StringComparer.OrdinalIgnoreCase))
                alternatives.Add(name);
        }
        if (alternatives.Count == 0)
            return (string.Empty, null);

        PackageItemViewModel? fallback = null;
        var fallbackName = string.Empty;
        foreach (var alternative in alternatives)
        {
            var target = FindCorePackage(alternative);
            if (target is null)
                continue;
            if (target.Model.Installed)
                return (alternative, target);
            fallback ??= target;
            if (fallbackName.Length == 0)
                fallbackName = alternative;
        }
        if (fallback is not null)
            return (fallbackName, fallback);
        return (string.Join(" | ", alternatives), null);
    }

    private void PushNavigation(PackageItemViewModel item)
    {
        if (_navigationIndex >= 0 && _navigationIndex < _navigation.Count
            && _navigation[_navigationIndex] == item)
        {
            return;
        }

        // Selecting a new package after going back discards the forward stack.
        if (_navigationIndex + 1 < _navigation.Count)
            _navigation.RemoveRange(
                _navigationIndex + 1, _navigation.Count - _navigationIndex - 1);

        _navigation.Add(item);
        _navigationIndex = _navigation.Count - 1;
        if (_navigation.Count > 50)
        {
            _navigation.RemoveAt(0);
            --_navigationIndex;
        }
        NotifyNavigationState();
    }

    private void ResetNavigation(PackageItemViewModel? current)
    {
        _navigation.Clear();
        _navigationIndex = -1;
        if (current is not null)
        {
            _navigation.Add(current);
            _navigationIndex = 0;
        }
        NotifyNavigationState();
    }

    private void NotifyNavigationState()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack()
    {
        if (_navigationIndex <= 0)
            return;
        --_navigationIndex;
        ShowPackage(_navigation[_navigationIndex], record: false);
        NotifyNavigationState();
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward()
    {
        if (_navigationIndex < 0 || _navigationIndex + 1 >= _navigation.Count)
            return;
        ++_navigationIndex;
        ShowPackage(_navigation[_navigationIndex], record: false);
        NotifyNavigationState();
    }

    private void NavigateToDependency(string name)
    {
        var target = FindCorePackage(name);
        if (target is not null)
            ShowPackage(target, record: true);
    }

    /// <summary>
    /// Optional dependencies jump straight to the installed package, and open
    /// the full "All packages" list when the dependency is not installed so it
    /// can be found and installed from there.
    /// </summary>
    private void NavigateToOptionalDependency(string name)
    {
        var target = FindCorePackage(name);
        if (target is null)
            return;
        ShowPackage(target, record: true);
        if (!target.Model.Installed)
        {
            // ShowPackage normalizes the section to "Not installed" for a
            // missing optional dependency. The request is to browse the full
            // list instead, where the package can be found without losing
            // sight of the installed packages around it.
            SelectPackagesSection("all");
        }
    }

    private void ShowPackage(PackageItemViewModel item, bool record)
    {
        EnsurePackageVisible(item);
        var previous = _suppressNavigation;
        _suppressNavigation = true;
        SelectedPackage = item;
        _suppressNavigation = previous;
        if (record)
            PushNavigation(item);
        NotifyNavigationState();
        PackageNavigationRequested?.Invoke(item);
    }

    /// <summary>
    /// Clears view filters that would hide the target so dependency and
    /// history navigation always lands on a visible list row.
    /// </summary>
    private void EnsurePackageVisible(PackageItemViewModel item)
    {
        var backend = item.Model.Backend;
        if (_activeBackend != backend)
        {
            if (backend == Backend.Aur && !item.Model.Installed)
                SelectAurSection();
            else if (IsCoreBackend(backend))
                SelectPackagesSection(item.Model.Installed ? "installed" : "not-installed");
            else
                SelectBackendSection(backend);
        }

        if (!MatchesInstallState(item))
            SetInstallState(item.Model.Installed
                ? InstallStateFilter.Installed
                : InstallStateFilter.NotInstalled);
        if (!MatchesOrigin(item))
            SelectedOrigin = _allOriginsLabel;
        if (!MatchesRepoNew(item))
        {
            // Use the normal setter so filter state, counters and bulk
            // selection are refreshed together with the list.
            SelectedRepoNewOption = RepoNewOptions.FirstOrDefault(
                    option => option.Value == "any")
                ?? RepoNewOptions[0];
        }
        if (_activeBackend == Backend.Aur && !MatchesAurNew(item))
        {
            SelectedAurNewOption = RepoNewOptions.FirstOrDefault(
                    option => option.Value == "any")
                ?? RepoNewOptions[0];
        }
        if (!MatchesReason(item))
        {
            // Reset through the normal setter: the list must be re-filtered
            // immediately, otherwise the target is absent from Packages and
            // the ListBox drops the selection we make right afterwards.
            SelectedReasonOption = ReasonOptions.FirstOrDefault(
                    option => option.Value == "any")
                ?? ReasonOptions[0];
        }
        if (!MatchesTagFilter(item) && TagOptions.Count > 0)
        {
            // Same rule as the other filters: a dependency jump must not be
            // swallowed by a tag filter that hides the target.
            SelectedTagOption = TagOptions[0];
        }

        if (SearchText.Length > 0)
            SearchText = string.Empty;
        if (ShowUpdatesOnly)
            ShowUpdatesOnly = false;
        if (ShowOrphansOnly)
            ShowOrphansOnly = false;
        if (GroupFilter.Length > 0)
            GroupFilter = string.Empty;

        if (_activeBackend is null)
        {
            // Installed AUR packages appear in the main Installed list, but
            // there is no AUR backend chip in that scope. Fall back to "All"
            // instead of selecting a chip that does not exist.
            var chip = backend == Backend.Aur ? ChipKind.All : (ChipKind)backend;
            if (_selectedChip != ChipKind.All && _selectedChip != chip)
                SelectChip(chip);
        }

        // Safety net: a filter reset that runs with notifications suppressed
        // would leave Packages stale, and the ListBox would then discard the
        // selection made by ShowPackage.
        if (!Packages.Contains(item))
            ApplyFilter();
    }

    /// <summary>
    /// Shows the resolved transaction first, then asks for confirmation. If
    /// pacman cannot plan the transaction, the error is shown but the user may
    /// still continue because some backends cannot be previewed.
    /// </summary>
    private async Task<bool> ConfirmOperationAsync(
        PackageOperation operation,
        IReadOnlyList<Package> packages,
        string title,
        string question)
    {
        var preview = await _manager.PreviewTransactionAsync(
            operation, packages, CancellationToken.None);
        var details = FormatPreview(preview);

        var summary = operation switch
        {
            PackageOperation.Install => Loc.T(
                "Install %1 packages · download %2 · installed %3",
                preview.Items.Count,
                FormatBytes(preview.Items.Sum(item => item.DownloadBytes)),
                FormatBytes(preview.Items.Sum(item => item.InstalledBytes))),
            PackageOperation.Remove => Loc.T(
                "Remove %1 packages · freed %2",
                preview.Items.Count,
                FormatBytes(preview.Items.Sum(item => item.InstalledBytes))),
            PackageOperation.Download => Loc.T("Download %1 packages", preview.Items.Count),
            PackageOperation.Reinstall => Loc.T("Reinstall %1 packages", preview.Items.Count),
            _ => Loc.T("Upgrade %1 packages", preview.Items.Count),
        };
        if (!preview.Ok)
            summary = Loc.T("The transaction preview could not be completed; the exact changes are unknown.");

        return await _dialogs.ConfirmDetailsAsync(
            title, question + "\n\n" + summary, details,
            Loc.T("OK"), Loc.T("Cancel"));
    }

    private static string FormatPreview(PackageManager.TransactionPreview preview)
    {
        var lines = new List<string>();
        if (preview.Commands.Count > 0)
        {
            lines.Add(Loc.T("Commands:"));
            foreach (var command in preview.Commands)
                lines.Add("  " + command);
        }
        if (preview.Items.Count > 0)
        {
            if (lines.Count > 0)
                lines.Add(string.Empty);
            lines.Add(Loc.T("Packages:"));
            foreach (var item in preview.Items)
            {
                var version = item.NewVersion.Length == 0
                    ? item.OldVersion
                    : item.OldVersion.Length == 0
                        ? item.NewVersion
                        : item.OldVersion + " -> " + item.NewVersion;
                var sizes = new List<string>();
                if (item.DownloadBytes > 0)
                    sizes.Add("↓ " + FormatBytes(item.DownloadBytes));
                if (item.InstalledBytes > 0)
                    sizes.Add("± " + FormatBytes(item.InstalledBytes));
                lines.Add($"  {item.Action,-7} {item.Name,-32} {version,-24} " +
                          string.Join("  ", sizes));
            }
        }
        if (preview.Notes.Length > 0)
        {
            lines.Add(string.Empty);
            lines.Add(Loc.T("Note:") + " " + preview.Notes);
        }
        if (preview.Error.Length > 0)
        {
            lines.Add(string.Empty);
            lines.Add(Loc.T("Preview error:"));
            lines.Add(preview.Error);
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatBytes(long bytes)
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

    private PackageItemViewModel CreatePackageItem(Package package)
        => new(
            package, _tagStore, _desktopApps, _showDesktopAppTag,
            _showLanguageTags, FilterByGroupCommand)
        {
            InstallCommand = InstallPackageCommand,
            UninstallCommand = UninstallPackageCommand,
            UpdateCommand = UpdatePackageCommand,
            FilesCommand = ShowPackageFilesCommand,
            MakeExplicitCommand = MakeExplicitCommand,
            MakeDependencyCommand = MarkDependencyCommand,
            ToggleFavoriteCommand = ToggleFavoriteCommand,
            EditTagsCommand = EditTagsCommand,
            ToggleIgnoreCommand = ToggleIgnoreCommand,
            CopyNameCommand = CopyPackageNameCommand,
            OpenAurCommand = OpenAurPageCommand,
            DownloadCommand = DownloadPackageCommand,
            ReinstallCommand = ReinstallPackageCommand,
            DowngradeCommand = DowngradePackageCommand,
        };

    [RelayCommand]
    private async Task CopyPackageNameAsync(PackageItemViewModel? item)
    {
        if (item is null)
            return;
        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(item.Model.EffectiveId);
        StatusMessage = Loc.T("Package name copied to clipboard");
    }

    [RelayCommand]
    private static void OpenAurPage(PackageItemViewModel? item)
    {
        if (item is null)
            return;
        Loc.OpenUrl("https://aur.archlinux.org/packages/" + Uri.EscapeDataString(item.Model.Name));
    }

    private async Task<bool> RunOperationAsync(PackageOperation operation, IReadOnlyList<Package> packages)
    {
        if (packages.Count == 0 || IsBusy)
            return false;
        BeginBusy();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        var ok = true;
        var cancelled = false;
        var message = string.Empty;
        void OnFinished(bool success, string text)
        {
            ok = success;
            message = text;
        }

        _manager.OperationFinished += OnFinished;
        try
        {
            StatusMessage = operation switch
            {
                PackageOperation.Install => Loc.T("Installing selected packages…"),
                PackageOperation.Remove => Loc.T("Removing selected packages…"),
                PackageOperation.Download => Loc.T("Downloading selected packages…"),
                PackageOperation.Reinstall => Loc.T("Reinstalling selected packages…"),
                _ => Loc.T("Updating packages…"),
            };
            await _manager.RunOperationAsync(operation, packages, cts.Token);
            if (cts.IsCancellationRequested)
            {
                cancelled = true;
                StatusMessage = Loc.T("Cancelled");
            }
            else if (!ok && message.Length > 0)
            {
                StatusMessage = message;
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            StatusMessage = Loc.T("Cancelled");
        }
        catch (Exception exception)
        {
            ok = false;
            message = exception.Message;
            StatusMessage = exception.Message;
        }
        finally
        {
            _manager.OperationFinished -= OnFinished;
            EndBusy();
        }

        if (cancelled)
            return false;

        // The just-updated packages must not be re-marked from the previous
        // update map while the list reloads; the check below refreshes the
        // remaining entries.
        if (ok)
            ForgetUpdates(packages);

        if (operation == PackageOperation.Remove)
        {
            // Uninstalling cannot create new updates. Reload only the affected
            // backends instead of every backend plus the full update check.
            var refreshed = await RefreshBackendsAsync(
                packages.Select(package => package.Backend).Distinct().ToList());
            if (!ok && message.Length > 0)
            {
                StatusMessage = message;
            }
            else if (refreshed)
            {
                StatusMessage = Loc.Tn(
                    "Removed %1 package", "Removed %1 packages",
                    packages.Count, packages.Count);
            }
            return ok;
        }

        await RefreshAsync();
        await CheckUpdatesAsync();
        if (!ok && message.Length > 0)
            StatusMessage = message;
        return ok;
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        _suppressSelectionCounters = true;
        try
        {
            foreach (var item in Packages)
            {
                if (item.ShowSelection)
                    item.IsSelected = true;
            }
        }
        finally
        {
            _suppressSelectionCounters = false;
        }
        UpdateCounters();
    }

    [RelayCommand]
    private void ClearSelected()
    {
        _suppressSelectionCounters = true;
        try
        {
            foreach (var item in _all)
                item.IsSelected = false;
        }
        finally
        {
            _suppressSelectionCounters = false;
        }
        UpdateCounters();
    }

    [RelayCommand]
    private async Task InstallSelectedAsync()
    {
        var packages = _all
            .Where(item => Accepts(item) && item.Model.Selected && !item.Model.Installed)
            .Select(item => item.Model)
            .ToList();
        if (packages.Count == 0)
            return;
        var names = string.Join(", ", packages.Select(package => package.Name));
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Install, packages, Loc.T("Install Packages"),
            Loc.Tn("Install the following package?", "Install the following %1 packages?",
                packages.Count, packages.Count) + "\n\n" + names);
        if (confirmed)
            await RunOperationAsync(PackageOperation.Install, packages);
    }

    [RelayCommand]
    private async Task UninstallSelectedAsync()
    {
        var packages = _all
            .Where(item => Accepts(item) && item.Model.Selected && item.Model.Installed)
            .Select(item => item.Model)
            .ToList();
        if (packages.Count == 0)
            return;
        var names = string.Join(", ", packages.Select(package => package.Name));
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Remove, packages, Loc.T("Uninstall Packages"),
            Loc.Tn("Uninstall the following package?", "Uninstall the following %1 packages?",
                packages.Count, packages.Count) + "\n\n" + names);
        if (confirmed)
            await RunOperationAsync(PackageOperation.Remove, packages);
    }

    [RelayCommand]
    private async Task UpdateSelectedAsync()
    {
        var packages = _all
            .Where(item => Accepts(item)
                && item.Model.Selected
                && item.Model.Status == PackageStatus.NeedsUpdate)
            .Select(item => item.Model)
            .ToList();
        if (packages.Count == 0)
            return;
        var names = string.Join(", ", packages.Select(package => package.Name));
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Update, packages, Loc.T("Update Packages"),
            Loc.Tn("Update the following package?", "Update the following %1 packages?",
                packages.Count, packages.Count) + "\n\n" + names);
        if (!confirmed)
            return;
        await RunOperationAsync(PackageOperation.Update, packages);
    }

    [RelayCommand]
    private async Task UpdateAllAsync()
    {
        var packages = _all
            .Where(item => MatchesInstallState(item) && item.Model.Status == PackageStatus.NeedsUpdate)
            .Select(item => item.Model)
            .ToList();
        if (packages.Count == 0)
            return;
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Update, packages, Loc.T("Update all backends"),
            Loc.Tn("Update the package below across every enabled backend?",
                "Update %1 packages across every enabled backend?", packages.Count, packages.Count));
        if (confirmed)
            await RunOperationAsync(PackageOperation.Update, packages);
    }

    [RelayCommand]
    private async Task RemoveSelectedOrphansAsync()
    {
        var packages = _all
            .Where(item => Accepts(item) && item.Model.Selected && item.Model.Orphan)
            .Select(item => item.Model)
            .ToList();
        if (packages.Count == 0)
            return;
        var names = string.Join(", ", packages.Select(package => package.Name));
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Remove, packages, Loc.T("Remove Packages"),
            Loc.Tn("Remove the following orphan package?", "Remove the following %1 orphan packages?",
                packages.Count, packages.Count) + "\n\n" + names);
        if (!confirmed)
            return;
        await RunOperationAsync(PackageOperation.Remove, packages);
    }

    [RelayCommand]
    private async Task InstallPackageAsync(PackageItemViewModel? item)
    {
        if (item is null)
            return;
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Install, [item.Model], Loc.T("Install Package"),
            Loc.T("Install %1?", item.Name));
        if (confirmed)
            await RunOperationAsync(PackageOperation.Install, [item.Model]);
    }

    [RelayCommand]
    private async Task UninstallPackageAsync(PackageItemViewModel? item)
    {
        if (item is null)
            return;
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Remove, [item.Model], Loc.T("Uninstall Package"),
            Loc.T("Uninstall %1?", item.Name));
        if (confirmed)
            await RunOperationAsync(PackageOperation.Remove, [item.Model]);
    }

    [RelayCommand]
    private async Task UpdatePackageAsync(PackageItemViewModel? item)
    {
        if (item is null)
            return;
        var note = item.Model.Backend switch
        {
            Backend.Pacman => Loc.T("Pacman updates always upgrade the whole system first (pacman -Syu) to avoid partial updates."),
            Backend.Aur => Loc.T("AUR updates run the helper's -Sua pass, which upgrades every installed AUR package."),
            Backend.Apt => Loc.T("APT upgrades only the selected packages (apt-get install --only-upgrade); ignored packages are skipped."),
            Backend.Mise => Loc.T("mise upgrades every installed tool in one pass (mise upgrade)."),
            Backend.Rustup => Loc.T("rustup updates every installed toolchain in one pass (rustup update)."),
            _ => string.Empty,
        };
        var message = Loc.T("Update %1?", item.Name)
            + (note.Length == 0 ? string.Empty : "\n\n" + note);
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Update, [item.Model], Loc.T("Update Package"), message);
        if (confirmed)
            await RunOperationAsync(PackageOperation.Update, [item.Model]);
    }

    [RelayCommand]
    private async Task ShowFlatpakPermissionsAsync(PackageItemViewModel? item)
    {
        if (item?.Model is not { Backend: Backend.Flatpak, Installed: true } model)
            return;
        if (IsBusy)
            return;

        var viewModel = new FlatpakPermissionsViewModel(
            new FlatpakPermissionManager(), model);
        BeginBusy();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        try
        {
            StatusMessage = Loc.T("Loading Flatpak permissions…");
            await viewModel.LoadAsync(cts.Token);
            if (cts.IsCancellationRequested || _disposed)
            {
                StatusMessage = Loc.T("Cancelled");
                return;
            }
            if (viewModel.ErrorMessage.Length > 0)
            {
                StatusMessage = viewModel.ErrorMessage;
                return;
            }
            await _dialogs.ShowFlatpakPermissionsAsync(viewModel);
            if (_disposed)
                return;

            if (viewModel.Applied && model.Flatpak is not null)
            {
                var key = model.EffectiveId + "\n" + model.Flatpak.Installation;
                _flatpakDetailsCache.Remove(key);
                model.Flatpak.Loaded = false;
                await LoadFlatpakDetailsAsync(model);
                if (SelectedPackage?.Model == model)
                    RebuildDetail(SelectedPackage);
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.T("Cancelled");
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            EndBusy();
        }
    }

    [RelayCommand]
    private async Task ShowPackageFilesAsync(PackageItemViewModel? item)
    {
        if (item is null || IsBusy
            || item.Model.Backend is not (Backend.Pacman or Backend.Aur or Backend.Apt))
            return;
        BeginBusy();
        try
        {
            StatusMessage = Loc.T("Listing files for %1…", item.Name);
            var result = await _manager.GetPackageFilesAsync(item.Model, CancellationToken.None);
            var viewModel = new PackageFilesViewModel(item.Name, result);
            await _dialogs.ShowPackageFilesAsync(viewModel);
            StatusMessage = Loc.T("Ready");
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            EndBusy();
        }
    }

    [RelayCommand]
    private async Task DownloadPackageAsync(PackageItemViewModel? item)
    {
        if (item is null)
            return;
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Download, [item.Model], Loc.T("Download Package"),
            Loc.T("Download %1 without installing it?", item.Name));
        if (confirmed)
            await RunOperationAsync(PackageOperation.Download, [item.Model]);
    }

    [RelayCommand]
    private async Task ReinstallPackageAsync(PackageItemViewModel? item)
    {
        if (item is null)
            return;
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Reinstall, [item.Model], Loc.T("Reinstall Package"),
            Loc.T("Reinstall %1?", item.Name));
        if (confirmed)
            await RunOperationAsync(PackageOperation.Reinstall, [item.Model]);
    }

    [RelayCommand]
    private async Task DowngradePackageAsync(PackageItemViewModel? item)
    {
        if (item is null || IsBusy
            || item.Model.Backend is not (Backend.Pacman or Backend.Aur or Backend.Apt))
            return;
        BeginBusy();
        List<PackageManager.CachedPackage> versions;
        try
        {
            StatusMessage = Loc.T("Looking for cached versions of %1…", item.Name);
            versions = await _manager.GetCachedVersionsAsync(item.Model, CancellationToken.None);
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
            EndBusy();
            return;
        }
        EndBusy();

        var candidates = versions.Where(version => version.Version != item.Model.Version).ToList();
        if (candidates.Count == 0)
        {
            await _dialogs.ShowInfoAsync(
                Loc.T("No cached versions"),
                Loc.T("There are no other cached versions of %1.", item.Name));
            return;
        }

        var viewModel = new DowngradeViewModel(item.Model, candidates);
        if (!await _dialogs.ShowDowngradeAsync(viewModel) || viewModel.Selected is null)
            return;

        BeginBusy();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        var ok = false;
        try
        {
            var run = await _manager.DowngradeAsync(item.Model, viewModel.Selected.Path, cts.Token);
            ok = run.Ok;
            StatusMessage = ok
                ? Loc.T("Downgraded to %1", viewModel.Selected.Version)
                : Loc.T("Failed: %1", item.Name);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.T("Cancelled");
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            EndBusy();
        }

        if (ok)
        {
            await RefreshAsync();
            await CheckUpdatesAsync();
        }
    }

    /// <summary>Installs a local pacman archive selected by the file picker.</summary>
    public async Task InstallLocalPackageAsync(string path)
    {
        if (IsBusy)
            return;
        var confirmed = await _dialogs.ConfirmAsync(
            Loc.T("Install local package"),
            IsAptSystem
                ? Loc.T("Install %1 with apt-get?", Path.GetFileName(path))
                : Loc.T("Install %1 with pacman -U?", Path.GetFileName(path)),
            Loc.T("OK"), Loc.T("Cancel"));
        if (!confirmed)
            return;

        BeginBusy();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        string? failureMessage = null;
        try
        {
            StatusMessage = Loc.T("Installing local package…");
            var run = await _manager.InstallLocalPackageAsync(path, cts.Token);
            StatusMessage = run.Ok
                ? Loc.T("Local package installed")
                : Loc.T("Failed: %1", run.Output.Trim());
            if (!run.Ok)
                failureMessage = StatusMessage;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.T("Cancelled");
            failureMessage = StatusMessage;
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
            failureMessage = StatusMessage;
        }
        finally
        {
            EndBusy();
        }

        await RefreshAsync();
        await CheckUpdatesAsync();
        if (failureMessage is not null)
            StatusMessage = failureMessage;
    }

    [RelayCommand]
    private async Task ShowDependencyTreeAsync(PackageItemViewModel? item)
    {
        if (item is null
            || item.Model.Backend is not (Backend.Pacman or Backend.Aur or Backend.Apt))
            return;
        var viewModel = BuildDependencyTree(item.Model);
        await _dialogs.ShowDependencyTreeAsync(viewModel);
    }

    private DependencyTreeViewModel BuildDependencyTree(Package root)
    {
        var path = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root.Name };
        var count = 0;

        List<DependencyNodeViewModel> Build(Package package, int depth)
        {
            var nodes = new List<DependencyNodeViewModel>();
            if (depth >= 4)
                return nodes;

            foreach (var raw in package.Depends.Split(
                         (char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (raw.Equals("None", StringComparison.OrdinalIgnoreCase))
                    continue;
                var (name, target) = ResolveDependencyToken(raw);
                if (name.Length == 0)
                    continue;

                var node = new DependencyNodeViewModel
                {
                    Name = name,
                    VersionText = target?.Model.Version ?? string.Empty,
                    Note = target is null
                        ? Loc.T("not installed")
                        : path.Contains(target.Model.Name) ? Loc.T("cycle") : string.Empty,
                };
                ++count;

                if (target is not null
                    && !path.Contains(target.Model.Name)
                    && path.Add(target.Model.Name))
                {
                    foreach (var child in Build(target.Model, depth + 1))
                        node.Children.Add(child);
                    path.Remove(target.Model.Name);
                }
                nodes.Add(node);
            }
            return nodes;
        }

        var roots = Build(root, 0);
        return new DependencyTreeViewModel(root.Name, roots, count);
    }

    [RelayCommand]
    private Task MakeExplicitAsync(PackageItemViewModel? item)
        => SetInstallReasonAsync(item, makeExplicit: true);

    [RelayCommand]
    private Task MarkDependencyAsync(PackageItemViewModel? item)
        => SetInstallReasonAsync(item, makeExplicit: false);

    private async Task SetInstallReasonAsync(PackageItemViewModel? item, bool makeExplicit)
    {
        if (item is null || IsBusy
            || item.Model.Backend is not (Backend.Pacman or Backend.Aur or Backend.Apt))
            return;
        var confirmed = await _dialogs.ConfirmAsync(
            Loc.T(makeExplicit ? "Mark Explicitly Installed" : "Mark as Dependency"),
            Loc.T(makeExplicit
                ? "Mark %1 as explicitly installed?"
                : "Mark %1 as a dependency?", item.Name),
            Loc.T("OK"), Loc.T("Cancel"));
        if (!confirmed)
            return;

        var ok = false;
        BeginBusy();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        try
        {
            StatusMessage = Loc.T(makeExplicit
                ? "Marking %1 as explicitly installed…"
                : "Marking %1 as a dependency…", item.Name);
            var run = makeExplicit
                ? await _manager.MarkExplicitAsync(item.Model, cts.Token)
                : await _manager.MarkDependencyAsync(item.Model, cts.Token);
            ok = run.Ok;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.T("Cancelled");
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            EndBusy();
        }

        await RefreshAsync();
        StatusMessage = ok
            ? Loc.T(makeExplicit
                ? "%1 is now explicitly installed"
                : "%1 is now a dependency", item.Name)
            : Loc.T("Failed: %1", item.Name);
    }

    // ------------------------------------------------------------------- tags

    [RelayCommand]
    private void ToggleFavorite(PackageItemViewModel? item)
    {
        if (item is null)
            return;
        var model = item.Model;
        var favorite = !_tagStore.IsFavorite(model.Backend, model.PackageId, model.Name);
        if (!_tagStore.SetFavorite(model.Backend, model.PackageId, model.Name, favorite))
            return;
        _tagStore.Save();
        RefreshTagsAfterChange();
        StatusMessage = favorite
            ? Loc.T("Added %1 to favorites", item.Name)
            : Loc.T("Removed %1 from favorites", item.Name);
    }

    [RelayCommand]
    private async Task EditTagsAsync(PackageItemViewModel? item)
    {
        if (item is null)
            return;
        var viewModel = new TagEditorViewModel(
            _tagStore, item.Model.Backend, item.Model.PackageId, item.Model.Name);
        if (!await ShowTagEditorAsync(viewModel))
            return;
        RefreshTagsAfterChange();
        StatusMessage = Loc.T("Tags updated");
    }

    /// <summary>Callback used by the inline AppImage manager.</summary>
    private Task<bool> ShowTagEditorAsync(TagEditorViewModel viewModel)
        => _dialogs.ShowTagEditorAsync(viewModel);

    /// <summary>AppImage tags are edited outside the package list.</summary>
    private void RefreshGlobalTags()
    {
        RefreshTagOptions();
        NotifyFilterState();
    }

    /// <summary>
    /// Enables or disables the automatic desktop tag at runtime. Enabling
    /// rescans the menu entries because the index is not built while the
    /// feature is off.
    /// </summary>
    private async Task ApplyDesktopTagSettingAsync(bool enabled)
    {
        _showDesktopAppTag = enabled;
        _desktopApps = enabled
            ? await DesktopAppIndex.DetectAsync(CancellationToken.None)
            : DesktopAppIndex.Empty;
        foreach (var row in _all)
            row.SetDesktopApp(_desktopApps, enabled);
        RefreshTagOptions();
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
        RebuildDetail(SelectedPackage);
    }

    private void RefreshTagsAfterChange()
    {
        foreach (var row in _all)
            row.RefreshTags();
        RefreshTagOptions();
        ApplyFilter();
        SyncFilterSelection();
        UpdateCounters();
        NotifyFilterState();
        RebuildDetail(SelectedPackage);
    }

    // ------------------------------------------------------------------- log

    private void OnCommandStarted(CommandStarted activity)
    {
        AddLog(() =>
        {
            var item = LogItemViewModel.CreateCommand(activity.Id, activity.CommandLine, activity.Operation);
            item.ShowDetails = IsLogDetailed;
            _commandsByActivity[activity.Id] = item;
            LogItems.Add(item);
            TrimLog();
            _activeCommands[activity.Id] = activity.CommandLine;
            UpdateCurrentCommand();
            _logDirty = true;
        });
    }

    private void OnCommandOutput(CommandOutput activity)
    {
        AddLog(() =>
        {
            if (!_commandsByActivity.TryGetValue(activity.Id, out var item))
                return;
            item.Append(activity.Text);
            if (IsBusy)
                UpdateProgress(activity.Text);
            _logDirty = true;
        });
    }

    /// <summary>Uses the last percentage in a command batch for the footer bar.</summary>
    private void UpdateProgress(string text)
    {
        var last = -1;
        foreach (System.Text.RegularExpressions.Match match in
                 System.Text.RegularExpressions.Regex.Matches(text, @"(\d{1,3})\s*%"))
        {
            if (int.TryParse(match.Groups[1].Value, out var value))
                last = Math.Clamp(value, 0, 100);
        }
        if (last < 0)
            return;
        HasProgress = true;
        ProgressPercent = last;
        ProgressText = last + "%";
    }

    private void OnCommandFinished(CommandFinished activity)
    {
        AddLog(() =>
        {
            if (_commandsByActivity.Remove(activity.Id, out var item))
                item.Finish(
                    activity.Ok, activity.ExitCode, activity.Reason, activity.ExpectedNoteKey);
            _activeCommands.Remove(activity.Id);
            UpdateCurrentCommand();
            _logDirty = true;
        });
    }

    private void UpdateCurrentCommand()
    {
        CurrentCommand = _activeCommands.Count == 0
            ? string.Empty
            : _activeCommands.OrderByDescending(pair => pair.Key).First().Value;
    }

    /// <summary>Queues a UI-thread log mutation; concurrent commands stay separated.</summary>
    private void AddLog(Action action)
    {
        _pendingLog.Enqueue(action);
        if (Interlocked.Exchange(ref _logFlushScheduled, 1) == 0)
            Dispatcher.UIThread.Post(FlushLog, DispatcherPriority.Background);
    }

    private void FlushLog()
    {
        Interlocked.Exchange(ref _logFlushScheduled, 0);
        while (_pendingLog.TryDequeue(out var action))
            action();
        if (!_logDirty)
            return;
        _logDirty = false;
        LogUpdated?.Invoke();
    }

    /// <summary>Drops the oldest finished blocks; running commands are never removed.</summary>
    private void TrimLog()
    {
        while (LogItems.Count > MaxLogItems)
        {
            var victim = LogItems.FirstOrDefault(item => !item.IsRunning);
            if (victim is null)
                break;
            LogItems.Remove(victim);
        }
    }

    [RelayCommand]
    private void ToggleLog()
    {
        IsLogExpanded = !IsLogExpanded;
        SaveLogPanelState();
    }

    [RelayCommand]
    private void ClearLog()
    {
        // Keep running commands so their live output can still be followed.
        for (var i = LogItems.Count - 1; i >= 0; --i)
        {
            if (!LogItems[i].IsRunning)
                LogItems.RemoveAt(i);
        }
        // Pending events are kept: dropping a finish event would leave a
        // running block stuck in "Running…" forever.
        LogContext = null;
        LogUpdated?.Invoke();
    }

    [RelayCommand]
    private async Task CopyLogAsync()
    {
        var text = string.Join(
            Environment.NewLine + Environment.NewLine,
            LogItems.Select(item => item.ToText()));
        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
        StatusMessage = Loc.T("Log copied to clipboard");
    }

    /// <summary>Drags the log panel's top edge; positive delta grows towards the top.</summary>
    public void ResizeLogPanel(double delta, double availableHeight)
    {
        var maximum = Math.Clamp(availableHeight - 320, MinLogPanelHeight, MaxLogPanelHeight);
        LogPanelHeight = Math.Clamp(LogPanelHeight + delta, MinLogPanelHeight, maximum);
    }

    /// <summary>Shrinks the log panel when the window becomes too short for it.</summary>
    public void ClampLogPanelHeight(double availableHeight)
    {
        var maximum = Math.Clamp(availableHeight - 320, MinLogPanelHeight, MaxLogPanelHeight);
        if (LogPanelHeight > maximum)
            LogPanelHeight = maximum;
    }

    public void SaveLogPanelState()
    {
        _config.Set("General", "LogPanelHeight", (int)Math.Round(LogPanelHeight));
        _config.Set("General", "LogPanelExpanded", IsLogExpanded);
        _config.Set("General", "LogDetails", IsLogDetailed);
        _config.Save();
    }

    // ---------------------------------------------------------------- dialogs

    private async Task<string?> AskSudoPasswordAsync(Func<string, Task<bool>>? validate)
    {
        var title = Loc.T("Authentication required");
        var message = IsAptSystem
            ? Loc.T("Enter your password to run APT with administrator privileges.")
            : Loc.T("Enter your password to run pacman with administrator privileges.");
        if (Dispatcher.UIThread.CheckAccess())
            return await _dialogs.AskPasswordAsync(title, message, validate);
        return await Dispatcher.UIThread.InvokeAsync(
            () => _dialogs.AskPasswordAsync(title, message, validate));
    }

    [RelayCommand]
    private async Task SettingsAsync()
    {
        var viewModel = new SettingsViewModel(_config, _proxy);
        if (!await _dialogs.ShowSettingsAsync(viewModel))
            return;

        var checkUpdatesOnStart = _config.GetBool("General", "CheckUpdatesOnStart", true);
        var updatesSettingChanged = checkUpdatesOnStart != _checkUpdatesOnStart;
        _checkUpdatesOnStart = checkUpdatesOnStart;

        var newLanguage = viewModel.SelectedLanguage?.Value ?? "system";
        if (!string.Equals(newLanguage, _languageSetting, StringComparison.Ordinal))
        {
            _languageSetting = newLanguage;
            ApplyLanguage(newLanguage);
        }

        var showBuildAge = _config.GetBool("General", "ShowBuildAgeTag", true);
        if (showBuildAge != _showBuildAgeTag)
        {
            _showBuildAgeTag = showBuildAge;
            ApplyFilter();
        }

        var showDesktopApp = _config.GetBool("General", "ShowDesktopAppTag", true);
        if (showDesktopApp != _showDesktopAppTag)
            await ApplyDesktopTagSettingAsync(showDesktopApp);

        var showLanguageTags = _config.GetBool("General", "ShowLanguageTags", true);
        if (showLanguageTags != _showLanguageTags)
        {
            _showLanguageTags = showLanguageTags;
            foreach (var row in _all)
                row.SetLanguageTags(showLanguageTags);
            RefreshTagOptions();
            ApplyFilter();
            SyncFilterSelection();
            UpdateCounters();
            NotifyFilterState();
            RebuildDetail(SelectedPackage);
        }

        var enableFullAur = _config.GetBool("General", "EnableFullAur", true);
        if (enableFullAur != _enableFullAur)
        {
            _enableFullAur = enableFullAur;
            if (!enableFullAur)
            {
                RemoveFullAurEntries();
                ResetAurNewFilter();
                OnPropertyChanged(nameof(ShowAurNewFilter));
                ApplyFilter();
                SyncFilterSelection();
                UpdateCounters();
                UpdateSidebarState();
                NotifyFilterState();
                RebuildDetail(SelectedPackage);
            }
            else if (_activeBackend == Backend.Aur)
            {
                // Keep the index lazy: only an already open AUR scope starts
                // the download again; another visit will trigger it later.
                _ = EnsureAurIndexAsync();
            }
        }

        var enableRepoNew = _config.GetBool("General", "EnableRepoNewFilter", true);
        if (enableRepoNew != _enableRepoNewFilter)
        {
            _enableRepoNewFilter = enableRepoNew;
            _repoBaselineGeneration++;
            _repoBaselineCts?.Cancel();
            _repoBaselineCts = null;
            _repoBaselineLoading = false;
            _repoBaselineFailed = false;
            _repoBaselineLoaded = false;
            _repoBaselineNames = null;
            _repoBaselineSeenNames = null;
            _repoBaselineRepos.Clear();
            if (!enableRepoNew)
            {
                _suppressRepoNewChange = true;
                SelectedRepoNewOption = RepoNewOptions[0];
                _suppressRepoNewChange = false;
            }
            OnPropertyChanged(nameof(ShowRepoNewFilter));
            ApplyFilter();
            SyncFilterSelection();
            UpdateCounters();
            NotifyFilterState();
        }

        var backendsChanged = viewModel.BackendsChanged;
        LoadBackendSettings();
        LoadIgnoredPackages();
        ApplyBackendSettings();
        RefreshBackendHealth();
        RefreshBackendUi();
        UpdateCounters();
        StatusMessage = _proxy.Url.Length == 0
            ? Loc.T("Proxy disabled")
            : Loc.T("Proxy: %1", _proxy.Url);
        if (backendsChanged)
        {
            await RefreshAsync();
            // A backend selected after startup needs its update badges even
            // when the automatic startup check was disabled, as long as
            // updates have already been loaded in this session.
            if (_updatesLoaded || _checkUpdatesOnStart)
                await CheckUpdatesAsync();
        }
        else if (updatesSettingChanged && _checkUpdatesOnStart)
        {
            await CheckUpdatesAsync();
        }
    }

    /// <summary>
    /// Shows the inline AppImage manager. AppImages are treated as a special
    /// backend scope, so the package list and its filters step aside.
    /// </summary>
    [RelayCommand]
    private void ShowAppImages()
    {
        CancelRemoteSearch();
        AppImages.Load();
        ClearInlineScopes();
        IsAppImageScope = true;
        UpdateSidebarState();
    }

    /// <summary>
    /// Shows the inline software history centre. The view model is rebuilt on
    /// every visit so freshly seen packages and tags are included.
    /// </summary>
    [RelayCommand]
    private void SoftwareHistory()
    {
        CancelRemoteSearch();
        if (MergeAppImagesIntoCatalog())
            PackageCatalogStore.Save(_catalog);
        SoftwareHistoryPage = new SoftwareHistoryViewModel(_catalog, _tagStore);
        OnPropertyChanged(nameof(SoftwareHistoryPage));
        ClearInlineScopes();
        IsSoftwareHistoryScope = true;
        UpdateSidebarState();
    }

    private Task<bool> RestoreSnapshotPackagesAsync(IReadOnlyList<Package> packages)
        => RunOperationAsync(PackageOperation.Install, packages);

    /// <summary>Shows the inline snapshot manager.</summary>
    [RelayCommand]
    private void Snapshots()
    {
        CancelRemoteSearch();
        if (SnapshotsPage is null)
        {
            SnapshotsPage = new SnapshotsViewModel(_manager, RestoreSnapshotPackagesAsync);
            OnPropertyChanged(nameof(SnapshotsPage));
        }
        ClearInlineScopes();
        IsSnapshotsScope = true;
        UpdateSidebarState();
    }

    [RelayCommand]
    private async Task FlatpakCleanupAsync()
    {
        var viewModel = new CacheViewModel(_manager, flatpakOnly: true);
        await _dialogs.ShowFlatpakCleanupAsync(viewModel);
    }

    [RelayCommand]
    private async Task DiagnosticsAsync()
    {
        var viewModel = new DiagnosticsViewModel(_manager.GetDiagnostics());
        await _dialogs.ShowDiagnosticsAsync(viewModel);
    }

    /// <summary>Updates the toolbar warning from the enabled backends' tools.</summary>
    private void RefreshBackendHealth()
    {
        var missing = _manager.GetDiagnostics()
            .Where(item => item.Required && !item.Available)
            .Select(item => item.Tool)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        HasBackendIssues = missing.Count > 0;
        BackendIssueText = missing.Count == 0
            ? string.Empty
            : Loc.T("Missing required tools: %1", string.Join(", ", missing));
    }

    [RelayCommand]
    private async Task AboutAsync()
    {
        var assembly = typeof(MainWindowViewModel).Assembly;
        // Native AOT has no managed assembly path; the process executable is
        // the build artefact whose timestamp matters.
        var executable = Environment.ProcessPath;
        if (executable is null
            || Path.GetFileNameWithoutExtension(executable)
                .Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var managedAssembly = Path.Combine(AppContext.BaseDirectory, "QuickPackage.dll");
            if (File.Exists(managedAssembly))
                executable = managedAssembly;
        }
        var buildTime = executable is not null && File.Exists(executable)
            ? File.GetLastWriteTime(executable).ToString("yyyy-MM-dd HH:mm")
            : "—";
        var version = assembly.GetName().Version;
        var versionText = version is null ? "—" : version.ToString(2);
        await _dialogs.ShowAboutAsync(versionText, buildTime);
    }

    [RelayCommand]
    private void Stop()
    {
        if (IsBusy)
            _operationCts?.Cancel();
    }

    [RelayCommand]
    private static void Quit()
        => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();

    // ---------------------------------------------------------------- details

    private static string FormatAurTime(long seconds)
        => seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime
                .ToString("G", CultureInfo.CurrentCulture)
            : string.Empty;

    private void RebuildDetail(PackageItemViewModel? item)
    {
        DetailFields.Clear();
        ClearDependencies();
        SelectedTags.Clear();
        HasSelectedTags = false;
        IsSelectedFavorite = false;
        if (item is null)
        {
            IsPackageSelected = false;
            DetailDescription = string.Empty;
            HasDetailDescription = false;
            CanInstallSelectedPackage = false;
            CanUpdateSelectedPackage = false;
            CanUninstallSelectedPackage = false;
            IsInstalledSelectedPackage = false;
            CanMakeExplicit = false;
            CanMakeDependency = false;
            CanShowPackageFiles = false;
            CanShowFlatpakPermissions = false;
            CanToggleIgnore = false;
            CanDownload = false;
            CanReinstall = false;
            CanDowngrade = false;
            CanShowDependencyTree = false;
            IgnoreMenuText = string.Empty;
            return;
        }

        var model = item.Model;
        IsPackageSelected = true;
        foreach (var tag in item.Tags)
            SelectedTags.Add(tag);
        HasSelectedTags = SelectedTags.Count > 0;
        IsSelectedFavorite = _tagStore.IsFavorite(
            model.Backend, model.PackageId, model.Name);

        void Add(string label, string value)
        {
            if (value.Length > 0)
                DetailFields.Add(DetailFieldViewModel.Plain(label, value));
        }

        if (model.EffectiveId != model.Name)
            Add(Loc.T("Id:"), model.EffectiveId);
        Add(Loc.T("Version:"), model.NewVersion.Length == 0
            ? model.Version
            : (model.Version.Length == 0 ? "—" : model.Version) + " → " + model.NewVersion);
        if (model.Origin.Length > 0)
            DetailFields.Add(DetailFieldViewModel.Pill(
                Loc.T("Origin:"), item.OriginText,
                item.OriginBackground, item.OriginBorderBrush, item.OriginForeground));
        if (!model.Installed)
            Add(Loc.T("Status:"), Loc.T("Not installed"));
        Add(Loc.T("Size:"), model.Size);
        Add(Loc.T("Download size:"), model.DownloadSize);
        Add(Loc.T("Install date:"), HumanDate.Format(model.InstallDate));
        Add(Loc.T("Build date:"), HumanDate.Format(model.BuildDate));
        if (model.Installed)
        {
            var reason = model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt
                ? (model.Explicit ? Loc.T("Explicitly installed") : Loc.T("Installed as a dependency"))
                : model.InstallReason;
            if (reason.Length > 0)
            {
                DetailFields.Add(
                    model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt
                        ? DetailFieldViewModel.Pill(
                            Loc.T("Install reason:"), reason,
                            item.ReasonBackground, item.ReasonBorderBrush, item.ReasonForeground)
                        : DetailFieldViewModel.PillList(Loc.T("Install reason:"), [reason]));
            }
        }
        if (model.Architecture.Length > 0)
            DetailFields.Add(DetailFieldViewModel.ArchitecturePill(
                Loc.T("Architecture:"), model.Architecture));
        if (model.Backend == Backend.Flatpak && model.Flatpak is { } flatpak)
        {
            Add(Loc.T("Branch:"), flatpak.Branch);
            Add(Loc.T("Installation:"), FlatpakInstallationText(flatpak.Installation));
            Add(Loc.T("Runtime:"), flatpak.Runtime);
            Add(Loc.T("SDK:"), flatpak.Sdk);
            Add(Loc.T("Commit date:"), flatpak.CommitDate);
        }
        if (item.GroupChips.Count > 0)
            DetailFields.Add(DetailFieldViewModel.ChipList(Loc.T("Groups:"), item.GroupChips));
        Add(Loc.T("Packager:"), model.Packager);
        if (model.Url.Length > 0)
            DetailFields.Add(DetailFieldViewModel.Link(Loc.T("URL:"), model.Url));
        if (model.Backend == Backend.Aur)
        {
            DetailFields.Add(DetailFieldViewModel.Link(
                Loc.T("AUR page:"), "https://aur.archlinux.org/packages/" + Uri.EscapeDataString(model.Name)));
            DetailFields.Add(DetailFieldViewModel.Plain(
                Loc.T("Votes:"), model.Votes.ToString(CultureInfo.InvariantCulture)));
            DetailFields.Add(DetailFieldViewModel.Plain(
                Loc.T("Popularity:"),
                model.Popularity.ToString("0.##", CultureInfo.InvariantCulture)));
            Add(Loc.T("Maintainer:"), model.Maintainer);
            Add(Loc.T("Submitted:"), FormatAurTime(model.FirstSubmitted));
            Add(Loc.T("Last modified:"), FormatAurTime(model.LastModified));
            if (model.OutOfDate)
                DetailFields.Add(DetailFieldViewModel.Plain(
                    Loc.T("Status:"), Loc.T("Flagged out of date")));
        }
        var licenses = SplitLicenses(model.Licenses);
        if (licenses.Count > 0)
            DetailFields.Add(DetailFieldViewModel.PillList(Loc.T("Licenses:"), licenses));
        Add(Loc.T("Provides:"), model.Provides);
        if (model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt)
        {
            var optionalDependencies = CreateOptionalDependencyChips(model.OptionalDeps);
            if (optionalDependencies.Count > 0)
                DetailFields.Add(DetailFieldViewModel.ChipList(
                    Loc.T("Optional deps:"), optionalDependencies));
        }
        else
        {
            Add(Loc.T("Optional deps:"), model.OptionalDeps);
        }
        Add(Loc.T("Conflicts:"), model.Conflicts);
        Add(Loc.T("Binaries:"), model.Binaries);
        if (model.Backend == Backend.Flatpak && model.Flatpak is { } permissions)
        {
            Add(Loc.T("Shared resources:"), permissions.Shared);
            Add(Loc.T("Sockets:"), permissions.Sockets);
            Add(Loc.T("Devices:"), permissions.Devices);
            Add(Loc.T("Filesystem access:"), permissions.Filesystems);
            Add(Loc.T("Features:"), permissions.Features);
            Add(Loc.T("Persistent:"), permissions.Persistent);
            Add(Loc.T("Session bus:"), permissions.SessionBus);
            Add(Loc.T("System bus:"), permissions.SystemBus);
        }
        UpdateDependencies(model);

        var statusText = model.Status == PackageStatus.Installed ? string.Empty : BackendInfo.StatusText(model.Status);
        if (statusText.Length > 0)
            DetailFields.Add(DetailFieldViewModel.Plain(Loc.T("Status:"), statusText));

        DetailDescription = model.Description;
        HasDetailDescription = model.Description.Length > 0;
        CanInstallSelectedPackage = !model.Installed;
        CanUpdateSelectedPackage = model.Status == PackageStatus.NeedsUpdate;
        CanUninstallSelectedPackage = model.Installed;
        IsInstalledSelectedPackage = model.Installed;
        CanMakeExplicit = model.Installed
            && model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt
            && !model.Explicit;
        CanMakeDependency = model.Installed
            && model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt
            && model.Explicit;
        CanShowPackageFiles = model.Installed
            && model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt;
        CanShowFlatpakPermissions = model.Installed
            && model.Backend == Backend.Flatpak;
        CanToggleIgnore = model.Installed
            && model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt
                or Backend.Flatpak or Backend.Cargo;
        CanDownload = model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt;
        CanReinstall = model.Installed;
        CanDowngrade = model.Installed
            && model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt;
        CanShowDependencyTree = model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt
            && model.Depends.Length > 0;
        IgnoreMenuText = model.Ignored
            ? Loc.T("Cancel ignored updates")
            : Loc.T("Ignore updates");

        if (model.Backend == Backend.Cargo && model.Description.Length == 0)
            _ = FetchCargoDescriptionAsync(model);
    }

    /// <summary>
    /// Splits the license value into individual terms. pacman separates
    /// multiple licenses with spaces and SPDX expressions use AND/OR, so
    /// operators are dropped and each license becomes its own pill.
    /// </summary>
    private static IReadOnlyList<string> SplitLicenses(string value)
    {
        var licenses = new List<string>();
        foreach (var raw in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim('(', ')', ',');
            if (token.Length == 0
                || token.Equals("AND", StringComparison.OrdinalIgnoreCase)
                || token.Equals("OR", StringComparison.OrdinalIgnoreCase)
                || token.Equals("WITH", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            licenses.Add(token);
        }
        return licenses;
    }

    private void ClearDependencies()
    {
        ForwardDependencies.Clear();
        ReverseDependencies.Clear();
        HasForwardDependencies = false;
        HasReverseDependencies = false;
    }

    private void UpdateDependencies(Package model)
    {
        ClearDependencies();
        if (model.Backend is not (Backend.Pacman or Backend.Aur or Backend.Apt))
            return;

        AddDependencies(ForwardDependencies, model.Depends);
        AddDependencies(ReverseDependencies, model.RequiredBy);
        HasForwardDependencies = ForwardDependencies.Count > 0;
        HasReverseDependencies = ReverseDependencies.Count > 0;
    }

    private void AddDependencies(
        ObservableCollection<DependencyViewModel> target, string raw)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals("None", StringComparison.OrdinalIgnoreCase))
                continue;
            var (name, resolved) = ResolveDependencyToken(token);
            if (name.Length == 0 || !seen.Add(name))
                continue;

            target.Add(new DependencyViewModel
            {
                Name = name,
                IsAvailable = resolved is not null || FindCorePackage(name) is not null,
                NavigateCommand = new RelayCommand(() => NavigateToDependency(name)),
            });
        }
    }

    /// <summary>
    /// Turns the newline-separated "name: description [installed]" optional
    /// dependency entries into clickable package chips.
    /// </summary>
    private List<DependencyViewModel> CreateOptionalDependencyChips(string raw)
    {
        var chips = new List<DependencyViewModel>();
        if (raw.Length == 0)
            return chips;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in raw.Split(
                     '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var line = rawLine;
            var markedInstalled = line.EndsWith("[installed]", StringComparison.OrdinalIgnoreCase);
            if (markedInstalled)
                line = line[..^"[installed]".Length].TrimEnd();

            var separator = line.IndexOf(':');
            var namePart = (separator >= 0 ? line[..separator] : line).Trim();
            var description = separator >= 0 ? line[(separator + 1)..].Trim() : string.Empty;

            // Optional dependencies can carry a version constraint.
            var cut = namePart.IndexOfAny(['<', '>', '=']);
            var name = (cut >= 0 ? namePart[..cut] : namePart).Trim();
            if (name.Length == 0
                || name.Equals("None", StringComparison.OrdinalIgnoreCase)
                || !seen.Add(name))
            {
                continue;
            }

            var target = FindCorePackage(name);
            var installed = target?.Model.Installed == true || markedInstalled;
            chips.Add(new DependencyViewModel
            {
                Name = name,
                Description = description.Length > 0 ? description : null,
                StateText = installed ? Loc.T("Installed") : Loc.T("Not installed"),
                StateGlyph = installed ? "✓" : "✕",
                IsInstalled = installed,
                IsAvailable = target is not null,
                NavigateCommand = new RelayCommand(() => NavigateToOptionalDependency(name)),
            });
        }
        return chips;
    }

    private async Task LoadFlatpakDetailsAsync(Package package)
    {
        var details = package.Flatpak ??= new FlatpakDetails();
        if (details.Loaded)
            return;

        var key = package.EffectiveId + "\n" + details.Installation;
        if (_flatpakDetailsCache.TryGetValue(key, out var cached))
        {
            package.Flatpak = cached;
            if (cached.License.Length > 0)
                package.Licenses = cached.License;
            if (SelectedPackage?.Model == package)
                RebuildDetail(SelectedPackage);
            return;
        }
        if (!_flatpakDetailsLoading.Add(key))
            return;

        try
        {
            var loaded = await _manager
                .QueryFlatpakDetailsAsync(package, CancellationToken.None);
            if (loaded is null)
                return;
            _flatpakDetailsCache[key] = loaded;
            if (SelectedPackage?.Model == package)
                RebuildDetail(SelectedPackage);
        }
        catch
        {
            // Extra metadata is best-effort; the list values stay visible.
        }
        finally
        {
            _flatpakDetailsLoading.Remove(key);
        }
    }

    private static string FlatpakInstallationText(string installation)
        => installation.ToLowerInvariant() switch
        {
            "user" => Loc.T("User"),
            "system" => Loc.T("System-wide"),
            _ => installation,
        };

    private async Task FetchCargoDescriptionAsync(Package package)
    {
        if (_descriptionCache.TryGetValue(package.Name, out var cached))
        {
            if (SelectedPackage?.Model == package)
            {
                DetailDescription = cached;
                HasDetailDescription = cached.Length > 0;
            }
            return;
        }
        try
        {
            using var handler = new HttpClientHandler();
            var proxyUrl = _proxy.Url;
            if (proxyUrl.Length > 0 && _proxy.IsEnabledFor(Backend.Cargo))
            {
                handler.UseProxy = true;
                handler.Proxy = new WebProxy(proxyUrl);
            }
            else
            {
                handler.UseProxy = false;
            }
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("QuickPackage/1.0 (package manager)");
            var response = await client.GetAsync($"https://crates.io/api/v1/crates/{Uri.EscapeDataString(package.Name)}");
            if (!response.IsSuccessStatusCode)
                return;
            var json = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(json);
            var description = document.RootElement.GetProperty("crate").GetProperty("description").GetString()
                ?? string.Empty;
            _descriptionCache[package.Name] = description;
            if (SelectedPackage?.Model == package)
            {
                DetailDescription = description;
                HasDetailDescription = description.Length > 0;
            }
        }
        catch
        {
            // Descriptions are best-effort.
        }
    }

    // --------------------------------------------------------------- settings

    /// <summary>Switches the UI language immediately, without a restart.</summary>
    private void ApplyLanguage(string setting)
    {
        // Origin values are stored as already-translated text on the package
        // models. Capture the old labels before switching so they can be
        // retranslated in place instead of waiting for the next full refresh.
        var originKeys = new[] { "AUR / local", "local", "local path", "global" };
        var previousOrigins = originKeys.ToDictionary(key => key, key => Loc.T(key));

        Loc.SetLanguage(setting is "system" or "" ? Loc.DetectSystemLanguage() : setting);
        var culture = Loc.FormattingCulture();
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;

        L.NotifyAll();
        AppImages.RefreshLocalization();
        // Persistent inline pages must pick up the new language instead of
        // keeping the old strings until a restart.
        if (SoftwareHistoryPage is not null)
        {
            SoftwareHistoryPage = new SoftwareHistoryViewModel(_catalog, _tagStore);
            OnPropertyChanged(nameof(SoftwareHistoryPage));
        }
        if (SnapshotsPage is not null)
        {
            SnapshotsPage.Dispose();
            SnapshotsPage = new SnapshotsViewModel(_manager, RestoreSnapshotPackagesAsync);
            OnPropertyChanged(nameof(SnapshotsPage));
        }
        // The maintenance page is persistent, so its labels and sub-view
        // models must pick up the new language instead of keeping the old
        // strings until a restart.
        MaintenanceCache = new CacheViewModel(_manager, refreshOnCreate: false);
        MaintenanceHistory = new HistoryViewModel(SystemBackend, _tagStore);
        MaintenanceNews = new NewsViewModel(_online, _config, refreshOnCreate: false);
        MaintenanceMirrors = new MirrorStatusViewModel(_online, refreshOnCreate: false);
        _maintenanceNewsLoaded = false;
        _maintenanceMirrorsLoaded = false;
        OnPropertyChanged(nameof(MaintenanceCache));
        OnPropertyChanged(nameof(MaintenanceHistory));
        OnPropertyChanged(nameof(MaintenanceNews));
        OnPropertyChanged(nameof(MaintenanceMirrors));
        OnPropertyChanged(nameof(MaintenanceSubtitle));
        OnPropertyChanged(nameof(MaintenanceOrphansHint));
        OnPropertyChanged(nameof(MaintenanceOrphansHeader));
        if (IsMaintenanceScope)
        {
            _ = LoadMaintenanceAsync();
            if (MaintenanceTabIndex == 3)
                EnsureMaintenanceNewsLoaded();
            else if (MaintenanceTabIndex == 4)
                EnsureMaintenanceMirrorsLoaded();
        }
        OnPropertyChanged(nameof(GroupFilterText));
        OnPropertyChanged(nameof(ActiveBackendName));
        RefreshSortOptionLabels();
        RefreshReasonOptionLabels();
        RefreshRepoNewOptionLabels();
        RefreshTagOptions();
        foreach (var item in _all)
        {
            foreach (var key in originKeys)
            {
                if (string.Equals(item.Model.Origin, previousOrigins[key], StringComparison.Ordinal))
                    item.Model.Origin = Loc.T(key);
            }
            item.Refresh();
        }
        var catalogChanged = false;
        foreach (var entry in _catalog.Packages)
        {
            foreach (var key in originKeys)
            {
                if (string.Equals(entry.Origin, previousOrigins[key], StringComparison.Ordinal))
                {
                    entry.Origin = Loc.T(key);
                    catalogChanged = true;
                }
            }
        }
        if (catalogChanged)
            PackageCatalogStore.Save(_catalog);
        RebuildOriginChips();
        ApplyFilter();
        SyncFilterSelection();
        RefreshBackendHealth();
        foreach (var item in LogItems)
            item.RefreshLocalization();
        RefreshSidebarLabels();
        UpdateCounters();
        OnPropertyChanged(nameof(VisibleCountText));
        RebuildDetail(SelectedPackage);
        StatusMessage = Loc.T("Ready");
    }

    private void LoadBackendSettings()
    {
        // pacman and APT are alternative system managers. On a fresh install
        // enable the one that is actually present, so a Debian machine does
        // not try to run pacman and an Arch machine does not try APT.
        var pacmanDefault = SystemInfo.HasPacmanManager;
        // Keep APT enabled on an apt-rpm system so diagnostics can report the
        // missing dpkg tools instead of showing a misleading "all disabled".
        var aptDefault = !pacmanDefault && SystemInfo.HasAptTools;
        _pacmanEnabled = ReadBackendSetting("EnablePacman", pacmanDefault);
        _aurEnabled = ReadBackendSetting("EnableAur", pacmanDefault);
        _aptEnabled = ReadBackendSetting("EnableApt", aptDefault);
        _flatpakEnabled = _config.GetBool("General", "EnableFlatpak", true);
        _cargoEnabled = _config.GetBool("General", "EnableCargo", true);
        _miseEnabled = _config.GetBool("General", "EnableMise", false);
        _rustupEnabled = _config.GetBool("General", "EnableRustup", false);
        _fvmEnabled = _config.GetBool("General", "EnableFvm", false);
    }

    private bool ReadBackendSetting(string key, bool fallback)
    {
        var raw = _config.GetString("General", key, string.Empty);
        return raw.Length == 0
            ? fallback
            : bool.TryParse(raw, out var value) ? value : fallback;
    }

    private void LoadIgnoredPackages()
    {
        _ignoredPackages.Clear();
        foreach (var raw in _config.GetString("General", "IgnoredPackages")
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (NormalizeIgnoreEntry(raw) is { } key)
                _ignoredPackages.Add(key);
        }
    }

    /// <summary>
    /// pacman and AUR share the installed database, so they also share one
    /// ignore entry. Every other backend keeps its own entry: a pacman
    /// package and a mise tool with the same name must not hide each other.
    /// </summary>
    private static Backend IgnoreFamily(Backend backend)
        => backend == Backend.Aur ? Backend.Pacman : backend;

    private static string IgnoreKey(Backend backend, string name)
        => IgnoreFamily(backend) + ":" + name;

    private static string? NormalizeIgnoreEntry(string raw)
    {
        var separator = raw.IndexOf(':');
        if (separator > 0
            && Enum.TryParse<Backend>(raw[..separator], ignoreCase: true, out var backend))
        {
            if (backend == Backend.AppImage)
                return null;
            var name = raw[(separator + 1)..];
            return name.Length > 0 ? IgnoreKey(backend, name) : null;
        }

        // Older configs stored bare names. Ignoring was only ever passed to
        // pacman and the AUR helper, so migrate those entries there.
        return raw.Length > 0 ? IgnoreKey(Backend.Pacman, raw) : null;
    }

    private bool IsIgnored(Package package)
    {
        if (_ignoredPackages.Contains(IgnoreKey(package.Backend, IgnoreIdentity(package))))
            return true;
        // Entries written before Flatpak was keyed by application id used the
        // display name; keep honouring those until the user toggles them.
        return package.Backend == Backend.Flatpak
            && _ignoredPackages.Contains(IgnoreKey(package.Backend, package.Name));
    }

    /// <summary>Flatpak's stable identity is the application id, not the display name.</summary>
    private static string IgnoreIdentity(Package package)
        => package.Backend == Backend.Flatpak && package.PackageId.Length > 0
            ? package.PackageId
            : package.Name;

    private void SaveIgnoredPackages()
    {
        _config.Set("General", "IgnoredPackages",
            string.Join(',', _ignoredPackages.OrderBy(name => name, StringComparer.Ordinal)));
        SyncIgnoredPackagesToManager();
        _config.Save();
    }

    /// <summary>Only pacman and the AUR helper accept --ignore arguments.</summary>
    private void SyncIgnoredPackagesToManager()
    {
        var prefix = IgnoreFamily(Backend.Pacman) + ":";
        _manager.SetIgnoredPackages(_ignoredPackages
            .Where(entry => entry.StartsWith(prefix, StringComparison.Ordinal))
            .Select(entry => entry[prefix.Length..]));
    }

    [RelayCommand]
    private void ToggleIgnore(PackageItemViewModel? item)
    {
        if (item is null || !item.Model.Installed)
            return;
        // Only backends whose upgrade flow can honour a per-package ignore
        // expose this action.
        if (item.Model.Backend is not (Backend.Pacman or Backend.Aur or Backend.Apt
            or Backend.Flatpak or Backend.Cargo))
            return;
        var key = IgnoreKey(item.Model.Backend, IgnoreIdentity(item.Model));
        var wasIgnored = IsIgnored(item.Model);
        if (wasIgnored)
        {
            _ignoredPackages.Remove(key);
            if (item.Model.Backend == Backend.Flatpak)
                _ignoredPackages.Remove(IgnoreKey(Backend.Flatpak, item.Model.Name));
        }
        else
        {
            _ignoredPackages.Add(key);
        }
        item.Model.Ignored = !wasIgnored;
        SaveIgnoredPackages();
        ApplyUpdatesToModels();
        item.Refresh();
        ApplyFilter();
        UpdateCounters();
        RebuildDetail(item);
        StatusMessage = item.Model.Ignored
            ? Loc.T("%1 will no longer be upgraded", item.Name)
            : Loc.T("%1 will be upgraded again", item.Name);
    }

    private void ApplyBackendSettings()
    {
        _manager.SetBackendEnabled(Backend.Pacman, _pacmanEnabled);
        _manager.SetBackendEnabled(Backend.Aur, _aurEnabled);
        _manager.SetBackendEnabled(Backend.Apt, _aptEnabled);
        _manager.SetAurHelper(_config.GetString("General", "AurHelper"));
        _manager.SetBackendEnabled(Backend.Flatpak, _flatpakEnabled);
        _manager.SetBackendEnabled(Backend.Cargo, _cargoEnabled);
        _manager.SetBackendEnabled(Backend.Mise, _miseEnabled);
        _manager.SetBackendEnabled(Backend.Rustup, _rustupEnabled);
        _manager.SetBackendEnabled(Backend.Fvm, _fvmEnabled);
        _manager.SetProxy(_proxy);
        _manager.SetQueryTimeout(_config.GetInt("General", "CommandTimeout", 30));
        _manager.SetDownloadTimeout(_config.GetInt("General", "DownloadTimeout", 3600));
        _manager.SetNetworkRetries(_config.GetInt("General", "NetworkRetries", 2));
        _manager.SetParallelUninstall(
            _config.GetBool("General", "ParallelUninstall", true));
        SyncIgnoredPackagesToManager();
        _online.SetProxy(_proxy);
    }
}
