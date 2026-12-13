using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using QuickPackage.Core;
using QuickPackage.ViewModels;

namespace QuickPackage.Views;

public partial class SnapshotsView : UserControl
{
    public SnapshotsView()
    {
        InitializeComponent();
        FontStrategy.ApplyTextOptions(this);
    }

    private SnapshotsViewModel? ViewModel => DataContext as SnapshotsViewModel;

    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    private async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        if (viewModel.SelectedItem is null)
            return;
        var dialog = new MessageWindow(
            Loc.T("Delete snapshot"),
            Loc.T("Delete the selected snapshot?"),
            Loc.T("OK"),
            Loc.T("Cancel"));
        if (await ConfirmAsync(dialog))
        {
            try
            {
                viewModel.DeleteSelected();
            }
            catch (Exception exception)
            {
                await ShowInfoAsync(Loc.T("Delete failed"), exception.Message);
            }
        }
    }

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        if (Storage is not { } storage)
            return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("Export snapshots"),
            SuggestedFileName = $"quickpackage-snapshots-{DateTime.Now:yyyyMMdd}.json",
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType("JSON") { Patterns = ["*.json"] },
            ],
        });
        var path = file?.TryGetLocalPath();
        if (path is null)
            return;
        try
        {
            await viewModel.ExportSelectedAsync(path);
        }
        catch (Exception exception)
        {
            await ShowInfoAsync(Loc.T("Export failed"), exception.Message);
        }
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        if (Storage is not { } storage)
            return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Import snapshots"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("JSON") { Patterns = ["*.json"] },
            ],
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path is null)
            return;
        try
        {
            await viewModel.ImportAsync(path);
        }
        catch (Exception exception)
        {
            await ShowInfoAsync(Loc.T("Import failed"), exception.Message);
        }
    }

    private async void OnRestore(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        var confirm = new MessageWindow(
            Loc.T("Restore missing packages"),
            Loc.T("Install packages from this snapshot that are missing now?"),
            Loc.T("OK"),
            Loc.T("Cancel"));
        if (!await ConfirmAsync(confirm))
            return;
        var count = await viewModel.RestoreMissingAsync();
        if (count > 0)
        {
            await ShowInfoAsync(
                Loc.T("Restore requested"),
                Loc.T("Installation of %1 packages was requested. Check the activity log for progress.", count));
        }
    }

    private Task<bool> ConfirmAsync(MessageWindow dialog)
        => OwnerWindow is { } owner ? dialog.ShowDialog<bool>(owner) : Task.FromResult(false);

    private Task ShowInfoAsync(string title, string message)
    {
        var dialog = new MessageWindow(title, message, Loc.T("OK"), null);
        return OwnerWindow is { } owner ? dialog.ShowDialog(owner) : Task.CompletedTask;
    }
}
