namespace QuickPackage.ViewModels;

/// <summary>Dialog interactions implemented by the main window.</summary>
public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message, string okText, string cancelText);

    Task<bool> ConfirmDetailsAsync(
        string title, string message, string details, string okText, string cancelText);

    Task ShowInfoAsync(string title, string message);

    Task ShowAboutAsync(string version, string buildTime);

    Task<bool> ShowSettingsAsync(SettingsViewModel viewModel);

    Task ShowSnapshotsAsync(SnapshotsViewModel viewModel);

    Task ShowFlatpakPermissionsAsync(FlatpakPermissionsViewModel viewModel);

    Task ShowCacheCleanupAsync(CacheViewModel viewModel);

    Task ShowDiagnosticsAsync(DiagnosticsViewModel viewModel);

    Task ShowHistoryAsync(HistoryViewModel viewModel);

    Task ShowSoftwareHistoryAsync(SoftwareHistoryViewModel viewModel);

    Task<bool> ShowTagEditorAsync(TagEditorViewModel viewModel);

    Task ShowPackageFilesAsync(PackageFilesViewModel viewModel);

    Task<bool> ShowDowngradeAsync(DowngradeViewModel viewModel);

    Task ShowDependencyTreeAsync(DependencyTreeViewModel viewModel);

    Task ShowNewsAsync(NewsViewModel viewModel);

    Task ShowMirrorStatusAsync(MirrorStatusViewModel viewModel);

    Task<string?> AskPasswordAsync(
        string title, string message, Func<string, Task<bool>>? validate = null);
}
