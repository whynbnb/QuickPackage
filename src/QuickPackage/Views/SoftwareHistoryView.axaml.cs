using Avalonia.Controls;
using QuickPackage.Core;
using QuickPackage.ViewModels;

namespace QuickPackage.Views;

public partial class SoftwareHistoryView : UserControl
{
    public SoftwareHistoryView()
    {
        InitializeComponent();
        FontStrategy.ApplyTextOptions(this);
    }
}
