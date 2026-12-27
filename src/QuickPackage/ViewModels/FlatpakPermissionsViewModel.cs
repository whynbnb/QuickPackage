using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using QuickPackage.Core;

namespace QuickPackage.ViewModels;

/// <summary>One sandbox permission checkbox in the Flatpak permissions window.</summary>
public sealed partial class FlatpakPermissionToggleViewModel : ObservableObject
{
    private readonly Action<bool> _changed;

    public FlatpakPermissionToggleViewModel(
        string label, string optionName, bool value,
        FlatpakPermissionSource source, Action<bool> changed)
    {
        Label = label;
        OptionName = optionName;
        _isChecked = value;
        _source = source;
        _changed = changed;
    }

    public string Label { get; }

    public string OptionName { get; }

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private FlatpakPermissionSource _source;

    public bool IsOverridden => Source != FlatpakPermissionSource.App;

    public string SourceText => Source switch
    {
        FlatpakPermissionSource.System => Loc.T("System override"),
        FlatpakPermissionSource.Global => Loc.T("Global override"),
        FlatpakPermissionSource.User => Loc.T("User override"),
        _ => Loc.T("App default"),
    };

    partial void OnIsCheckedChanged(bool value) => _changed(value);

    partial void OnSourceChanged(FlatpakPermissionSource value)
    {
        OnPropertyChanged(nameof(IsOverridden));
        OnPropertyChanged(nameof(SourceText));
    }
}

/// <summary>One portal permission state in the Flatpak permissions window.</summary>
public sealed partial class FlatpakPortalViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly string _originalValue;

    public FlatpakPortalViewModel(
        FlatpakPortalDefinition definition, FlatpakPortalState state, Action changed)
    {
        Definition = definition;
        _changed = changed;
        States =
        [
            new OptionItem { Value = "unset", Label = Loc.T("Not set") },
            new OptionItem { Value = "allowed", Label = Loc.T("Allowed") },
            new OptionItem { Value = "denied", Label = Loc.T("Denied") },
        ];
        _originalValue = state switch
        {
            FlatpakPortalState.Allowed => "allowed",
            FlatpakPortalState.Denied => "denied",
            _ => "unset",
        };
        _selectedState = States.First(item => item.Value == _originalValue);
    }

    public FlatpakPortalDefinition Definition { get; }

    public string Label => Loc.T(Definition.LabelKey);

    public string Description => Loc.T(Definition.DescriptionKey);

    public ObservableCollection<OptionItem> States { get; }

    [ObservableProperty]
    private OptionItem _selectedState;

    public bool IsChanged { get; private set; }

    partial void OnSelectedStateChanged(OptionItem value)
    {
        var changed = !string.Equals(
            value?.Value ?? "unset", _originalValue, StringComparison.Ordinal);
        if (IsChanged != changed)
        {
            IsChanged = changed;
            OnPropertyChanged(nameof(IsChanged));
        }
        _changed();
    }
}

/// <summary>Edits the user override layer of a Flatpak application's permissions.</summary>
public partial class FlatpakPermissionsViewModel : ObservableObject
{
    private readonly FlatpakPermissionManager _manager;
    private FlatpakPermissionEditor? _editor;
    private bool _loading;
    private bool _staticDirty;
    private string _loadedFilesystemsText = string.Empty;
    private string _loadedPersistentText = string.Empty;
    private string _loadedEnvironmentText = string.Empty;
    private string _loadedSessionTalkText = string.Empty;
    private string _loadedSessionOwnText = string.Empty;
    private string _loadedSystemTalkText = string.Empty;
    private string _loadedSystemOwnText = string.Empty;
    private string _loadedUsbAllowedText = string.Empty;
    private string _loadedUsbBlockedText = string.Empty;

    public FlatpakPermissionsViewModel(FlatpakPermissionManager manager, Package package)
    {
        _manager = manager;
        AppId = package.EffectiveId;
        AppName = package.Name;
        Installation = package.Flatpak?.Installation ?? string.Empty;
    }

    public string AppId { get; }

    public string AppName { get; }

    public string Installation { get; }

    public string Title => Loc.T("Flatpak permissions");

    public string Subtitle => Loc.T("Manage the sandbox permissions of %1", AppName);

    public string InstallationText => Installation.ToLowerInvariant() switch
    {
        "user" => Loc.T("User"),
        "system" => Loc.T("System-wide"),
        _ => Installation,
    };

