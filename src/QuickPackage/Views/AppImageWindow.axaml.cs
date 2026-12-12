using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using QuickPackage.Core;
using QuickPackage.ViewModels;

namespace QuickPackage.Views;

public partial class AppImageWindow : Window
{
    public AppImageWindow()
    {
        InitializeComponent();
        FontStrategy.ApplyTextOptions(this);
    }

    private AppImagesViewModel? ViewModel => DataContext as AppImagesViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (ViewModel is { } viewModel)
            Title = viewModel.Title;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        ViewModel?.Dispose();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Keep the owner alive while extraction/copying runs; the buttons
        // re-enable as soon as the operation finishes.
        if (ViewModel?.IsBusy == true)
        {
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }

    private async void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        var path = await PickAppImageAsync();
        if (path is null)
            return;

        var inspection = await viewModel.InspectAsync(path);
        if (!inspection.Ok)
        {
            await ShowInfoAsync(Loc.T("Could not read the AppImage"), inspection.Error);
            return;
        }

        var message = viewModel.InstallQuestion(inspection) + "\n\n"
            + Loc.T("QuickPackage copies the file into its data directory and adds an application-menu entry.")
            + "\n" + Loc.T("AppImage files are executable programs. Only install files you trust.");
        var confirm = new MessageWindow(
            Loc.T("Install AppImage"), message, viewModel.InspectionDetails(inspection),
            Loc.T("Install"), Loc.T("Cancel"));
        if (!await confirm.ShowDialog<bool>(this))
            return;

        if (!await viewModel.InstallAsync(inspection))
            await ShowInfoAsync(Loc.T("Install AppImage"), viewModel.StatusMessage);
    }

    private async void OnInspect(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        var path = await PickAppImageAsync();
        if (path is null)
            return;

        var inspection = await viewModel.InspectAsync(path);
        if (!inspection.Ok)
        {
            await ShowInfoAsync(Loc.T("Could not read the AppImage"), inspection.Error);
            return;
        }

        var dialog = new MessageWindow(
            Loc.T("AppImage details"),
            viewModel.ReadSummary(inspection),
            viewModel.InspectionDetails(inspection),
            Loc.T("OK"), null);
        await dialog.ShowDialog<bool>(this);
    }

    private void OnRefresh(object? sender, RoutedEventArgs e) => ViewModel?.Load();

    private async void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedAppImage is not { } item)
            return;
        var confirm = new MessageWindow(
            Loc.T("Remove AppImage"),
            Loc.T("Remove %1?", item.Name) + "\n\n"
            + Loc.T("The application-menu entry and the managed copy are deleted."),
            Loc.T("Remove"), Loc.T("Cancel"));
        if (!await confirm.ShowDialog<bool>(this))
            return;
        if (!ViewModel.RemoveSelected())
            await ShowInfoAsync(Loc.T("Remove AppImage"), ViewModel.StatusMessage);
    }

    private void OnRun(object? sender, RoutedEventArgs e) => ViewModel?.RunSelected();

    private void OnOpenFolder(object? sender, RoutedEventArgs e)
        => ViewModel?.OpenSelectedFolder();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private async Task<string?> PickAppImageAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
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

    private async Task ShowInfoAsync(string title, string message)
        => await new MessageWindow(title, message, Loc.T("OK"), null).ShowDialog<bool>(this);
}
