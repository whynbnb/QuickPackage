using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>One installed AppImage shown in the AppImage manager.</summary>
public sealed class AppImageItemViewModel : IDisposable
{
    private readonly PackageTagStore _tags;

    public AppImageItemViewModel(AppImageEntry entry, PackageTagStore tags)
    {
        Entry = entry;
        _tags = tags;
        Icon = LoadIcon(entry.IconPath);
        RefreshTags();
    }

    public AppImageEntry Entry { get; }

    public IReadOnlyList<string> Tags { get; private set; } = [];
    public bool HasTags => Tags.Count > 0;
    public string TagsText => string.Join(", ", Tags.Select(PackageTagStore.DisplayTag));

    public void RefreshTags()
    {
        var name = Entry.Name.Length > 0 ? Entry.Name : Entry.Id;
        Tags = _tags.TagsFor(Backend.AppImage, name, name);
    }

    public string Name => Entry.Name;

    public string VersionText => Entry.Version.Length > 0
        ? Entry.Version
        : Loc.T("Unknown version");

    public string SizeText => HumanSize.Format(Entry.Size);

    public string Subtitle => VersionText + " · " + SizeText;

    public string DescriptionText => Entry.Description.Length > 0
        ? Entry.Description
        : Loc.T("No description");

    public string Initial => Name.Length > 0
        ? Name[..1].ToUpperInvariant()
        : "?";

    public Bitmap? Icon { get; }

    public bool HasIcon => Icon is not null;

    public bool ShowPlaceholder => Icon is null;

    public void Dispose() => Icon?.Dispose();

    private static Bitmap? LoadIcon(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".webp"))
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

/// <summary>Lists, installs and removes AppImage files.</summary>
public partial class AppImagesViewModel : ObservableObject
{
    private readonly AppImageManager _manager;
    private readonly PackageTagStore _tags;
    private readonly Func<TagEditorViewModel, Task<bool>>? _editTags;

    public AppImagesViewModel(
        AppImageManager manager,
        PackageTagStore tags,
        Func<TagEditorViewModel, Task<bool>>? editTags = null)
    {
        _manager = manager;
        _tags = tags;
        _editTags = editTags;
        Load();
    }

    public ObservableCollection<AppImageItemViewModel> Items { get; } = [];

    public ObservableCollection<DetailFieldViewModel> DetailFields { get; } = [];

    /// <summary>
    /// Raised after an AppImage is installed or removed, so the shell can
    /// refresh the catalogue snapshots rely on.
    /// </summary>
    public event Action? InstalledSetChanged;

    /// <summary>Raised after the tags of an AppImage were edited.</summary>
    public event Action? TagsChanged;

    [ObservableProperty]
    private AppImageItemViewModel? _selectedAppImage;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    public bool HasSelection => SelectedAppImage is not null;

    public string DetailName => SelectedAppImage?.Name ?? string.Empty;

    public string DetailVersion => SelectedAppImage?.VersionText ?? string.Empty;

    public string DetailDescription => SelectedAppImage?.DescriptionText ?? string.Empty;

    public string DetailInitial => SelectedAppImage?.Initial ?? "?";

    public Avalonia.Media.Imaging.Bitmap? DetailIcon => SelectedAppImage?.Icon;

    public bool DetailHasIcon => SelectedAppImage?.HasIcon == true;

    public bool DetailShowPlaceholder => SelectedAppImage?.ShowPlaceholder == true;

    public string DetailTagsText => SelectedAppImage?.TagsText ?? string.Empty;

    public bool HasDetailTags => DetailTagsText.Length > 0;

    public bool CanEditTags => _editTags is not null;
    public string EditTagsText => Loc.T("Edit tags…");

    public bool ShowEmpty => Items.Count == 0 && !IsBusy;

    public string Title => Loc.T("AppImages");
    public string Subtitle => Loc.T("Read and integrate AppImage files");
    public string AddText => Loc.T("Install AppImage…");
    public string InspectText => Loc.T("Read AppImage…");
    public string RefreshText => Loc.T("Refresh");
    public string CloseText => Loc.T("Close");
    public string RunText => Loc.T("Run");
    public string OpenFolderText => Loc.T("Open folder");
    public string RemoveText => Loc.T("Remove");
    public string EmptyText => Loc.T("No AppImages installed");
    public string EmptyHint => Loc.T("Add an AppImage file to integrate it into the application menu.");
    public string SelectHint => Loc.T("Select an AppImage to see details");
    public string BrowseText => Loc.T("AppImage file");

