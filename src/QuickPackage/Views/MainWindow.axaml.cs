using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QuickPackage.Core;
using QuickPackage.ViewModels;

namespace QuickPackage.Views;

public partial class MainWindow : Window, IDialogService
{
    private readonly MainWindowViewModel _viewModel;
    private const double DefaultWindowWidth = 1320;
    private const double DefaultWindowHeight = 820;
    private bool _closeConfirmed;
    private bool _logScrollQueued;
    private bool _packageScrollQueued;
    private PackageItemViewModel? _packageScrollTarget;

    public MainWindow()
    {
        InitializeComponent();
        Core.FontStrategy.ApplyTextOptions(this);
        _viewModel = new MainWindowViewModel(this);
        DataContext = _viewModel;
        ApplySavedWindowSize();
        ApplyContentSplitRatio();
        _viewModel.LogUpdated += ScrollLogToEnd;
        _viewModel.PackageNavigationRequested += RequestPackageScroll;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Opened += OnOpened;
        Closing += OnClosing;
        SizeChanged += OnWindowSizeChanged;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        _viewModel.RememberSearch();
        e.Handled = true;
    }

    private void OnSearchHistory(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
            return;
        var flyout = new MenuFlyout();
        foreach (var query in _viewModel.SearchHistory)
        {
            var item = new MenuItem { Header = query };
            item.Click += (_, _) =>
            {
                _viewModel.ApplySearch(query);
                _viewModel.RememberSearch();
            };
            flyout.Items.Add(item);
        }
        if (flyout.Items.Count > 0)
            flyout.ShowAt(button);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedPackage))
        {
            if (_viewModel.SelectedPackage is { } item)
                RequestPackageScroll(item);
            DetailScroll.Offset = new Vector(0, 0);
            return;
        }

        if (e.PropertyName is nameof(MainWindowViewModel.IsLogExpanded)
            or nameof(MainWindowViewModel.IsLogDetailed))
            ScrollLogToEnd();
    }

    /// <summary>
    /// Queues one scroll request for the latest selection. Programmatic
    /// selections can arrive in bursts; scrolling each one made the list walk
    /// through thousands of rows and kept the UI thread busy.
    /// </summary>
    private void RequestPackageScroll(PackageItemViewModel item)
    {
        _packageScrollTarget = item;
        if (_packageScrollQueued)
            return;
        _packageScrollQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _packageScrollQueued = false;
            var target = _packageScrollTarget;
            _packageScrollTarget = null;
            if (target is not null)
                ScrollPackageIntoView(target);
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Keeps the current scroll position when the selected row is already
    /// fully visible. A partially clipped row is moved just enough to expose
    /// it, instead of centering it or estimating its position from an average
    /// row height (which made ordinary clicks jump to the end of the list).
    /// </summary>
    private void ScrollPackageIntoView(PackageItemViewModel item)
    {
        var index = _viewModel.Packages.IndexOf(item);
        if (index < 0)
            return;

        var scroll = PackageList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (scroll is null)
        {
            PackageList.ScrollIntoView(item);
            return;
        }

        if (PackageList.ContainerFromIndex(index) is Control container
            && container.TranslatePoint(new Point(0, 0), scroll) is { } position)
        {
            var top = position.Y;
            var bottom = top + container.Bounds.Height;
            var viewport = scroll.Viewport.Height;
            if (top >= 0 && bottom <= viewport)
            {
                // The row is completely visible: selecting it must not move
                // the list at all.
                return;
            }

            var offset = scroll.Offset.Y;
            var desired = top < 0
                ? offset + top
                : offset + bottom - viewport;
            var max = Math.Max(0, scroll.Extent.Height - viewport);
            scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(desired, 0, max));
            return;
        }

        // Programmatic navigation can target a row that is not realized yet.
        // ScrollIntoView is the only reliable route for a virtualized row at
        // an unknown distance; it is not used for ordinary clicks.
        PackageList.ScrollIntoView(item);
    }

    private void ScrollLogToEnd()
    {
        if (!_viewModel.IsLogExpanded || _logScrollQueued)
            return;
        _logScrollQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _logScrollQueued = false;
            LogScroll.ScrollToEnd();
            UpdateLogContext();
        }, DispatcherPriority.Loaded);
    }

    private void OnLogDetailsClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox)
            return;
        _viewModel.IsLogDetailed = checkBox.IsChecked == true;
        _viewModel.SaveLogPanelState();
    }

    private void OnLogScrollChanged(object? sender, ScrollChangedEventArgs e)
        => UpdateLogContext();

    /// <summary>
    /// Keeps the sticky header on the command whose block occupies the top of
    /// the viewport, so long output never loses its command context.
    /// </summary>
    private void UpdateLogContext()
    {
        if (!_viewModel.IsLogExpanded || !_viewModel.IsLogDetailed)
        {
            _viewModel.LogContext = null;
            return;
        }

        var items = _viewModel.LogItems;
        if (items.Count == 0)
        {
            _viewModel.LogContext = null;
            return;
        }

        LogItemViewModel? candidate = null;
        var offset = LogScroll.Offset.Y + 1;
        for (var i = 0; i < items.Count; i++)
        {
            if (LogList.ContainerFromIndex(i) is not Control container)
                continue;
            var position = container.TranslatePoint(new Point(0, 0), LogList);
            if (position is null)
                continue;
            if (position.Value.Y <= offset)
                candidate = items[i];
            else
                break;
        }

        _viewModel.LogContext = candidate ?? items[0];
    }

    private void OnLogResizeDrag(object? sender, VectorEventArgs e)
        => _viewModel.ResizeLogPanel(-e.Vector.Y, Bounds.Height);

    private void OnSidebarResizeDrag(object? sender, VectorEventArgs e)
        => _viewModel.ResizeSidebar(e.Vector.X, Bounds.Width);

    private void OnSidebarResizeCompleted(object? sender, VectorEventArgs e)
        => _viewModel.SaveSidebarWidth();

    private void OnLogResizeCompleted(object? sender, VectorEventArgs e)
        => _viewModel.SaveLogPanelState();

    /// <summary>Restores the saved 3:2-style star weights between list and detail.</summary>
    private void ApplyContentSplitRatio()
    {
        var ratio = _viewModel.ContentSplitRatio;
        ContentSplit.ColumnDefinitions[0].Width = new GridLength(ratio, GridUnitType.Star);
        ContentSplit.ColumnDefinitions[2].Width = new GridLength(1 - ratio, GridUnitType.Star);
    }

    private void OnContentSplitDragCompleted(object? sender, VectorEventArgs e)
    {
        SaveContentSplitRatio();
        // Convert the dragged pixel widths back to star weights so resizing
        // the window keeps the chosen proportion.
        ApplyContentSplitRatio();
    }

    private void SaveContentSplitRatio()
    {
        var left = ContentSplit.ColumnDefinitions[0].ActualWidth;
        var right = ContentSplit.ColumnDefinitions[2].ActualWidth;
        if (left + right > 0)
            _viewModel.SaveContentSplitRatio(left / (left + right));
    }

    private void OnPackagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control control
            || !e.GetCurrentPoint(control).Properties.IsRightButtonPressed)
            return;
        if (control.DataContext is PackageItemViewModel item)
            _viewModel.SelectedPackage = item;
        if (control.ContextMenu is { } menu)
        {
            menu.Open(control);
            e.Handled = true;
        }
    }

    private async void OnInstallLocalPackage(object? sender, RoutedEventArgs e)
    {
        var apt = _viewModel.IsAptSystem;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Install local package"),
            AllowMultiple = false,
            FileTypeFilter = apt
                ?
                [
                    new FilePickerFileType(Loc.T("Debian package"))
                    {
                        Patterns = ["*.deb"],
                    },
                ]
                :
                [
                    new FilePickerFileType(Loc.T("Arch package"))
                    {
                        Patterns = ["*.pkg.tar.zst", "*.pkg.tar.xz", "*.pkg.tar.*"],
                    },
                ],
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null)
            await _viewModel.InstallLocalPackageAsync(path);
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        // Screen information is only available after the window has been
        // shown on Wayland, so validate the restored size in the background.
        Dispatcher.UIThread.Post(ValidateWindowSize, DispatcherPriority.Background);
        try
        {
            await _viewModel.InitializeAsync();
            Dispatcher.UIThread.Post(UpdateLogContext, DispatcherPriority.Loaded);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // Persist the layout even if a drag ended unexpectedly.
        _viewModel.SaveLogPanelState();
        SaveContentSplitRatio();
        _viewModel.SaveSidebarWidth();
        SaveWindowSize();

        if (!_viewModel.IsBusy || _closeConfirmed)
        {
            DetachViewModelEvents();
            _viewModel.Dispose();
            return;
        }
        e.Cancel = true;
        var confirmed = await ConfirmAsync(
            Loc.T("Operation in Progress"),
            Loc.T("An operation is still running. Quit anyway?"),
            Loc.T("OK"), Loc.T("Cancel"));
        if (!confirmed)
            return;
        _closeConfirmed = true;
        _viewModel.CancelCurrentOperation();
        Close();
    }

    private void DetachViewModelEvents()
    {
        _viewModel.LogUpdated -= ScrollLogToEnd;
        _viewModel.PackageNavigationRequested -= RequestPackageScroll;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        Opened -= OnOpened;
        Closing -= OnClosing;
        SizeChanged -= OnWindowSizeChanged;
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (Bounds.Width > 0)
            _viewModel.ClampSidebarWidth(Bounds.Width);
        if (Bounds.Height > 0)
            _viewModel.ClampLogPanelHeight(Bounds.Height);
    }

    /// <summary>
    /// Applies a saved size before the window is shown. Only impossible
    /// values are rejected here; the work area is checked after opening.
    /// </summary>
    private void ApplySavedWindowSize()
    {
        if (!_viewModel.RememberWindowSize)
            return;
        var (width, height) = _viewModel.LoadWindowSize();
        if (width < MinWidth || height < MinHeight)
            return;
        Width = width;
        Height = height;
        _viewModel.ClampSidebarWidth(width);
        _viewModel.ClampLogPanelHeight(height);
    }

    /// <summary>
    /// Keeps the restored size only when it still fits the current work area.
    /// A size saved on a larger monitor is dropped in favor of the default.
    /// </summary>
    private void ValidateWindowSize()
    {
        if (!_viewModel.RememberWindowSize)
            return;
        var (width, height) = _viewModel.LoadWindowSize();
        if (width < MinWidth || height < MinHeight)
            return;
        // Wayland can report no primary screen; the window's own screen (or
        // the first known screen) still gives the work area to validate against.
        var screen = Screens.ScreenFromWindow(this)
            ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        if (screen is null)
            return;
        var scaling = screen.Scaling > 0 ? screen.Scaling : 1;
        var availableWidth = screen.WorkingArea.Width / scaling;
        var availableHeight = screen.WorkingArea.Height / scaling;
        if (width <= availableWidth && height <= availableHeight)
            return;
        var restoredWidth = Math.Max(MinWidth, Math.Min(DefaultWindowWidth, availableWidth));
        var restoredHeight = Math.Max(MinHeight, Math.Min(DefaultWindowHeight, availableHeight));
        Width = restoredWidth;
        Height = restoredHeight;
        _viewModel.ClampSidebarWidth(restoredWidth);
        _viewModel.ClampLogPanelHeight(restoredHeight);
    }

    private void SaveWindowSize()
    {
        if (!_viewModel.RememberWindowSize)
            return;
        // While maximized, Width/Height keep the last normal size, which is
        // what should be restored on the next start.
        var width = WindowState == Avalonia.Controls.WindowState.Normal
            ? Bounds.Width
            : Width;
        var height = WindowState == Avalonia.Controls.WindowState.Normal
            ? Bounds.Height
            : Height;
        if (!double.IsFinite(width) || !double.IsFinite(height)
            || width < MinWidth || height < MinHeight)
        {
            return;
        }
        _viewModel.SaveWindowSize(width, height);
    }

    public async Task<bool> ConfirmAsync(string title, string message, string okText, string cancelText)
    {
        var dialog = new MessageWindow(title, message, okText, cancelText);
        return await dialog.ShowDialog<bool>(this);
    }

    public async Task<bool> ConfirmDetailsAsync(
        string title, string message, string details, string okText, string cancelText)
    {
        var dialog = new MessageWindow(title, message, details, okText, cancelText);
        return await dialog.ShowDialog<bool>(this);
    }

    public async Task ShowInfoAsync(string title, string message)
    {
        var dialog = new MessageWindow(title, message, Loc.T("OK"), null);
        await dialog.ShowDialog<bool>(this);
    }

    public async Task ShowAboutAsync(string version, string buildTime)
    {
        var dialog = new AboutWindow(version, buildTime);
        await dialog.ShowDialog(this);
    }

    public async Task<bool> ShowSettingsAsync(SettingsViewModel viewModel)
    {
        var dialog = new SettingsWindow { DataContext = viewModel };
        return await dialog.ShowDialog<bool>(this);
    }

    public async Task ShowFlatpakPermissionsAsync(FlatpakPermissionsViewModel viewModel)
    {
        var dialog = new FlatpakPermissionsWindow { DataContext = viewModel };
        await dialog.ShowDialog(this);
    }

    public async Task ShowFlatpakCleanupAsync(CacheViewModel viewModel)
    {
        var dialog = new FlatpakCleanupWindow { DataContext = viewModel };
        await dialog.ShowDialog(this);
    }

    public async Task ShowDiagnosticsAsync(DiagnosticsViewModel viewModel)
    {
        var dialog = new DiagnosticsWindow { DataContext = viewModel };
        await dialog.ShowDialog(this);
    }

    public async Task<bool> ShowTagEditorAsync(TagEditorViewModel viewModel)
    {
        var dialog = new TagEditorWindow { DataContext = viewModel };
        return await dialog.ShowDialog<bool>(this);
    }

    public async Task ShowPackageFilesAsync(PackageFilesViewModel viewModel)
    {
        var dialog = new PackageFilesWindow { DataContext = viewModel };
        await dialog.ShowDialog(this);
    }

    public async Task<bool> ShowDowngradeAsync(DowngradeViewModel viewModel)
    {
        var dialog = new DowngradeWindow { DataContext = viewModel };
        return await dialog.ShowDialog<bool>(this);
    }

    public async Task ShowDependencyTreeAsync(DependencyTreeViewModel viewModel)
    {
        var dialog = new DependencyTreeWindow { DataContext = viewModel };
        await dialog.ShowDialog(this);
    }

    public async Task<string?> AskPasswordAsync(
        string title, string message, Func<string, Task<bool>>? validate = null)
    {
        // The prompt may be requested from a modal cache/snapshot window, so
        // parent it to whichever window is currently active.
        Window owner = this;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            owner = desktop.Windows.LastOrDefault(window => window.IsActive) ?? this;

        var dialog = new PasswordWindow(title, message, validate);
        return await dialog.ShowDialog<string?>(owner);
    }
}