    public bool HasInstallationText => InstallationText.Length > 0;

    public ObservableCollection<FlatpakPermissionToggleViewModel> SharedPermissions { get; } = [];

    public ObservableCollection<FlatpakPermissionToggleViewModel> SocketPermissions { get; } = [];

    public ObservableCollection<FlatpakPermissionToggleViewModel> DevicePermissions { get; } = [];

    public ObservableCollection<FlatpakPermissionToggleViewModel> FeaturePermissions { get; } = [];

    public ObservableCollection<FlatpakPortalViewModel> PortalPermissions { get; } = [];

    [ObservableProperty]
    private string _filesystemsText = string.Empty;

    [ObservableProperty]
    private string _persistentInheritedText = string.Empty;

    [ObservableProperty]
    private string _persistentText = string.Empty;

    [ObservableProperty]
    private string _environmentText = string.Empty;

    [ObservableProperty]
    private string _sessionTalkText = string.Empty;

    [ObservableProperty]
    private string _sessionOwnText = string.Empty;

    [ObservableProperty]
    private string _systemTalkText = string.Empty;

    [ObservableProperty]
    private string _systemOwnText = string.Empty;

    [ObservableProperty]
    private string _usbAllowedInheritedText = string.Empty;

    [ObservableProperty]
    private string _usbBlockedInheritedText = string.Empty;

    [ObservableProperty]
    private string _usbAllowedText = string.Empty;

    [ObservableProperty]
    private string _usbBlockedText = string.Empty;

    [ObservableProperty]
    private bool _hasPersistentInherited;

    [ObservableProperty]
    private bool _hasUsbAllowedInherited;

    [ObservableProperty]
    private bool _hasUsbBlockedInherited;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    public bool ShowError => ErrorMessage.Length > 0;

    public bool Applied { get; private set; }

    public bool CanApply => IsDirty && !IsBusy;
    public bool CanReset => !IsBusy;

    public string ApplyText => Loc.T("Apply");
    public string ResetText => Loc.T("Reset overrides");
    public string CloseText => Loc.T("Close");
    public string SharedTitle => Loc.T("Shared resources");
    public string SocketsTitle => Loc.T("Sockets");
    public string DevicesTitle => Loc.T("Devices");
    public string FeaturesTitle => Loc.T("Features");
    public string FilesystemsTitle => Loc.T("Filesystem access");
    public string FilesystemsHint => Loc.T(
        "One entry per line: home, ~/Games:ro, xdg-download, host:ro, or an absolute path.");
    public string PersistentTitle => Loc.T("Persistent paths");
    public string PersistentInheritedLabel => Loc.T(
        "Inherited from the application, system or global overrides");
    public string PersistentHint => Loc.T("One home-relative path per line, for example .thunderbird.");
    public string EnvironmentTitle => Loc.T("Environment variables");
    public string EnvironmentHint => Loc.T("One KEY=value entry per line.");
    public string SessionBusTitle => Loc.T("Session bus");
    public string SystemBusTitle => Loc.T("System bus");
    public string TalkLabel => Loc.T("Talk names");
    public string OwnLabel => Loc.T("Own names");
    public string BusHint => Loc.T("One D-Bus name per line.");
    public string UsbTitle => Loc.T("USB devices");
    public string UsbAllowedLabel => Loc.T("Allowed devices");
    public string UsbBlockedLabel => Loc.T("Blocked devices");
    public string UsbInheritedLabel => Loc.T("Inherited");
    public string UsbHint => Loc.T("One USB query per line, for example vnd:0123+dev:4567.");
    public string PortalsTitle => Loc.T("Portals");
    public string PortalsHint => Loc.T(
        "Dynamic permissions granted by desktop portals. These are stored separately from sandbox overrides.");
    public string UnsavedText => Loc.T("Unsaved changes.");
    public string RestartHint => Loc.T("Changes take effect the next time the application starts.");

