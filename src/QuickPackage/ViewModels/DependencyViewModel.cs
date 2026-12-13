using CommunityToolkit.Mvvm.Input;

namespace QuickPackage.ViewModels;

/// <summary>A dependency chip in the detail pane that navigates to its package.</summary>
public sealed class DependencyViewModel
{
    public required string Name { get; init; }

    public required IRelayCommand NavigateCommand { get; init; }

    /// <summary>False for virtual provides that are not installed under this name.</summary>
    public bool IsAvailable { get; init; } = true;

    /// <summary>
    /// Optional dependency hint shown as the chip tooltip, e.g. "SSH remote
    /// support". Null for plain dependency chips.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// "Installed" / "Not installed" tooltip for the state glyph.
    /// </summary>
    public string? StateText { get; init; }

    /// <summary>Check or cross shown at the end of optional dependency chips.</summary>
    public string? StateGlyph { get; init; }

    public bool IsInstalled { get; init; }
}
