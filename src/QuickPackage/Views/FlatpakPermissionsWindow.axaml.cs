using Avalonia.Controls;
using Avalonia.Interactivity;
using QuickPackage.Core;
using QuickPackage.ViewModels;

namespace QuickPackage.Views;

public partial class FlatpakPermissionsWindow : Window
{
    private bool _allowClose;

    public FlatpakPermissionsWindow()
    {
        InitializeComponent();
        FontStrategy.ApplyTextOptions(this);
    }

    private FlatpakPermissionsViewModel? ViewModel => DataContext as FlatpakPermissionsViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (ViewModel is { } viewModel)
            Title = viewModel.Title;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (ViewModel?.IsBusy == true)
        {
            e.Cancel = true;
            return;
        }
        if (!_allowClose && ViewModel?.IsDirty == true)
        {
            e.Cancel = true;
            _ = ConfirmDiscardAsync();
            return;
        }
        base.OnClosing(e);
    }

    private async void OnApply(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
            await viewModel.ApplyAsync();
    }

    private async void OnReset(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        var confirm = new MessageWindow(
            Loc.T("Reset Flatpak permissions"),
            Loc.T("Reset all user overrides for %1?", viewModel.AppName),
            Loc.T("This removes the user-level permission overrides and portal entries managed by QuickPackage. The application's own permissions are kept."),
            viewModel.ResetText, Loc.T("Cancel"));
        if (!await confirm.ShowDialog<bool>(this))
            return;
        await viewModel.ResetAsync();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private async Task ConfirmDiscardAsync()
    {
        if (ViewModel is not { } viewModel)
            return;
        var confirm = new MessageWindow(
            Loc.T("Discard changes"),
            Loc.T("Discard unsaved permission changes?"),
            Loc.T("The changes have not been applied yet."),
            Loc.T("Discard"), Loc.T("Cancel"));
        if (!await confirm.ShowDialog<bool>(this))
            return;
        _allowClose = true;
        Close();
    }
}
