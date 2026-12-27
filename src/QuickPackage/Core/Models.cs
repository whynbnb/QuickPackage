namespace QuickPackage.Core;

/// <summary>Package sources, in display order.</summary>
public enum Backend
{
    Pacman = 0,
    Flatpak = 1,
    Cargo = 2,
    Mise = 3,
    Rustup = 4,
    Fvm = 5,
    Aur = 6,
    /// <summary>
    /// Managed AppImages appear in snapshots as metadata only. They are not a
    /// package-manager backend and never take part in package operations.
    /// </summary>
    AppImage = 7,
    /// <summary>
    /// Debian/Ubuntu system packages. APT and pacman are alternative system
    /// package managers; a normal installation uses only one of them.
    /// </summary>
    Apt = 8,
}

public enum PackageStatus
{
    Idle = 0,
    Installed = 1,
    Updating = 2,
    Removing = 3,
    Failed = 4,
    NeedsUpdate = 5,
}

public enum PackageOperation
{
    Install,
    Remove,
    Update,
    Download,
    Reinstall,
}

/// <summary>A single package / tool instance. Mutable: the UI updates status in place.</summary>
public sealed class Package
{
    public string Name { get; set; } = string.Empty;
    public string PackageId { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string NewVersion { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Origin { get; set; } = string.Empty;
    public string Size { get; set; } = string.Empty;
    public string DownloadSize { get; set; } = string.Empty;
    public string InstallDate { get; set; } = string.Empty;
    public string BuildDate { get; set; } = string.Empty;
    public string InstallReason { get; set; } = string.Empty;
    public string Packager { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Licenses { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public string Groups { get; set; } = string.Empty;
    public string Provides { get; set; } = string.Empty;
    public string OptionalDeps { get; set; } = string.Empty;
    public string Conflicts { get; set; } = string.Empty;
    public string Depends { get; set; } = string.Empty;
    public string RequiredBy { get; set; } = string.Empty;
    public string Binaries { get; set; } = string.Empty;

    /// <summary>Original source spec, for example cargo's git+/path+ origin.</summary>
    public string Source { get; set; } = string.Empty;
    public Backend Backend { get; set; } = Backend.Pacman;
    public PackageStatus Status { get; set; } = PackageStatus.Idle;
    public bool Installed { get; set; }
    public bool Selected { get; set; }

    /// <summary>Entry added by an on-demand remote search, not the local index.</summary>
    public bool RemoteSearch { get; set; }

    /// <summary>AUR metadata returned by the RPC search.</summary>
    public string Maintainer { get; set; } = string.Empty;
    public int Votes { get; set; }
    public double Popularity { get; set; }
    public bool OutOfDate { get; set; }
    public long FirstSubmitted { get; set; }
    public long LastModified { get; set; }

    /// <summary>Excluded from update operations (stored in the config file).</summary>
    public bool Ignored { get; set; }

    /// <summary>Foreign (AUR/local) pacman package: installed but absent from the sync repos.</summary>
    public bool Foreign { get; set; }

    /// <summary>Pacman install reason: true for an explicitly installed package.</summary>
    public bool Explicit { get; set; }

    /// <summary>Installed as a dependency but no longer required by anything.</summary>
    public bool Orphan { get; set; }

    public string EffectiveId => string.IsNullOrEmpty(PackageId) ? Name : PackageId;

    /// <summary>Extra Flatpak metadata loaded for the detail pane.</summary>
    public FlatpakDetails? Flatpak { get; set; }
}

/// <summary>
/// Flatpak-specific information from "flatpak list" and "flatpak info".
/// Populated lazily because the richer fields need an extra query.
/// </summary>
public sealed class FlatpakDetails
{
    public string Branch { get; set; } = string.Empty;
    public string Runtime { get; set; } = string.Empty;
    public string Sdk { get; set; } = string.Empty;
    public string Installation { get; set; } = string.Empty;
    public string CommitDate { get; set; } = string.Empty;
    public string License { get; set; } = string.Empty;
    public string Shared { get; set; } = string.Empty;
    public string Sockets { get; set; } = string.Empty;
    public string Devices { get; set; } = string.Empty;
    public string Filesystems { get; set; } = string.Empty;
    public string Features { get; set; } = string.Empty;
    public string Persistent { get; set; } = string.Empty;
    public string SessionBus { get; set; } = string.Empty;
    public string SystemBus { get; set; } = string.Empty;

    /// <summary>True once "flatpak info" has filled the extra fields.</summary>
    public bool Loaded { get; set; }
}

public static class BackendInfo
{
    /// <summary>Localization key for the backend label.</summary>
    public static string NameKey(Backend backend) => backend switch
    {
        Backend.Pacman => "Pacman",
        Backend.Aur => "AUR",
        Backend.Flatpak => "Flatpak",
        Backend.Cargo => "Cargo",
        Backend.Mise => "Mise",
        Backend.Rustup => "Rustup",
        Backend.Fvm => "FVM",
        Backend.AppImage => "AppImage",
        Backend.Apt => "APT",
        _ => string.Empty,
    };

    /// <summary>Human-readable backend label.</summary>
    public static string DisplayName(Backend backend) => Loc.T(NameKey(backend));

    public static string StatusText(PackageStatus status) => status switch
    {
        PackageStatus.Installed => Loc.T("Installed"),
        PackageStatus.Updating => Loc.T("Updating…"),
        PackageStatus.Removing => Loc.T("Removing…"),
        PackageStatus.Failed => Loc.T("Failed"),
        PackageStatus.NeedsUpdate => Loc.T("Update available"),
        _ => string.Empty,
    };
}
