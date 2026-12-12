# Configuration

## Files and directories

| Path | Contents |
| --- | --- |
| `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackagerc` (default `~/.config/me.whynbnb.QuickPackage/quickpackagerc`) | Main INI configuration |
| `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackage-snapshots.json` | Saved package snapshots |
| `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackage-snapshot-prefs.json` | Snapshot window preferences (icon copying) |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-catalog.json` | Software history catalogue |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons/<snapshot-id>` | Optional snapshot icons |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/appimages` | Managed AppImages and their manifest |
| `$XDG_DATA_HOME/applications` | Generated AppImage desktop entries |
| `$XDG_DATA_HOME/flatpak/overrides` (or `$FLATPAK_USER_DIR/overrides`) | Flatpak per-application user overrides |

`$XDG_CONFIG_HOME` defaults to `~/.config`; `$XDG_DATA_HOME` defaults to
`~/.local/share`.

## `[General]`

| Key | Default | Meaning |
| --- | --- | --- |
| `Language` | `system` | `system`, `en` or `zh_CN` |
| `Theme` | `system` | `system`, `light` or `dark` |
| `CheckUpdatesOnStart` | `true` | Run an update check after the first refresh |
| `ParallelUninstall` | `true` | Run per-backend removal queues in parallel |
| `CommandTimeout` | `30` | Timeout in seconds for local queries and metadata |
| `DownloadTimeout` | `3600` | Timeout in seconds for downloads, builds, installs and removals |
| `NetworkRetries` | `2` | Retries for update checks and failed network operations |
| `EnablePacman` | detected | Enable the pacman system backend |
| `EnableAur` | detected | Enable the AUR part of the system backend |
| `EnableApt` | detected | Enable the APT system backend |
| `EnableFlatpak` | `true` | Enable the Flatpak backend |
| `EnableCargo` | `true` | Enable the cargo backend |
| `EnableMise` | `false` | Enable the mise backend |
| `EnableRustup` | `false` | Enable the rustup backend |
| `EnableFvm` | `false` | Enable the fvm backend |
| `AurHelper` | first installed | `paru` or `yay` |
| `IgnoredPackages` | empty | Comma-separated `Backend:name` entries |
| `SearchHistory` | empty | Recently used searches |
| `SortKey` / `SortDescending` | `name` / `false` | List sort key and direction |
| `NewsSource` | UI language | `official` or `zh` for Arch news |
| `SplitRatioPercent` | `67` | Master/detail split, clamped to 30–70 |
| `SidebarCollapsed` | `false` | Remembered sidebar state |
| `LogPanelExpanded` / `LogDetails` / `LogPanelHeight` | — | Activity log state |

If `EnablePacman` or `EnableApt` is missing, QuickPackage enables the system
manager that is actually present. pacman and APT are alternatives; a normal
machine enables one of them.

Ignored packages are stored per backend, for example:

```ini
IgnoredPackages=Pacman:linux,Apt:linux-image-amd64,Flatpak:org.example.App
```

pacman and AUR share one identity, so `Pacman:name` also covers AUR results.
Legacy bare names are migrated to the pacman/AUR key.

## `[Proxy]`

| Key | Meaning |
| --- | --- |
| `Mode` | `0` none, `1` HTTP, `2` SOCKS5 |
| `Host` | Proxy host |
| `Port` | Proxy port |
| `EnablePacman`, `EnableAur`, `EnableApt`, `EnableFlatpak`, `EnableCargo`, `EnableMise`, `EnableRustup`, `EnableFvm` | Per-backend proxy switches |

Proxy environment variables are passed to package tools. Privileged APT calls
re-apply the environment through `sudo env` so sudo's `env_reset` cannot drop
the proxy or the noninteractive frontend.

## Snapshots

Snapshots are stored as JSON beside the configuration. Every entry records its
backend, name, version, origin, description, size, install date,
architecture, orphan state and — for pacman/AUR/APT — the install reason.
AppImage entries contain metadata only; the AppImage file is never copied.

Icons are optional and local-only. They are stored under
`$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons/<snapshot-id>` and are not included
in JSON export/import.

The snapshot window preference file contains a single `saveIcons=true|false`
line.

## Software history

The catalogue is stored in
`$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-catalog.json` and is updated after a
successful backend refresh. A failed query never marks packages as removed.
Package identity is:

- Flatpak application id;
- one pacman/AUR family;
- APT dpkg package name;
- mise tool name;
- AppImage display name.

Repository packages that were never installed are not added.

## Flatpak overrides

The permission editor writes only the per-application user override file,
preserving unknown groups and keys. System overrides are read with
`flatpak override --system --show`; global user overrides come from the
adjacent `global` file. Dynamic portal permissions are changed through
`flatpak permission-set` / `flatpak permission-remove`.

## AppImages

Managed files live in `$XDG_DATA_HOME/me.whynbnb.QuickPackage/appimages` with an
`index.json` manifest and extracted icons. Generated desktop entries are in
`$XDG_DATA_HOME/applications`. The entry name prefers the embedded desktop
file basename; collisions fall back to `quickpackage-<id>.desktop`. Foreign
desktop files are never overwritten.

## Resetting

Delete `quickpackagerc` to reset settings. To reset snapshots, delete the
snapshot JSON files and `$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons`. To reset
the software history, delete `package-catalog.json`. Back up any data you want
to keep first.
