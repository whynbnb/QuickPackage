using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>
/// One navigation entry in the left sidebar. Captions are stored as
/// localization keys so the sidebar follows runtime language changes.
/// </summary>
public sealed partial class SidebarItemViewModel : ObservableObject
{
    public SidebarItemViewModel(string key, string glyph, string labelKey,
        ICommand? command = null, bool separatorBefore = false,
        Backend? packageBackend = null)
    {
        Key = key;
        Glyph = glyph;
        LabelKey = labelKey;
        Label = Loc.T(labelKey);
        Command = command;
        SeparatorBefore = separatorBefore;
        PackageBackend = packageBackend;
    }

    public string Key { get; }

    /// <summary>Backend shown by this entry, when it is an isolated backend scope.</summary>
    public Backend? PackageBackend { get; }

    /// <summary>Draws a divider above this entry to separate navigation groups.</summary>
    public bool SeparatorBefore { get; }

    public string Glyph { get; }

    public string LabelKey { get; }

    public string Label { get; private set; }

    public string ToolTip => Label;

    public ICommand? Command { get; }

    [ObservableProperty]
    private bool _isActive;

    /// <summary>Arch-only entries (news, mirrors) are hidden on APT systems.</summary>
    [ObservableProperty]
    private bool _isVisible = true;

    [ObservableProperty]
    private string _badge = string.Empty;

    [ObservableProperty]
    private bool _showLabels = true;

    public bool HasBadge => Badge.Length > 0;

    /// <summary>Badges are hidden in the narrow icon-only rail.</summary>
    public bool ShowBadge => HasBadge && ShowLabels;

    /// <summary>Icon-only rail mode, used to center the glyph.</summary>
    public bool IsRail => !ShowLabels;

    public void RefreshLabel()
    {
        Label = Loc.T(LabelKey);
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(ToolTip));
    }

    partial void OnBadgeChanged(string value)
    {
        OnPropertyChanged(nameof(HasBadge));
        OnPropertyChanged(nameof(ShowBadge));
    }

    partial void OnShowLabelsChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowBadge));
        OnPropertyChanged(nameof(IsRail));
    }
}
