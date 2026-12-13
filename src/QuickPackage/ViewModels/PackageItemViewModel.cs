using System.Globalization;
using System.Windows.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>A single package card. Wraps a <see cref="Package"/> and exposes display data.</summary>
public partial class PackageItemViewModel : ObservableObject
{
    private static readonly Dictionary<(uint, byte), IBrush> BrushCache = [];
    private static readonly IRelayCommand NoopCommand = new RelayCommand(() => { });

    private readonly PackageTagStore _tagStore;
    private IReadOnlyList<PackageTagViewModel> _tags = [];
    private IReadOnlyList<string>? _groups;
    private IReadOnlyList<DependencyViewModel>? _groupChips;
    private readonly IRelayCommand<string>? _filterByGroup;
    private DesktopAppIndex _desktopApps = DesktopAppIndex.Empty;
    private bool _showDesktopTag;
    private bool _showLanguageTags;

    public Package Model { get; }

    public ICommand? InstallCommand { get; init; }
    public ICommand? UninstallCommand { get; init; }
    public ICommand? UpdateCommand { get; init; }
    public ICommand? FilesCommand { get; init; }
    public ICommand? MakeExplicitCommand { get; init; }
    public ICommand? MakeDependencyCommand { get; init; }
    public ICommand? ToggleFavoriteCommand { get; init; }
    public ICommand? EditTagsCommand { get; init; }
    public ICommand? ToggleIgnoreCommand { get; init; }
    public ICommand? CopyNameCommand { get; init; }
    public ICommand? OpenAurCommand { get; init; }
    public ICommand? DownloadCommand { get; init; }
    public ICommand? ReinstallCommand { get; init; }
    public ICommand? DowngradeCommand { get; init; }

    public string InstallText => Loc.T("Install");
    public string UninstallText => Loc.T("Uninstall");
    public string UpdateText => Loc.T("Update");
    public string FilesText => Loc.T("Files");
    public string MakeExplicitText => Loc.T("Make Explicit");
    public string MakeDependencyText => Loc.T("Mark as Dependency");
    public string FavoriteToggleText => _tagStore.IsFavorite(
            Model.Backend, Model.PackageId, Model.Name)
        ? Loc.T("Remove from favorites")
        : Loc.T("Add to favorites");
    public string EditTagsText => Loc.T("Edit tags…");
    public string IgnoreText => Model.Ignored ? Loc.T("Cancel ignored updates") : Loc.T("Ignore updates");
    public string CopyNameText => Loc.T("Copy package name");
    public string OpenAurText => Loc.T("Open AUR page");
    public string DownloadText => Loc.T("Download only");
    public string ReinstallText => Loc.T("Reinstall");
    public string DowngradeText => Loc.T("Downgrade…");

    public bool ShowInstallAction => !Model.Installed;
    public bool ShowInstalledActions => Model.Installed;
    /// <summary>
    /// The context menu only offers an update when the last update check
    /// marked this row; updating is a whole-pass operation for several
    /// backends, so it must not be offered on idle rows.
    /// </summary>
    public bool ShowUpdateAction => Model.Installed
        && Model.Status == PackageStatus.NeedsUpdate;
    public bool ShowAurAction => Model.Backend == Backend.Aur;
    public bool ShowFilesAction => Model.Installed
        && Model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt;
    public bool ShowMakeExplicitAction => Model.Installed
        && Model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt
        && !Model.Explicit;
    public bool ShowMakeDependencyAction => Model.Installed
        && Model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt
        && Model.Explicit;
    /// <summary>
    /// Ignoring is honoured per package for pacman/AUR (--ignore), APT
    /// (explicit upgrade list) and for backends whose upgrades are per package
    /// (Flatpak, cargo). mise and rustup upgrade every tool in one pass, so the
    /// setting cannot be applied and the action is hidden.
    /// </summary>
    public bool ShowIgnoreAction => Model.Installed
        && Model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt
            or Backend.Flatpak or Backend.Cargo;
    public bool ShowDownloadAction => Model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt;
    public bool ShowReinstallAction => Model.Installed;
    public bool ShowDowngradeAction => Model.Installed
        && Model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt;

    public PackageItemViewModel(
        Package model, PackageTagStore tagStore, DesktopAppIndex desktopApps,
        bool showDesktopTag, bool showLanguageTags,
        IRelayCommand<string>? filterByGroup = null)
    {
        Model = model;
        _tagStore = tagStore;
        _desktopApps = desktopApps;
        _showDesktopTag = showDesktopTag;
        _showLanguageTags = showLanguageTags;
        _filterByGroup = filterByGroup;
        _isSelected = model.Selected;
        // The build date never changes for a package, so the age check only
        // needs to run once instead of on every filter pass.
        BuildIsOld = model.Backend is Backend.Pacman or Backend.Aur
            && HumanDate.TryParse(model.BuildDate, out var built)
            && built < DateTime.Now.AddYears(-1);
        RefreshTags();
    }

