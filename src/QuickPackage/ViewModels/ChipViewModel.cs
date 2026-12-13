using CommunityToolkit.Mvvm.ComponentModel;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

public enum ChipKind
{
    // Pseudo filters above the backend ids, mirroring the former proxy ids.
    All = 100,

    /// <summary>
    /// A repository/origin filter. These chips share the row with the backend
    /// chips and carry their value in <see cref="ChipViewModel.OriginValue"/>.
    /// </summary>
    Origin = 200,

    Pacman = Backend.Pacman,
    Aur = Backend.Aur,
    Apt = Backend.Apt,
    Flatpak = Backend.Flatpak,
    Cargo = Backend.Cargo,
    Mise = Backend.Mise,
    Rustup = Backend.Rustup,
    Fvm = Backend.Fvm,
}

public partial class ChipViewModel : ObservableObject
{
    public ChipKind Kind { get; }

    /// <summary>
    /// Non-null on chips that filter by package origin. Backend chips leave it
    /// null and are identified by <see cref="Kind"/> instead.
    /// </summary>
    public string? OriginValue { get; }

    public bool IsOriginChip => OriginValue is not null;

    public ChipViewModel(ChipKind kind, string label, string? originValue = null)
    {
        Kind = kind;
        OriginValue = originValue;
        _label = label;
    }

    [ObservableProperty]
    private string _label;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private bool _isVisible = true;

    [ObservableProperty]
    private bool _isEnabled = true;

    /// <summary>
    /// Draws the thin separator in front of the first origin chip, so the
    /// backend chips and the repository chips read as two related groups.
    /// </summary>
    [ObservableProperty]
    private bool _showGroupDivider;
}