    partial void OnSelectedAppImageChanged(AppImageItemViewModel? value)
    {
        RebuildDetail(value);
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(DetailName));
        OnPropertyChanged(nameof(DetailVersion));
        OnPropertyChanged(nameof(DetailDescription));
        OnPropertyChanged(nameof(DetailInitial));
        OnPropertyChanged(nameof(DetailIcon));
        OnPropertyChanged(nameof(DetailHasIcon));
        OnPropertyChanged(nameof(DetailShowPlaceholder));
        OnPropertyChanged(nameof(DetailTagsText));
        OnPropertyChanged(nameof(HasDetailTags));
    }

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(ShowEmpty));

    /// <summary>Rebuilds localized labels and row text after a language switch.</summary>
    public void RefreshLocalization()
    {
        Load();
        OnPropertyChanged(nameof(CanEditTags));
        OnPropertyChanged(nameof(EditTagsText));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(AddText));
        OnPropertyChanged(nameof(InspectText));
        OnPropertyChanged(nameof(RefreshText));
        OnPropertyChanged(nameof(CloseText));
        OnPropertyChanged(nameof(RunText));
        OnPropertyChanged(nameof(OpenFolderText));
        OnPropertyChanged(nameof(RemoveText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(SelectHint));
        OnPropertyChanged(nameof(BrowseText));
    }

    public void Load()
    {
        var selectedId = SelectedAppImage?.Entry.Id;
        var previous = Items.ToList();
        Items.Clear();
        foreach (var item in previous)
            item.Dispose();
        foreach (var entry in _manager.LoadInstalled())
            Items.Add(new AppImageItemViewModel(entry, _tags));

        SelectedAppImage = selectedId is null
            ? Items.FirstOrDefault()
            : Items.FirstOrDefault(item => item.Entry.Id == selectedId)
                ?? Items.FirstOrDefault();
        SummaryText = Loc.T("%1 AppImages installed", Items.Count);
        StatusMessage = Items.Count == 0
            ? EmptyText
            : Loc.T("Ready");
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(HasSelection));
    }

    public void Dispose()
    {
        foreach (var item in Items)
            item.Dispose();
        Items.Clear();
    }

    /// <summary>Reads metadata without installing anything.</summary>
    public async Task<AppImageInspection> InspectAsync(string path)
    {
        if (IsBusy)
            return new AppImageInspection { SourcePath = path, Error = Loc.T("Busy") };
        IsBusy = true;
        StatusMessage = Loc.T("Reading AppImage…");
        try
        {
            var inspection = await _manager.InspectAsync(path, CancellationToken.None);
            StatusMessage = inspection.Ok
                ? Loc.T("Read %1", inspection.Name)
                : inspection.Error;
            return inspection;
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
            return new AppImageInspection { SourcePath = path, Error = exception.Message };
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> InstallAsync(AppImageInspection inspection)
    {
        if (IsBusy || !inspection.Ok)
            return false;
        IsBusy = true;
        StatusMessage = Loc.T("Installing AppImage…");
        try
        {
            var entry = await _manager.InstallAsync(inspection, CancellationToken.None);
            Load();
            SelectedAppImage = Items.FirstOrDefault(item => item.Entry.Id == entry.Id)
                ?? SelectedAppImage;
            StatusMessage = Loc.T("AppImage installed");
            InstalledSetChanged?.Invoke();
            return true;
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task EditTagsAsync()
    {
        if (IsBusy || SelectedAppImage is not { } item || _editTags is null)
            return;
        var name = item.Entry.Name.Length > 0 ? item.Entry.Name : item.Entry.Id;
        var viewModel = new TagEditorViewModel(
            _tags, Backend.AppImage, name, name);
        if (!await _editTags(viewModel))
            return;
        // Reloading rebuilds the row view models so their tag text updates.
        Load();
        TagsChanged?.Invoke();
    }

    public bool RemoveSelected()
    {
        if (IsBusy || SelectedAppImage is not { } item)
            return false;
        try
        {
            _manager.Remove(item.Entry);
            Load();
            StatusMessage = Loc.T("AppImage removed");
            InstalledSetChanged?.Invoke();
            return true;
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
            return false;
        }
    }

    public void RunSelected()
    {
        if (IsBusy || SelectedAppImage is not { } item)
            return;
        try
        {
            AppImageManager.Run(item.Entry);
            StatusMessage = Loc.T("Started %1", item.Name);
        }
        catch (Exception exception)
        {
            StatusMessage = Loc.T("Could not run %1: %2", item.Name, exception.Message);
        }
    }

    public void OpenSelectedFolder()
    {
        if (IsBusy || SelectedAppImage is not { } item)
            return;
        try
        {
            AppImageManager.OpenFolder(item.Entry);
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
    }

    /// <summary>Message shown while asking whether to install an inspected file.</summary>
    public string InstallQuestion(AppImageInspection inspection)
        => Loc.T("Install %1 into the application menu?", inspection.Name);

    public string ReadSummary(AppImageInspection inspection)
        => inspection.Name.Length > 0 ? inspection.Name : Path.GetFileName(inspection.SourcePath);

    public string InspectionDetails(AppImageInspection inspection)
    {
        var lines = new List<string>
        {
            Loc.T("File:") + " " + inspection.SourcePath,
            Loc.T("Size:") + " " + HumanSize.Format(inspection.Size),
            Loc.T("Version:") + " " + (inspection.Version.Length > 0
                ? inspection.Version
                : Loc.T("Unknown version")),
        };
        if (inspection.Architecture.Length > 0)
            lines.Add(Loc.T("Architecture:") + " " + inspection.Architecture);
        if (inspection.DesktopFileName.Length > 0)
            lines.Add(Loc.T("Desktop entry:") + " " + inspection.DesktopFileName);
        if (inspection.Categories.Length > 0)
            lines.Add(Loc.T("Categories:") + " " + inspection.Categories);
        if (inspection.Exec.Length > 0)
            lines.Add(Loc.T("Startup command:") + " " + inspection.Exec);
        if (inspection.Description.Length > 0)
            lines.Add(Loc.T("Description:") + " " + inspection.Description);
        return string.Join(Environment.NewLine, lines);
    }

    private void RebuildDetail(AppImageItemViewModel? item)
    {
        DetailFields.Clear();
        if (item is null)
            return;

        var entry = item.Entry;
        DetailFields.Add(DetailFieldViewModel.Plain(Loc.T("Version:"), item.VersionText));
        DetailFields.Add(DetailFieldViewModel.Plain(Loc.T("Size:"), item.SizeText));
        if (entry.Description.Length > 0)
        {
            DetailFields.Add(DetailFieldViewModel.Plain(
                Loc.T("Description:"), entry.Description));
        }
        if (entry.Architecture.Length > 0)
        {
            DetailFields.Add(DetailFieldViewModel.Plain(
                Loc.T("Architecture:"), entry.Architecture));
        }
        DetailFields.Add(DetailFieldViewModel.Plain(
            Loc.T("Installed:"),
            entry.InstalledAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm")));
        DetailFields.Add(DetailFieldViewModel.Plain(
            Loc.T("Desktop entry:"),
            File.Exists(entry.DesktopFilePath)
                ? Loc.T("Integrated")
                : Loc.T("Not integrated")));
        if (entry.Categories.Length > 0)
        {
            DetailFields.Add(DetailFieldViewModel.Plain(
                Loc.T("Categories:"), entry.Categories));
        }
        if (entry.Exec.Length > 0)
        {
            DetailFields.Add(DetailFieldViewModel.Plain(
                Loc.T("Startup command:"), entry.Exec));
        }
        DetailFields.Add(DetailFieldViewModel.Plain(Loc.T("File:"), entry.FilePath));
        if (entry.OriginalFileName.Length > 0)
        {
            DetailFields.Add(DetailFieldViewModel.Plain(
                Loc.T("Original file:"), entry.OriginalFileName));
        }
    }
}
