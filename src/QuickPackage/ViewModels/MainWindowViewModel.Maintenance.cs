using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>
/// Inline maintenance page: orphan packages, system/AUR cache cleanup and the
/// package transaction history in one place. Flatpak cache cleanup stays in
/// the standalone cache window, reachable through the navigation button.
/// </summary>
public partial class MainWindowViewModel
{
    public CacheViewModel MaintenanceCache { get; private set; }

    public HistoryViewModel MaintenanceHistory { get; private set; }

    public ObservableCollection<OrphanItemViewModel> MaintenanceOrphans { get; } = [];

    [ObservableProperty]
    private bool _isMaintenanceScope;

    [ObservableProperty]
    private int _maintenanceTabIndex;

    /// <summary>pacman's local database has no orphan concept on APT systems.</summary>
    public bool ShowMaintenanceOrphans => SystemBackend == Backend.Pacman;

    public bool HasMaintenanceOrphans => MaintenanceOrphans.Count > 0;

    public bool CanRemoveMaintenanceOrphans
        => !IsBusy && MaintenanceOrphans.Any(item => item.IsSelected);

    public string MaintenanceOrphansHeader
        => Loc.T("Orphans (%1)", MaintenanceOrphans.Count);

    public string MaintenanceSubtitle
        => Loc.T("Orphan cleanup, package caches and transaction history in one place.");

    public string MaintenanceOrphansHint
        => Loc.T("Packages installed as dependencies that nothing requires anymore.");

    partial void OnIsMaintenanceScopeChanged(bool value)
    {
        UpdateSidebarState();
        OnPropertyChanged(nameof(ShowPackageUi));
    }

    /// <summary>
    /// Switches the main window to the inline maintenance page. The package
    /// list and its filters hide while this scope is active, exactly like the
    /// inline AppImage manager.
    /// </summary>
    [RelayCommand]
    private void ShowMaintenance()
    {
        CancelRemoteSearch();
        IsAppImageScope = false;
        IsMaintenanceScope = true;
        if (!ShowMaintenanceOrphans && MaintenanceTabIndex == 0)
        {
            // The orphan tab is hidden on APT systems; open on the cache tab.
            MaintenanceTabIndex = 1;
        }
        UpdateSidebarState();
        _ = LoadMaintenanceAsync();
    }

    /// <summary>Menu shortcut that opens the maintenance page on its history tab.</summary>
    [RelayCommand]
    private void ShowMaintenanceHistory()
    {
        ShowMaintenance();
        MaintenanceTabIndex = 2;
    }

    private async Task LoadMaintenanceAsync()
    {
        RefreshMaintenanceOrphans();
        try
        {
            await MaintenanceCache.RefreshAsync();
            await MaintenanceHistory.LoadAsync();
        }
        catch (Exception exception)
        {
            StatusMessage = exception.Message;
        }
    }

    private void RefreshMaintenanceOrphans()
    {
        foreach (var item in MaintenanceOrphans)
            item.PropertyChanged -= OnOrphanSelectionChanged;
        MaintenanceOrphans.Clear();
        foreach (var row in _all
                     .Where(item => item.Model.Installed && item.Model.Orphan)
                     .OrderBy(item => item.Model.Name, StringComparer.OrdinalIgnoreCase))
        {
            var orphan = new OrphanItemViewModel(row.Model);
            orphan.PropertyChanged += OnOrphanSelectionChanged;
            MaintenanceOrphans.Add(orphan);
        }
        OnPropertyChanged(nameof(HasMaintenanceOrphans));
        OnPropertyChanged(nameof(MaintenanceOrphansHeader));
        OnPropertyChanged(nameof(CanRemoveMaintenanceOrphans));
    }

    private void OnOrphanSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OrphanItemViewModel.IsSelected))
            OnPropertyChanged(nameof(CanRemoveMaintenanceOrphans));
    }

    [RelayCommand]
    private void SelectAllMaintenanceOrphans()
    {
        foreach (var item in MaintenanceOrphans)
            item.IsSelected = true;
    }

    [RelayCommand]
    private void ClearMaintenanceOrphanSelection()
    {
        foreach (var item in MaintenanceOrphans)
            item.IsSelected = false;
    }

    [RelayCommand]
    private async Task RemoveMaintenanceOrphansAsync()
    {
        if (IsBusy)
            return;
        var packages = MaintenanceOrphans
            .Where(item => item.IsSelected)
            .Select(item => item.Model)
            .ToList();
        if (packages.Count == 0)
            return;
        var names = string.Join(", ", packages.Select(package => package.Name));
        var confirmed = await ConfirmOperationAsync(
            PackageOperation.Remove, packages, Loc.T("Remove Packages"),
            Loc.Tn("Remove the following orphan package?",
                "Remove the following %1 orphan packages?",
                packages.Count, packages.Count) + "\n\n" + names);
        if (!confirmed)
            return;
        await RunOperationAsync(PackageOperation.Remove, packages);
        // The reload above rebuilt the package list; rebuild the orphans too.
        RefreshMaintenanceOrphans();
    }

    [RelayCommand]
    private Task RefreshMaintenanceCacheAsync() => MaintenanceCache.RefreshAsync();

    [RelayCommand]
    private Task RefreshMaintenanceHistoryAsync() => MaintenanceHistory.LoadAsync();

    [RelayCommand]
    private async Task CleanMaintenanceCacheAsync(string? mode)
    {
        if (MaintenanceCache.IsBusy)
            return;
        switch (mode)
        {
            case "uninstalled":
                if (await _dialogs.ConfirmAsync(
                        Loc.T("Clean uninstalled versions"),
                        MaintenanceCache.IsAptSystem
                            ? Loc.T("Remove obsolete .deb files from the APT cache?")
                            : Loc.T("Remove cached packages that are no longer installed?"),
                        Loc.T("OK"), Loc.T("Cancel")))
                {
                    await MaintenanceCache.CleanSystemAsync(
                        PackageManager.CacheCleanMode.Uninstalled);
                }
                break;
            case "latest":
                if (await _dialogs.ConfirmAsync(
                        Loc.T("Keep only the latest version"),
                        Loc.T("Remove older cached versions of installed packages?"),
                        Loc.T("OK"), Loc.T("Cancel")))
                {
                    await MaintenanceCache.CleanSystemAsync(
                        PackageManager.CacheCleanMode.KeepLatest);
                }
                break;
            case "all":
                if (await _dialogs.ConfirmAsync(
                        Loc.T("Clean all"),
                        Loc.T("This removes every cached package, including versions still installed. Continue?"),
                        Loc.T("OK"), Loc.T("Cancel")))
                {
                    await MaintenanceCache.CleanSystemAsync(
                        PackageManager.CacheCleanMode.All);
                }
                break;
            case "aur":
                if (await _dialogs.ConfirmAsync(
                        Loc.T("Clean AUR cache"),
                        Loc.T("Remove cached AUR sources and built packages that are no longer needed?"),
                        Loc.T("OK"), Loc.T("Cancel")))
                {
                    await MaintenanceCache.CleanAurAsync(all: false);
                }
                break;
            case "aurall":
                if (await _dialogs.ConfirmAsync(
                        Loc.T("Clean all"),
                        Loc.T("This removes all cached AUR sources and built packages. Continue?"),
                        Loc.T("OK"), Loc.T("Cancel")))
                {
                    await MaintenanceCache.CleanAurAsync(all: true);
                }
                break;
        }
    }
}
