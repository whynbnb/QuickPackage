using Avalonia.Controls;
using Avalonia.Interactivity;
using QuickPackage.Core;
using QuickPackage.ViewModels;

namespace QuickPackage.Views;

public partial class FlatpakCleanupWindow : Window
{
    public FlatpakCleanupWindow()
    {
        InitializeComponent();
        FontStrategy.ApplyTextOptions(this);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is CacheViewModel viewModel)
            Title = viewModel.Title;
    }

    protected override void OnClosing(Avalonia.Controls.WindowClosingEventArgs e)
    {
        if (ViewModel?.IsBusy == true)
        {
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }

    private CacheViewModel? ViewModel => DataContext as CacheViewModel;

    private async void OnClean(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        var confirmed = await ConfirmAsync(
            Loc.T("Remove unused runtimes"),
            Loc.T("Remove Flatpak runtimes that no installed application needs?"),
            Loc.T("OK"), Loc.T("Cancel"));
        if (confirmed)
            await viewModel.CleanFlatpakAsync();
    }

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.IsBusy == true)
            return;
        Close();
    }

    private async Task<bool> ConfirmAsync(string title, string message, string ok, string cancel)
    {
        var dialog = new MessageWindow(title, message, ok, cancel);
        return await dialog.ShowDialog<bool>(this);
    }
}
