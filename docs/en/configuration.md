# Configuration

## Files and directories

| Path | Contents |
| --- | --- |
| `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackagerc` (default `~/.config/me.whynbnb.QuickPackage/quickpackagerc`) | Main INI configuration |
| `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackage-snapshots.json` | Saved package snapshots |
| `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackage-snapshot-prefs.json` | Snapshot window preferences (icon copying) |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-catalog.json` | Software history catalogue |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-tags.json` | Custom tags and favourites |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons/<snapshot-id>` | Optional snapshot icons |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/appimages` | Managed AppImages and their manifest |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/aur-index/packages-v1.tsv` | Compact cache of the complete AUR metadata archive |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-baseline/` | Cached Arch Linux Archive repository baselines |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-package-first-seen.tsv` | Local first-seen dates for repository packages |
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
| `ShowBuildAgeTag` | `true` | Show the build-age pill on old pacman/AUR packages |
| `ShowDesktopAppTag` | `true` | Derive the **Desktop app** tag from installed menu entries |
| `ShowLanguageTags` | `true` | Derive Python/Haskell/Perl/Ruby tags from package-name prefixes |
| `RememberWindowSize` | `true` | Save and restore the window width and height |
| `EnableRepoNewFilter` | `true` | Offer the repository new-package filter and allow its cache downloads |
| `EnableFullAur` | `true` | Load the complete AUR index for the AUR scope |
| `WindowWidth` / `WindowHeight` | `0` / `0` | Last saved normal window size; zero means none |
| `SidebarWidth` | `208` | Sidebar width in pixels, clamped to 150–360 |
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
| `LogPanelExpanded` / `LogDetails` / `LogPanelHeight` | `false` / `true` / `170` | Activity log state and height |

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

## Package tags

Custom tags and favourites live in
`$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-tags.json`. Entries are keyed
by backend-qualified package identity, so they survive uninstallation and do
not collide across backends. Favourite is stored as a reserved tag.

The **Desktop app**, **Python**, **Haskell**, **Perl** and **Ruby** tags are
derived at display time and are never written to this file. The desktop tag is
based on installed packages that own a visible, non-terminal `.desktop` entry.
Language tags use package-name prefixes; the language runtime itself (for
example `python`, `perl` or `ruby`) is never tagged.

## AUR index cache

When **Load the complete AUR index** is enabled, the AUR scope downloads
`https://aur.archlinux.org/packages-meta-v1.json.gz` at most once every 24
hours and converts it to the compact
`aur-index/packages-v1.tsv` cache. The compressed archive is about 11 MB; the
cache is about 22 MB. A failed download falls back to the last cached copy,
and no separate network request is made when the AUR scope is never opened.

Deleting the `aur-index` directory forces a fresh download on the next AUR
visit. With the setting disabled, only installed AUR packages are shown.

## New-package caches

The repository new-package filter compares the current sync catalogue with a
60-day-old Arch Linux Archive repository database. The baseline is stored in
`repo-baseline/` as a state file plus one dated package-name list per official
repository. It is reused until a new official package name appears or the
cache is seven days old. Only `core`, `extra`, `multilib`, their testing
variants and `community` are compared; derivative and third-party
repositories such as `endeavouros` or `chaotic-aur` are excluded.

`repo-package-first-seen.tsv` records when QuickPackage first observed each
official repository package locally. It provides the offline fallback and the
7/30-day build-date proxy.

Disabling **Show newly added repository packages filter** prevents both the
archive downloads and updates to this local index. Deleting the two caches
resets the filter the next time it is used.

The AUR new-package filter reads `FirstSubmitted` from the AUR index and needs
no additional cache.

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

## Window layout

Window size is stored as `WindowWidth` and `WindowHeight`. When
**Remember window size** is enabled, the size is saved on exit and restored on
the next start. A saved size that no longer fits the current work area is
discarded and the default 1320×820 is used. Turning the setting off clears
the saved values.

`SidebarWidth` remembers the resizable sidebar (150–360 px, with a 60 px icon
rail when collapsed). `SplitRatioPercent` and `LogPanelHeight` remember the
master/detail split and activity log height.

## Resetting

Delete `quickpackagerc` to reset settings. To reset snapshots, delete the
snapshot JSON files and `$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons`. To reset
the software history, delete `package-catalog.json`. To reset tags, delete
`package-tags.json`. To reset the AUR or new-package caches, delete
`aur-index`, `repo-baseline` and `repo-package-first-seen.tsv`. Back up any
data you want to keep first.