    partial void OnFilesystemsTextChanged(string value) => MarkDirty();
    partial void OnPersistentTextChanged(string value) => MarkDirty();
    partial void OnEnvironmentTextChanged(string value) => MarkDirty();
    partial void OnSessionTalkTextChanged(string value) => MarkDirty();
    partial void OnSessionOwnTextChanged(string value) => MarkDirty();
    partial void OnSystemTalkTextChanged(string value) => MarkDirty();
    partial void OnSystemOwnTextChanged(string value) => MarkDirty();
    partial void OnUsbAllowedTextChanged(string value) => MarkDirty();
    partial void OnUsbBlockedTextChanged(string value) => MarkDirty();

    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(CanApply));
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanReset));
    }
    partial void OnErrorMessageChanged(string value)
    {
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanReset));
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        IsDirty = false;
        ErrorMessage = string.Empty;
        try
        {
            var snapshot = await _manager.LoadAsync(AppId, Installation, cancellationToken);
            if (snapshot is null)
            {
                ErrorMessage = Loc.T("Could not read the Flatpak permissions of %1.", AppName);
                return;
            }

            _editor = new FlatpakPermissionEditor(snapshot);
            _loading = true;
            _staticDirty = false;
            try
            {
                BuildToggles();
                LoadTexts();
            }
            finally
            {
                _loading = false;
            }

            var states = await _manager.LoadPortalsAsync(AppId, cancellationToken);
            PortalPermissions.Clear();
            foreach (var definition in FlatpakPermissionManager.Portals)
            {
                var state = states.TryGetValue(definition, out var value)
                    ? value
                    : FlatpakPortalState.Unset;
                PortalPermissions.Add(new FlatpakPortalViewModel(
                    definition, state, MarkPortalDirty));
            }

            IsDirty = false;
            StatusMessage = Loc.T("Permissions loaded.");
        }
        catch (Exception exception)
        {
            SetError(exception);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ApplyAsync()
    {
        if (_editor is null || !CanApply)
            return;
        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = Loc.T("Applying permissions…");
        try
        {
            var persisted = false;
            if (_staticDirty)
            {
                if (FilesystemsText != _loadedFilesystemsText)
                    _editor.SetFilesystems(Lines(FilesystemsText));
                if (PersistentText != _loadedPersistentText)
                    _editor.SetUserPersistent(Lines(PersistentText));
                if (EnvironmentText != _loadedEnvironmentText)
                    _editor.SetEnvironment(Lines(EnvironmentText));
                if (SessionTalkText != _loadedSessionTalkText
                    || SessionOwnText != _loadedSessionOwnText)
                {
                    _editor.SetBus(
                        "Session Bus Policy", Lines(SessionTalkText), Lines(SessionOwnText));
                }
                if (SystemTalkText != _loadedSystemTalkText
                    || SystemOwnText != _loadedSystemOwnText)
                {
                    _editor.SetBus(
                        "System Bus Policy", Lines(SystemTalkText), Lines(SystemOwnText));
                }
                if (UsbAllowedText != _loadedUsbAllowedText
                    || UsbBlockedText != _loadedUsbBlockedText)
                {
                    _editor.SetUserUsb(Lines(UsbAllowedText), Lines(UsbBlockedText));
                }
                await _manager.SaveAsync(_editor.Snapshot, CancellationToken.None);
                _staticDirty = false;
                persisted = true;
                Applied = true;
            }

            foreach (var portal in PortalPermissions.Where(portal => portal.IsChanged))
            {
                var state = portal.SelectedState.Value;
                if (state == "unset")
                {
                    await _manager.RemovePortalAsync(
                        AppId, portal.Definition, CancellationToken.None);
                }
                else
                {
                    await _manager.SetPortalAsync(
                        AppId, portal.Definition, state == "allowed", CancellationToken.None);
                }
            }

            Applied = true;
            await LoadAsync();
            if (ErrorMessage.Length == 0)
            {
                StatusMessage = Loc.T("Permissions saved. Restart the application to apply them.");
                Applied = true;
            }
            _ = persisted;
        }
        catch (Exception exception)
        {
            // Reload the real on-disk state so a partial save does not leave
            // the window claiming changes that were already written are dirty.
            try
            {
                await LoadAsync();
            }
            catch
            {
                // Keep the original error if the reload also fails.
            }
            IsBusy = true;
            SetError(exception);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ResetAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = Loc.T("Resetting permissions…");
        try
        {
            _manager.Reset(AppId);
            await _manager.ResetPortalsAsync(AppId, CancellationToken.None);
            await LoadAsync();
            if (ErrorMessage.Length == 0)
            {
                StatusMessage = Loc.T("User overrides removed. Restart the application to apply them.");
                Applied = true;
            }
        }
        catch (Exception exception)
        {
            SetError(exception);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void BuildToggles()
    {
        SharedPermissions.Clear();
        SocketPermissions.Clear();
        DevicePermissions.Clear();
        FeaturePermissions.Clear();
        AddToggles(SharedPermissions, "shared", FlatpakPermissionCatalog.Shared);
        AddToggles(SocketPermissions, "sockets", FlatpakPermissionCatalog.Sockets);
        AddToggles(DevicePermissions, "devices", FlatpakPermissionCatalog.Devices);
        AddToggles(FeaturePermissions, "features", FlatpakPermissionCatalog.Features);
    }

    private void AddToggles(
        ObservableCollection<FlatpakPermissionToggleViewModel> target,
        string key, IReadOnlyList<FlatpakPermissionOption> options)
    {
        foreach (var option in options)
        {
            var captured = option;
            target.Add(new FlatpakPermissionToggleViewModel(
                Loc.T(captured.LabelKey),
                captured.Name,
                _editor!.GetValue(key, captured.Name),
                _editor.GetSource(key, captured.Name),
                value =>
                {
                    _editor.SetValue(key, captured.Name, value);
                    RefreshSources();
                    MarkDirty();
                }));
        }
    }

    private void RefreshSources()
    {
        if (_editor is null)
            return;
        RefreshSources(SharedPermissions, "shared");
        RefreshSources(SocketPermissions, "sockets");
        RefreshSources(DevicePermissions, "devices");
        RefreshSources(FeaturePermissions, "features");
    }

    private void RefreshSources(
        IEnumerable<FlatpakPermissionToggleViewModel> toggles, string key)
    {
        foreach (var toggle in toggles)
            toggle.Source = _editor!.GetSource(key, toggle.OptionName);
    }

    private void LoadTexts()
    {
        FilesystemsText = string.Join('\n', _editor!.GetFilesystems());
        var inheritedPersistent = _editor.GetInheritedPersistent();
        PersistentInheritedText = string.Join('\n', inheritedPersistent);
        HasPersistentInherited = inheritedPersistent.Count > 0;
        PersistentText = string.Join('\n', _editor.GetUserPersistent());
        EnvironmentText = string.Join('\n', _editor.GetEnvironment());

        var session = _editor.GetBus("Session Bus Policy");
        SessionTalkText = string.Join('\n', session.Talk);
        SessionOwnText = string.Join('\n', session.Own);
        var system = _editor.GetBus("System Bus Policy");
        SystemTalkText = string.Join('\n', system.Talk);
        SystemOwnText = string.Join('\n', system.Own);

        var allowedInherited = _editor.GetInheritedUsbAllowed();
        UsbAllowedInheritedText = string.Join('\n', allowedInherited);
        HasUsbAllowedInherited = allowedInherited.Count > 0;
        var blockedInherited = _editor.GetInheritedUsbBlocked();
        UsbBlockedInheritedText = string.Join('\n', blockedInherited);
        HasUsbBlockedInherited = blockedInherited.Count > 0;
        UsbAllowedText = string.Join('\n', _editor.GetUserUsbAllowed());
        UsbBlockedText = string.Join('\n', _editor.GetUserUsbBlocked());

        _loadedFilesystemsText = FilesystemsText;
        _loadedPersistentText = PersistentText;
        _loadedEnvironmentText = EnvironmentText;
        _loadedSessionTalkText = SessionTalkText;
        _loadedSessionOwnText = SessionOwnText;
        _loadedSystemTalkText = SystemTalkText;
        _loadedSystemOwnText = SystemOwnText;
        _loadedUsbAllowedText = UsbAllowedText;
        _loadedUsbBlockedText = UsbBlockedText;
    }

    private void MarkDirty()
    {
        if (_loading)
            return;
        _staticDirty = true;
        MarkDirtyCore();
    }

    private void MarkPortalDirty()
    {
        if (_loading)
            return;
        if (_staticDirty || PortalPermissions.Any(portal => portal.IsChanged))
        {
            MarkDirtyCore();
        }
        else
        {
            IsDirty = false;
            StatusMessage = Loc.T("Permissions loaded.");
        }
    }

    private void MarkDirtyCore()
    {
        IsDirty = true;
        StatusMessage = UnsavedText;
    }

    private static IReadOnlyList<string> Lines(string text)
        => text.Split('\n')
            .Select(line => line.TrimEnd('\r').Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToList();

    private void SetError(Exception exception)
    {
        ErrorMessage = exception.Message.Length > 0
            ? exception.Message
            : Loc.T("Could not update the Flatpak permissions of %1.", AppName);
    }
}
