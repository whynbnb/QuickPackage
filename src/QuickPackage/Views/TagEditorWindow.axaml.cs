using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using QuickPackage.Core;
using QuickPackage.ViewModels;

namespace QuickPackage.Views;

public partial class TagEditorWindow : Window
{
    public TagEditorWindow()
    {
        InitializeComponent();
        FontStrategy.ApplyTextOptions(this);
        Opened += (_, _) =>
        {
            if (DataContext is TagEditorViewModel viewModel)
                Title = viewModel.Title;
        };
    }

    private void OnTagKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (DataContext is TagEditorViewModel viewModel)
                viewModel.AddCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close(false);
            e.Handled = true;
        }
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TagEditorViewModel viewModel)
            viewModel.Save();
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
