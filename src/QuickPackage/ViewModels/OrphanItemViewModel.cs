using CommunityToolkit.Mvvm.ComponentModel;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>One orphan package in the inline maintenance page.</summary>
public partial class OrphanItemViewModel : ObservableObject
{
    public OrphanItemViewModel(Package model) => Model = model;

    public Package Model { get; }

    [ObservableProperty]
    private bool _isSelected;

    public string Name => Model.Name;

    public string VersionText => Model.Version;

    public string Description => Model.Description;
}