    /// <summary>Current custom tags, favourite first when the package has one.</summary>
    public IReadOnlyList<PackageTagViewModel> Tags => _tags;

    public bool HasTags => _tags.Count > 0;

    public string TagsText => string.Join(", ", _tags.Select(tag => tag.Text));

    public bool HasTag(string tag)
        => _tags.Any(item => string.Equals(item.Tag, tag, StringComparison.OrdinalIgnoreCase));

    /// <summary>Rebuilds the cached pills after the shared tag store changed.</summary>
    public void RefreshTags()
    {
        var tags = _tagStore
            .TagsFor(Model.Backend, Model.PackageId, Model.Name)
            .ToList();
        if (_showDesktopTag
            && _desktopApps.IsDesktopApp(
                Model.Backend, Model.PackageId, Model.Name, Model.Installed)
            && !tags.Contains(PackageTagStore.DesktopApp, StringComparer.Ordinal))
        {
            // Keep the automatic tag next to the favourite star instead of
            // letting it move around with the user-defined tag order.
            var index = tags.Count > 0
                && string.Equals(tags[0], PackageTagStore.Favorite, StringComparison.Ordinal)
                ? 1
                : 0;
            tags.Insert(index, PackageTagStore.DesktopApp);
        }
        if (_showLanguageTags
            && PackageLanguages.TagFor(Model.Name) is { } language
            && !tags.Contains(language, StringComparer.Ordinal))
        {
            var index = tags.Count > 0
                && string.Equals(tags[0], PackageTagStore.Favorite, StringComparison.Ordinal)
                ? 1
                : 0;
            tags.Insert(index, language);
        }
        _tags = tags.Select(tag => new PackageTagViewModel(tag)).ToList();
        OnPropertyChanged(nameof(Tags));
        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(TagsText));
        OnPropertyChanged(nameof(FavoriteToggleText));
    }

    /// <summary>Applies a new detection result and visibility setting.</summary>
    public void SetDesktopApp(DesktopAppIndex index, bool show)
    {
        if (ReferenceEquals(_desktopApps, index) && _showDesktopTag == show)
            return;
        var before = _showDesktopTag
            && _desktopApps.IsDesktopApp(
                Model.Backend, Model.PackageId, Model.Name, Model.Installed);
        var after = show
            && index.IsDesktopApp(
                Model.Backend, Model.PackageId, Model.Name, Model.Installed);
        _desktopApps = index;
        _showDesktopTag = show;
        // Keep the toggle cheap on a list with thousands of rows: only rows
        // whose automatic tag actually changed need a new pill list.
        if (before != after)
            RefreshTags();
    }

    /// <summary>Applies the language-package tag visibility setting.</summary>
    public void SetLanguageTags(bool show)
    {
        if (_showLanguageTags == show)
            return;
        _showLanguageTags = show;
        // Only rows that can carry the automatic tag need a new pill list.
        if (PackageLanguages.TagFor(Model.Name) is not null)
            RefreshTags();
    }

    /// <summary>True when a pacman/AUR package was built more than a year ago.</summary>
    public bool BuildIsOld { get; }

    /// <summary>Set by the view model from the setting and <see cref="BuildIsOld"/>.</summary>
    [ObservableProperty]
    private bool _showBuildAge;

    public string BuildAgeText => Loc.T("Built %1", HumanDate.FormatDate(Model.BuildDate));

    public string BuildAgeTooltip => Loc.T("Build time: %1", HumanDate.Format(Model.BuildDate));

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Checkboxes only appear while the list is filtered to updates.</summary>
    [ObservableProperty]
    private bool _showSelection;

    /// <summary>
    /// The active search matches this package name exactly. Set by the filter
    /// so the row can stand out from the surrounding prefix/substring matches.
    /// </summary>
    [ObservableProperty]
    private bool _isExactMatch;

    partial void OnIsSelectedChanged(bool value) => Model.Selected = value;

    public string Name => Model.Name;

    public string ExactMatchText => Loc.T("Exact match");

    public string VersionText => Model.NewVersion.Length == 0
        ? Model.Version
        : $"{(Model.Version.Length == 0 ? "—" : Model.Version)} → {Model.NewVersion}";

    public bool HasOrigin => !HideOrigin && Model.Origin.Length > 0;

    /// <summary>
    /// Isolated backend scopes only list one backend, so every row shares the
    /// same origin and repeating it on each row adds no information.
    /// </summary>
    [ObservableProperty]
    private bool _hideOrigin;

    partial void OnHideOriginChanged(bool value)
        => OnPropertyChanged(nameof(HasOrigin));

    public string OriginText => Model.Origin;

    public IBrush OriginBackground
    {
        get
        {
            var (r, g, b) = OriginColor;
            return Brush(r, g, b, 40);
        }
    }

    public IBrush OriginBorderBrush
    {
        get
        {
            var (r, g, b) = OriginColor;
            return Brush(r, g, b, 115);
        }
    }

    public IBrush OriginForeground
    {
        get
        {
            var (r, g, b) = OriginColor;
            return Brush(r, g, b, 255);
        }
    }

    /// <summary>Only installed system packages carry an install reason.</summary>
    public bool ShowInstallReason => Model.Installed
        && Model.Backend is Backend.Pacman or Backend.Aur or Backend.Apt;

    public string InstallReasonText => Model.Explicit
        ? Loc.T("Explicit")
        : Loc.T("Dependency");

    public bool ShowOrphan => Model.Orphan;

    public string OrphanText => Loc.T("Orphan");

    /// <summary>Pacman package groups, shown as pills in the list and detail pane.</summary>
    public IReadOnlyList<string> Groups => _groups ??= Model.Groups
        .Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    public bool HasGroups => Groups.Count > 0;

    /// <summary>Clickable group chips that filter the list to the chosen group.</summary>
    public IReadOnlyList<DependencyViewModel> GroupChips => _groupChips ??= Groups
        .Select(group => new DependencyViewModel
        {
            Name = group,
            NavigateCommand = _filterByGroup is null
                ? NoopCommand
                : new RelayCommand(() => _filterByGroup.Execute(group)),
        })
        .ToList();

    public bool HasGroup(string group)
        => Groups.Any(item => string.Equals(item, group, StringComparison.Ordinal));

    public string GroupsText => string.Join(", ", Groups);

    public IBrush ReasonBackground
    {
        get
        {
            var (r, g, b) = ReasonColor;
            return Brush(r, g, b, 40);
        }
    }

    public IBrush ReasonBorderBrush
    {
        get
        {
            var (r, g, b) = ReasonColor;
            return Brush(r, g, b, 115);
        }
    }

    public IBrush ReasonForeground
    {
        get
        {
            var (r, g, b) = ReasonColor;
            return Brush(r, g, b, 255);
        }
    }

    private (byte R, byte G, byte B) ReasonColor => Model.Explicit
        ? ((byte)46, (byte)160, (byte)120)
        : ((byte)214, (byte)132, (byte)40);

    /// <summary>"id · description", with empty parts omitted.</summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string>(2);
            if (Model.PackageId.Length > 0 && Model.PackageId != Model.Name)
                parts.Add(Model.PackageId);
            if (Model.Description.Length > 0)
                parts.Add(Model.Description);
            return string.Join(" · ", parts);
        }
    }

    /// <summary>AUR votes and popularity are useful quality signals in the AUR list.</summary>
    public bool ShowAurMetrics => Model.Backend == Backend.Aur
        && (Model.Votes > 0 || Model.Popularity > 0);

    public string AurMetricsText =>
        $"▲ {Model.Votes}   ★ {Model.Popularity.ToString("0.##", CultureInfo.InvariantCulture)}";

    public string AurMetricsTooltip => Loc.T(
        "Votes: %1 · Popularity: %2", Model.Votes,
        Model.Popularity.ToString("0.##", CultureInfo.InvariantCulture));

    public bool IsOutOfDate => Model.Backend == Backend.Aur && Model.OutOfDate;

    public string OutOfDateText => Loc.T("Out of date");

    /// <summary>Refreshes the AUR-only values after the archive metadata is merged.</summary>
    public void RefreshAurMetadata()
    {
        OnPropertyChanged(nameof(ShowAurMetrics));
        OnPropertyChanged(nameof(AurMetricsText));
        OnPropertyChanged(nameof(AurMetricsTooltip));
        OnPropertyChanged(nameof(IsOutOfDate));
        OnPropertyChanged(nameof(OutOfDateText));
    }

    public string TagText => Model.Foreign ? Loc.T("AUR") : BackendInfo.DisplayName(Model.Backend);

    /// <summary>
    /// The tag repeats the backend the whole list already belongs to. It is
    /// hidden inside a single-backend scope (and for system rows in the main
    /// scope); AUR rows keep theirs because they are mixed into that list.
    /// </summary>
    [ObservableProperty]
    private bool _hideBackendTag;

    public bool ShowTag => !HideBackendTag;

    partial void OnHideBackendTagChanged(bool value)
        => OnPropertyChanged(nameof(ShowTag));

    public FontWeight TagFontWeight => Model.Foreign ? FontWeight.Bold : FontWeight.Normal;

    public IBrush TagBackground
    {
        get
        {
            var (r, g, b) = TagColor;
            return Brush(r, g, b, Model.Foreign ? (byte)70 : (byte)45);
        }
    }

    public IBrush TagForeground
    {
        get
        {
            var (r, g, b) = TagColor;
            return Brush(r, g, b, 255);
        }
    }

    /// <summary>
    /// True in the mixed All / Not installed scopes, where most rows are not
    /// installed: only the installed minority gets a badge.
    /// </summary>
    [ObservableProperty]
    private bool _labelInstalledOnly;

    partial void OnLabelInstalledOnlyChanged(bool value)
        => OnPropertyChanged(nameof(ShowBadge));

    public bool ShowBadge =>
        Model.Installed
            ? Model.Status != PackageStatus.Idle || Model.Ignored || LabelInstalledOnly
            : !LabelInstalledOnly;

    public string BadgeText => !Model.Installed
        ? Loc.T("Not installed")
        : Model.Ignored && Model.Status == PackageStatus.Idle
            ? Loc.T("Ignored")
            : Model.Status switch
            {
                PackageStatus.NeedsUpdate => Loc.T("Update"),
                PackageStatus.Installed => Loc.T("Installed"),
                PackageStatus.Updating => Loc.T("Updating…"),
                PackageStatus.Removing => Loc.T("Removing…"),
                PackageStatus.Failed => Loc.T("Failed"),
                // Only reachable when the installed minority is labelled.
                _ => Loc.T("Installed"),
            };

    public IBrush BadgeBackground
    {
        get
        {
            if (!Model.Installed)
                return Brush(120, 128, 140, 45);
            if (Model.Ignored && Model.Status == PackageStatus.Idle)
                return Brush(120, 128, 140, 45);
            var (r, g, b) = Model.Status switch
            {
                PackageStatus.NeedsUpdate => (246, 116, 0),
                PackageStatus.Failed => (200, 40, 40),
                _ => (0, 120, 210),
            };
            return Brush((byte)r, (byte)g, (byte)b, 45);
        }
    }

    public IBrush BadgeForeground
    {
        get
        {
            if (!Model.Installed)
                return Brush(100, 108, 120, 255);
            var (r, g, b) = Model.Status switch
            {
                PackageStatus.NeedsUpdate => (226, 100, 0),
                PackageStatus.Failed => (200, 40, 40),
                _ => (0, 110, 190),
            };
            return Brush((byte)r, (byte)g, (byte)b, 255);
        }
    }

    private (byte R, byte G, byte B) OriginColor
    {
        get
        {
            if (Model.Foreign)
                return ((byte)130, (byte)80, (byte)223);

            var origin = Model.Origin.Trim();
            if (origin.Length == 0)
                return TagColor;

            switch (origin.ToLowerInvariant())
            {
                case "core": return ((byte)214, (byte)86, (byte)73);
                case "extra": return ((byte)56, (byte)121, (byte)216);
                case "multilib": return ((byte)46, (byte)160, (byte)120);
                case "community": return ((byte)72, (byte)160, (byte)92);
                case "chaotic-aur": return ((byte)170, (byte)90, (byte)200);
                case "flathub": return ((byte)64, (byte)160, (byte)140);
                case "crates.io": return ((byte)207, (byte)90, (byte)33);
                case "stable": return ((byte)198, (byte)45, (byte)66);
                case "stable-security":
                case "trixie-security":
                case "bookworm-security":
                    return ((byte)160, (byte)35, (byte)55);
                case "stable-updates":
                case "trixie-updates":
                case "bookworm-updates":
                    return ((byte)56, (byte)121, (byte)216);
                case "local": return ((byte)120, (byte)128, (byte)140);
            }

            // Developer tool origins (e.g. FVM's "global") keep their
            // backend's colour so the two tags still read as a pair.
            if (Model.Backend is not (Backend.Pacman or Backend.Apt))
                return TagColor;

            // Unknown repository: pick a stable colour from the name.
            var hash = 0;
            foreach (var c in origin)
                hash = unchecked(hash * 31 + c);
            return OriginPalette[(hash & 0x7FFFFFFF) % OriginPalette.Length];
        }
    }

    private static readonly (byte R, byte G, byte B)[] OriginPalette =
    [
        ((byte)56, (byte)121, (byte)216),
        ((byte)214, (byte)86, (byte)73),
        ((byte)46, (byte)160, (byte)120),
        ((byte)170, (byte)90, (byte)200),
        ((byte)214, (byte)132, (byte)40),
        ((byte)56, (byte)150, (byte)190),
        ((byte)190, (byte)80, (byte)130),
        ((byte)120, (byte)140, (byte)60),
    ];

    private (byte R, byte G, byte B) TagColor => Model.Foreign
        ? ((byte)130, (byte)80, (byte)223)
        : Model.Backend switch
        {
            Backend.Pacman => ((byte)56, (byte)121, (byte)216),
            Backend.Flatpak => ((byte)64, (byte)160, (byte)140),
            Backend.Cargo => ((byte)207, (byte)90, (byte)33),
            Backend.Mise => ((byte)190, (byte)145, (byte)0),
            Backend.Rustup => ((byte)190, (byte)70, (byte)110),
            Backend.Fvm => ((byte)100, (byte)115, (byte)165),
            Backend.Apt => ((byte)190, (byte)40, (byte)80),
            _ => ((byte)120, (byte)120, (byte)120),
        };

    private static IBrush Brush(byte r, byte g, byte b, byte a)
    {
        var key = ((uint)(r << 16 | g << 8 | b), a);
        if (!BrushCache.TryGetValue(key, out var brush))
        {
            brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            BrushCache[key] = brush;
        }
        return brush;
    }

    /// <summary>Re-evaluates the display properties after the model changed (e.g. updates).</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(HasOrigin));
        OnPropertyChanged(nameof(OriginText));
        OnPropertyChanged(nameof(OriginBackground));
        OnPropertyChanged(nameof(OriginBorderBrush));
        OnPropertyChanged(nameof(OriginForeground));
        OnPropertyChanged(nameof(ShowInstallReason));
        OnPropertyChanged(nameof(InstallReasonText));
        OnPropertyChanged(nameof(ShowOrphan));
        OnPropertyChanged(nameof(OrphanText));
        _groups = null;
        _groupChips = null;
        OnPropertyChanged(nameof(Groups));
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(GroupsText));
        OnPropertyChanged(nameof(GroupChips));
        OnPropertyChanged(nameof(ReasonBackground));
        OnPropertyChanged(nameof(ReasonBorderBrush));
        OnPropertyChanged(nameof(ReasonForeground));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(TagText));
        OnPropertyChanged(nameof(TagFontWeight));
        OnPropertyChanged(nameof(TagBackground));
        OnPropertyChanged(nameof(TagForeground));
        OnPropertyChanged(nameof(BuildAgeText));
        OnPropertyChanged(nameof(BuildAgeTooltip));
        RefreshAurMetadata();
        OnPropertyChanged(nameof(ShowBadge));
        OnPropertyChanged(nameof(BadgeText));
        RefreshTags();
        OnPropertyChanged(nameof(BadgeBackground));
        OnPropertyChanged(nameof(BadgeForeground));
        OnPropertyChanged(nameof(IgnoreText));
        OnPropertyChanged(nameof(InstallText));
        OnPropertyChanged(nameof(UninstallText));
        OnPropertyChanged(nameof(UpdateText));
        OnPropertyChanged(nameof(FilesText));
        OnPropertyChanged(nameof(MakeExplicitText));
        OnPropertyChanged(nameof(MakeDependencyText));
        OnPropertyChanged(nameof(CopyNameText));
        OnPropertyChanged(nameof(OpenAurText));
        OnPropertyChanged(nameof(DownloadText));
        OnPropertyChanged(nameof(ReinstallText));
        OnPropertyChanged(nameof(DowngradeText));
        OnPropertyChanged(nameof(InstallReasonText));
        OnPropertyChanged(nameof(OrphanText));
        OnPropertyChanged(nameof(ShowInstallAction));
        OnPropertyChanged(nameof(ShowInstalledActions));
        OnPropertyChanged(nameof(ShowUpdateAction));
        OnPropertyChanged(nameof(ShowAurAction));
        OnPropertyChanged(nameof(ShowFilesAction));
        OnPropertyChanged(nameof(ShowMakeExplicitAction));
        OnPropertyChanged(nameof(ShowMakeDependencyAction));
        OnPropertyChanged(nameof(ShowIgnoreAction));
        OnPropertyChanged(nameof(ShowDownloadAction));
        OnPropertyChanged(nameof(ShowReinstallAction));
        OnPropertyChanged(nameof(ShowDowngradeAction));
    }
}
