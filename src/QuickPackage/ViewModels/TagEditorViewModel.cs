using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>One removable tag in the editor.</summary>
public sealed class TagEditorTagViewModel
{
    public required string Tag { get; init; }
    public required string Text { get; init; }
    public required string RemoveTip { get; init; }
    public required ICommand RemoveCommand { get; init; }
}

/// <summary>One existing tag offered for quick reuse.</summary>
public sealed class TagSuggestionViewModel
{
    public required string Tag { get; init; }
    public required string Text { get; init; }
    public required ICommand AddCommand { get; init; }
}

/// <summary>
/// Edits the custom tags of one package. The favourite star is the reserved
/// tag, so it is presented as a separate toggle instead of an ordinary tag.
/// </summary>
public partial class TagEditorViewModel : ObservableObject
{
    private readonly PackageTagStore _store;
    private readonly Backend _backend;
    private readonly string _packageId;
    private readonly string _name;
    private readonly List<string> _tags;

    public TagEditorViewModel(
        PackageTagStore store, Backend backend, string packageId, string name)
    {
        _store = store;
        _backend = backend;
        _packageId = packageId;
        _name = name;
        _tags = store
            .TagsFor(backend, packageId, name)
            .Where(tag => !string.Equals(
                tag, PackageTagStore.Favorite, StringComparison.Ordinal))
            .ToList();
        _isFavorite = store.IsFavorite(backend, packageId, name);
        BuildTags();
    }

    public string Title => Loc.T("Edit tags");

    public string Subtitle => Loc.T("%1 · %2", _name, BackendInfo.DisplayName(_backend));

    public string FavoriteText => "\u2605 " + Loc.T("Favorites");

    public string AddText => Loc.T("Add");

    public string TagNamePlaceholder => Loc.T("Tag name");

    public string CurrentTagsText => Loc.T("Current tags");

    public string ExistingTagsText => Loc.T("Existing tags");

    public string SaveText => Loc.T("Save");

    public string CancelText => Loc.T("Cancel");

    public ObservableCollection<TagEditorTagViewModel> Tags { get; } = [];

    public ObservableCollection<TagSuggestionViewModel> Suggestions { get; } = [];

    public bool HasTags => Tags.Count > 0;

    public bool HasSuggestions => Suggestions.Count > 0;

    [ObservableProperty]
    private string _newTag = string.Empty;

    [ObservableProperty]
    private bool _isFavorite;

    partial void OnNewTagChanged(string value) => OnPropertyChanged(nameof(CanAdd));

    public bool CanAdd => NewTag.Trim().Length > 0;

    [RelayCommand]
    private void Add()
    {
        var tag = PackageTagStore.NormalizeTag(NewTag);
        NewTag = string.Empty;
        if (tag.Length == 0)
            return;
        if (string.Equals(tag, PackageTagStore.Favorite, StringComparison.Ordinal))
        {
            IsFavorite = true;
            return;
        }
        AddTagValue(tag);
    }

    /// <summary>Applies the editor state to the store; returns true when it changed.</summary>
    public bool Save()
    {
        var tags = new List<string>(_tags);
        if (IsFavorite)
            tags.Insert(0, PackageTagStore.Favorite);
        var changed = _store.SetTags(_backend, _packageId, _name, tags);
        if (changed)
            _store.Save();
        return changed;
    }

    private void AddTagValue(string tag)
    {
        if (_tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            return;
        _tags.Add(tag);
        BuildTags();
    }

    private void RemoveTagValue(string tag)
    {
        _tags.RemoveAll(item =>
            string.Equals(item, tag, StringComparison.OrdinalIgnoreCase));
        BuildTags();
    }

    private void BuildTags()
    {
        Tags.Clear();
        foreach (var tag in _tags)
        {
            var value = tag;
            Tags.Add(new TagEditorTagViewModel
            {
                Tag = value,
                Text = value,
                RemoveTip = Loc.T("Remove tag"),
                RemoveCommand = new RelayCommand(() => RemoveTagValue(value)),
            });
        }

        Suggestions.Clear();
        foreach (var tag in _store.AllTags())
        {
            if (string.Equals(tag, PackageTagStore.Favorite, StringComparison.Ordinal))
                continue;
            if (_tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                continue;
            var value = tag;
            Suggestions.Add(new TagSuggestionViewModel
            {
                Tag = value,
                Text = value,
                AddCommand = new RelayCommand(() => AddTagValue(value)),
            });
        }

        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(HasSuggestions));
    }
}
