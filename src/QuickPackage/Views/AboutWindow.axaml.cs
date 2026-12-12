using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using QuickPackage.Core;

namespace QuickPackage.Views;

public partial class AboutWindow : Window
{
    private const string RepositoryUrl = "https://github.com/whynbnb/QuickPackage";

    public AboutWindow()
        : this("1.0", "—")
    {
    }

    public AboutWindow(string version, string buildTime)
    {
        InitializeComponent();
        FontStrategy.ApplyTextOptions(this);
        Title = Loc.T("About");

        VersionText.Text = "v" + version;
        DescriptionText.Text = Loc.T(
            "A package manager for pacman, APT, Flatpak, cargo, AUR and developer toolchains");
        BuildLabelText.Text = Loc.T("Build date:");
        BuildValueText.Text = buildTime;
        RepositoryLabelText.Text = Loc.T("Repository");
        RepositoryLink.Content = RepositoryUrl;
        LicenseLabelText.Text = Loc.T("License");
        LicenseValueText.Text = "GNU General Public License v3.0 (GPL-3.0-or-later)";
        StackLabelText.Text = Loc.T("Built with");
        StackValueText.Text = "Avalonia 12 · .NET 10 · C#";
        CopyrightText.Text = Loc.T("© 2026 QuickPackage contributors");
        OkButton.Content = Loc.T("OK");

        OkButton.Click += (_, _) => Close();
        KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
                Close();
        };
    }

    private void OnOpenRepository(object? sender, RoutedEventArgs e)
        => Loc.OpenUrl(RepositoryUrl);
}
