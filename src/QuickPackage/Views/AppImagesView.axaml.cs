using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using QuickPackage.Core;
using QuickPackage.ViewModels;

namespace QuickPackage.Views;

/// <summary>
/// Inline AppImage manager. AppImages are a special backend scope, so the
/// manager lives in the main window instead of a separate window.
/// </summary>
public partial class AppImagesView : UserControl
{
    public AppImagesView()
    {
        InitializeComponent();
        FontStrategy.ApplyTextOptions(this);
    }

    private AppImagesViewModel? ViewModel => DataContext as AppImagesViewModel;

    private Window? Owner => TopLevel.GetTopLevel(this) as Window;

    private async void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (Owner is not { } owner || ViewModel is not { } viewModel)
            return;
        var path = await PickAppImageAsync(owner);
        if (path is null)
            return;

        var inspection = await viewModel.InspectAsync(path);
        if (!inspection.Ok)
        {
            await ShowInfoAsync(owner, Loc.T("Could not read the AppImage"), inspection.Error);
            return;
        }

        var message = viewModel.InstallQuestion(inspection) + "\n\n"
            + Loc.T("QuickPackage copies the file into its data directory and adds an application-menu entry.")
            + "\n" + Loc.T("AppImage files are executable programs. Only install files you trust.");
        var confirm = new MessageWindow(
            Loc.T("Install AppImage"), message, viewModel.InspectionDetails(inspection),
            Loc.T("Install"), Loc.T("Cancel"));
        if (!await confirm.ShowDialog<bool>(owner))
            return;

        if (!await viewModel.InstallAsync(inspection))
            await ShowInfoAsync(owner, Loc.T("Install AppImage"), viewModel.StatusMessage);
    }

    private async void OnInspect(object? sender, RoutedEventArgs e)
    {
        if (Owner is not { } owner || ViewModel is not { } viewModel)
            return;
        var path = await PickAppImageAsync(owner);
        if (path is null)
            return;

        var inspection = await viewModel.InspectAsync(path);
        if (!inspection.Ok)
        {
            await ShowInfoAsync(owner, Loc.T("Could not read the AppImage"), inspection.Error);
            return;
        }

        var dialog = new MessageWindow(
            Loc.T("AppImage details"),
            viewModel.ReadSummary(inspection),
            viewModel.InspectionDetails(inspection),
            Loc.T("OK"), null);
        await dialog.ShowDialog<bool>(owner);
    }

    private void OnRefresh(object? sender, RoutedEventArgs e) => ViewModel?.Load();

    private async void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (Owner is not { } owner || ViewModel is not { } viewModel)
            return;
        if (viewModel.SelectedAppImage is not { } item)
            return;
        var confirm = new MessageWindow(
            Loc.T("Remove AppImage"),
            Loc.T("Remove %1?", item.Name) + "\n\n"
            + Loc.T("The application-menu entry and the managed copy are deleted."),
            Loc.T("Remove"), Loc.T("Cancel"));
        if (!await confirm.ShowDialog<bool>(owner))
            return;
        if (!viewModel.RemoveSelected())
            await ShowInfoAsync(owner, Loc.T("Remove AppImage"), viewModel.StatusMessage);
    }

    private void OnRun(object? sender, RoutedEventArgs e) => ViewModel?.RunSelected();

    private void OnOpenFolder(object? sender, RoutedEventArgs e)
        => ViewModel?.OpenSelectedFolder();

    private static async Task<string?> PickAppImageAsync(Window owner)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Select an AppImage"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("AppImage file"))
                {
                    Patterns = ["*.AppImage", "*.appimage"],
                },
                new FilePickerFileType(Loc.T("All files"))
                {
                    Patterns = ["*"],
                },
            ],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private static async Task ShowInfoAsync(Window owner, string title, string message)
        => await new MessageWindow(title, message, Loc.T("OK"), null).ShowDialog<bool>(owner);
}
