using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

public sealed partial class NewsItemViewModel
{
    public required string Title { get; init; }
    public required string DateText { get; init; }
    public required string Summary { get; init; }
    public required string Url { get; init; }

    public string OpenText => Loc.T("Open");

    [RelayCommand]
    private void Open() => Loc.OpenUrl(Url);
}

/// <summary>
/// Official Arch announcements from the project news feed, or the Chinese
/// translations published by the Arch Linux CN community.
/// </summary>
public partial class NewsViewModel : ObservableObject
{
    private readonly OnlineService _online;
    private readonly Config _config;
    private bool _suppressSourceChange;
    private int _refreshGeneration;

    public NewsViewModel(OnlineService online, Config config, bool refreshOnCreate = true)
    {
        _online = online;
        _config = config;
        Sources =
        [
            new OptionItem
            {
                Value = "official",
                Label = Loc.T("Official news (English)"),
            },
            new OptionItem
            {
                Value = "zh",
                Label = Loc.T("Chinese news (Arch Linux CN)"),
            },
        ];

        var saved = _config.GetString(
            "General", "NewsSource", Loc.IsChinese ? "zh" : "official");
        _suppressSourceChange = true;
        SelectedSource = Sources.FirstOrDefault(source => source.Value == saved)
            ?? Sources[0];
        _suppressSourceChange = false;
        if (refreshOnCreate)
            _ = RefreshAsync();
    }

    public IReadOnlyList<OptionItem> Sources { get; }

    [ObservableProperty]
    private OptionItem? _selectedSource;

    partial void OnSelectedSourceChanged(OptionItem? value)
    {
        if (_suppressSourceChange || value is null)
            return;
        _config.Set("General", "NewsSource", value.Value);
        _config.Save();
        _ = RefreshAsync();
    }

    public ObservableCollection<NewsItemViewModel> News { get; } = [];

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasNews;

    public string Title => Loc.T("Arch news");
    public string Subtitle => Loc.T("Announcements that may require manual intervention");
    public string NewsEmptyText => Loc.T("No news available");
    public string RefreshText => Loc.T("Refresh");
    public string CloseText => Loc.T("Close");
    public string SourceLabel => Loc.T("Source:");
    public string SourceHint => Loc.T(
        "Official news is English-only; Arch Linux CN publishes community translations.");

    [RelayCommand]
    private async Task RefreshAsync()
    {
        // A source change can start a new load while the previous one is still
        // running. The generation makes the newest request win.
        var generation = ++_refreshGeneration;
        IsBusy = true;
        StatusMessage = Loc.T("Loading Arch news…");
        try
        {
            var chinese = SelectedSource?.Value == "zh";
            var news = await _online.GetArchNewsAsync(chinese, CancellationToken.None);
            if (generation != _refreshGeneration)
                return;

            News.Clear();
            foreach (var item in news)
            {
                News.Add(new NewsItemViewModel
                {
                    Title = item.Title,
                    DateText = item.Date?.LocalDateTime.ToString(
                        "yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
                    Summary = item.Summary,
                    Url = item.Url,
                });
            }
            HasNews = News.Count > 0;
            StatusMessage = Loc.T("Loaded %1 news items", News.Count);
        }
        catch (Exception exception)
        {
            if (generation == _refreshGeneration)
                StatusMessage = Loc.T("Failed to load Arch news: %1", exception.Message);
        }
        finally
        {
            if (generation == _refreshGeneration)
                IsBusy = false;
        }
    }
}
