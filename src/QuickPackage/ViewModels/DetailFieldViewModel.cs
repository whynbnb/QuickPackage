using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>One "label: value" row in the detail panel.</summary>
public sealed class DetailFieldViewModel
{
    public required string Label { get; init; }
    public required string Value { get; init; }
    public bool IsLink { get; init; }
    public IRelayCommand? OpenCommand { get; init; }

    /// <summary>Interactive chips rendered instead of the plain value.</summary>
    public IReadOnlyList<DependencyViewModel>? Chips { get; init; }

    public bool IsChips => Chips is { Count: > 0 };

    /// <summary>Static pills rendered instead of the plain value.</summary>
    public IReadOnlyList<string>? Pills { get; init; }

    public bool IsPills => Pills is { Count: > 0 };

    /// <summary>A single pill with caller-supplied colors (the repository tag).</summary>
    public bool IsPill { get; init; }

    public IBrush? PillBackground { get; init; }
    public IBrush? PillBorderBrush { get; init; }
    public IBrush? PillForeground { get; init; }

    /// <summary>A single pill in the dedicated architecture style.</summary>
    public bool IsArchitecturePill { get; init; }

    public bool ShowPlainValue
        => !IsLink && !IsChips && !IsPills && !IsPill && !IsArchitecturePill;

    public static DetailFieldViewModel Plain(string label, string value)
        => new() { Label = label, Value = value };

    public static DetailFieldViewModel ChipList(
        string label, IReadOnlyList<DependencyViewModel> chips)
        => new() { Label = label, Value = string.Empty, Chips = chips };

    public static DetailFieldViewModel PillList(string label, IReadOnlyList<string> pills)
        => new() { Label = label, Value = string.Empty, Pills = pills };

    public static DetailFieldViewModel Pill(
        string label, string value, IBrush background, IBrush border, IBrush foreground)
        => new()
        {
            Label = label,
            Value = value,
            IsPill = true,
            PillBackground = background,
            PillBorderBrush = border,
            PillForeground = foreground,
        };

    public static DetailFieldViewModel ArchitecturePill(string label, string value)
        => new() { Label = label, Value = value, IsArchitecturePill = true };

    public static DetailFieldViewModel Link(string label, string url)
        => new()
        {
            Label = label,
            Value = url,
            IsLink = true,
            OpenCommand = new RelayCommand(() => Loc.OpenUrl(url)),
        };
}
