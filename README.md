# QuickPackage

A desktop package manager for Arch Linux, Debian/Ubuntu and developer
toolchains, built with C# 14 and Avalonia.

## Features

- **Core packages**: pacman and AUR (via `paru`/`yay`) share the main
  package scope on Arch and its derivatives (Manjaro, CachyOS, EndeavourOS,
  Artix and similar pacman systems), while APT/dpkg takes that role on
  Debian, Ubuntu, Linux Mint, Pop!_OS, Kali and their derivatives. The two
  system managers are alternatives and a normal system uses one of them;
  QuickPackage detects the distribution family and the real package-manager
  database, so an unrelated executable named `pacman` (the ncurses game
  packaged by Debian and Ubuntu) cannot select the wrong backend. The AUR
  helper is selectable in Preferences and only installed helpers can be
  chosen
- **APT support**: installed packages and install reasons come from
  `dpkg-query`/`apt-mark`, available packages and descriptions from
  `apt-cache dumpavail`, update checks from `apt list --upgradable`, and
  operations use `apt-get` (install, remove, reinstall, download-only,
  per-package upgrade and cached-version downgrade). Held packages
  (`apt-mark hold`) stay visible in the installed list and are not offered
  as upgrades. Privileged APT calls re-apply the noninteractive environment
  and proxy variables through `sudo env`, because sudo's default
  `env_reset` would otherwise drop them. Package sections are exposed like
  groups, APT history is read from `/var/log/apt/history.log`, and `.deb`
  files can be installed from the file menu
- **Isolated backends**: Flatpak and cargo, plus the optional mise, rustup
  and fvm toolchains, each get their own sidebar entry. They never mix with
  the system-package list or with one another, and every entry shows its own
  update badge
- **Left navigation sidebar** with installed packages and their update and
  orphan views as the home scope; the all and not-installed browsing scopes
  sit below a divider. The other package backends and the tools (history,
  snapshots, software history, cache, AppImages, news, mirror status,
  diagnostics) live
  there too; it
  collapses to an icon rail, remembers that state, and keeps the filter row
  free for the system/AUR chips and origin filters
- **On-demand online search** for AUR, Flatpak remotes and crates.io, so
  packages that are not installed yet can be found and installed without
  leaving the app; AUR results include votes, popularity, maintainer and
  out-of-date state. APT systems search the locally cached archive catalogue
  instead
- **Transaction preview** before install/remove/update: pacman plans the
  transaction with `--print`, APT uses `apt-get -s`, so dependencies,
  recursive removals, download size and disk change are visible before
  confirming
- **Explicit database sync** for pacman (`-Sy`), APT (`apt-get update`) and
  Flatpak appstream metadata, with the pacman partial-upgrade warning,
  followed by a list reload and update check
- **Backend diagnostics** that reports every missing tool (`pacman`, `sudo`,
  `checkupdates`, `paccache`, `paru`/`yay`, `apt-get`, `apt`, `dpkg`,
  `apt-cache`, `apt-mark`, `flatpak`, `cargo-install-update`,
  mise/rustup/fvm) and warns in the toolbar. `checkupdates` is optional:
  update checks fall back to `pacman -Qu` when `pacman-contrib` is not
  installed, as on some Arch derivatives
- Update detection per backend with available versions
- **Installed / not installed / all** list filters (installed by default),
  backed by the full pacman sync catalogue or the APT archive catalogue so
  uninstalled repository packages can be searched, inspected and installed
  directly
- **Package origin filter** with every repository present in the current
  navigation scope: the main scope offers system repositories (pacman/AUR or
  APT suites), while an isolated backend only offers its own origins
- **Multi-select mode** for batch install/uninstall: the checkboxes appear
  on list rows and the selected count, select-all, clear, install and
  uninstall actions sit in a bar attached to the top of the package list,
  so they never push the search field or the toolbar around; a **Clear
  filters** action resets the search, install state, origin, group,
  update/orphan filters and exits multi-select
- **Sorting** by name, installed/download size, install date, build date,
  origin or update status, with a remembered direction
- Orphan filter for the active system backend with bulk removal, plus
  explicit/dependency install-reason tags and one-click promotion to
  explicitly installed
- **Install-reason filter** (any / explicit / dependency) for installed
  system packages, available from the Pacman, AUR and APT chips
- **Ignore updates** per package, remembered per backend so equal names in
  different backends stay independent; pacman/AUR entries are passed to
  pacman and the AUR helper as `--ignore`, APT skips them when building its
  per-package upgrade list, with an Ignored badge
- Rich system-package metadata in the detail pane — architecture, build
  date, download and installed size, package groups or APT sections,
  provides, optional dependencies and conflicts — with groups also shown as
  pill tags on each list row; clicking a group chip filters the list to that
  group and shows a removable filter chip
- **Detailed Flatpak information** in the detail pane: origin remote, branch,
  system/user installation, runtime and SDK, license, commit date, and the
  sandbox permissions (shared resources, sockets, devices and filesystem
  access) reported by `flatpak info`
- **Flatpak permission management** for installed applications: a dedicated
  window edits the user override layer for shared resources, sockets,
  devices, features, filesystem access, persistent paths, environment
  variables, session/system D-Bus names and USB device rules. It shows
  whether each value comes from the app, a system or global override, or the
  user, and can reset everything back to the application defaults. Dynamic
  portal permissions (background, notifications, microphone, speakers,
  camera) are edited through the Flatpak permission store
- A **resizable master/detail split** that starts at a 2:1 ratio and keeps
  the dragged position between launches, alongside the remembered activity
  log height
- **Cache cleanup** for the active system backend and the AUR helper: shows
  cache sizes and contents (versions, sizes, installed/old status, cached
  AUR sources), and uses paccache (falling back to `pacman -Sc`) or APT's
  `autoclean`/`clean`, plus the helper's native `-Sc` / `-Scc` flags; unused
  Flatpak runtimes can be removed too
- **Package snapshots** using each backend's native export where available
  (pacman/AUR installed lists, dpkg's installed list, Flatpak refs, cargo's
  install list) with a fallback to the normal listing; every entry keeps its
  backend, repository, description, size, install date, architecture, orphan
  state and — for system packages — the explicit/dependency reason. Selecting a snapshot opens a
  detailed package view with icon, search and backend/reason filters; the
  comparison view pairs it with another snapshot (the previous one by
  default) and reports added / removed / updated / unchanged packages with
  status chips and a change filter. Managed AppImages are recorded in the
  same snapshot as metadata (name, version, source file name, description,
  size, install date and architecture) and can be viewed and compared by the
  AppImage backend; their files are never copied into a snapshot. Package and
  AppImage icons can optionally be copied into the snapshot store so they
  remain visible after the application is removed. Snapshots can be
  exported/imported as JSON (icons stay local) and the selected snapshot can
  restore missing packages
- **Package history** parsed from `/var/log/pacman.log` on Arch and
  `/var/log/apt/history.log` on Debian/Ubuntu, with
  installed/upgraded/removed/reinstalled/downgraded filters
- **Software history center** that remembers every package QuickPackage has
  seen installed, including packages that were later uninstalled. Entries keep
  their backend, source, description, architecture, sizes, install reason,
  first/last seen timestamps, last install/removal times and a bounded version
  history. Current AppImages are included, removed AppImages stay in the
  catalogue as uninstalled entries, and existing snapshots seed the history
  so packages uninstalled before the feature was enabled still appear. The
  catalogue is stored in `$XDG_DATA_HOME/quickpackage/package-catalog.json`
- **Package files** view (`pacman -Ql` or `dpkg -L`) with modified
  configuration files and `.pacnew`/`.pacsave` or
  `.dpkg-dist`/`.dpkg-old` remnants
- Per-package install/uninstall/update in the detail pane, plus a bulk
  update action while the update filter is active and an **Update all**
  entry that covers every enabled backend; the bulk update follows the
  selected system/AUR chip. Uninstalling runs one removal queue per backend
  in parallel (pacman and AUR share a queue) while keeping commands inside a
  queue serial, reloads only the backends it touched and skips the network
  update check. The settings window can disable parallel uninstalling for
  strictly serial behavior (`ParallelUninstall`)
- **Download only**, **reinstall**, **downgrade from the package cache** and
  **install a local package** (`pacman -U` or `apt-get install` for `.deb`)
  from the More menu and the list context menu
- **AppImage support**: read an AppImage file to inspect its desktop
  metadata without installing it, or integrate it into the application menu
  in one step. Installation copies the file to
  `$XDG_DATA_HOME/quickpackage/appimages`, marks it executable, extracts the
  icon and writes a desktop entry; installed AppImages can be launched,
  located and removed from the AppImage manager, and fall back to
  extract-and-run when FUSE is unavailable. The version is read from the
  embedded `X-AppImage-Version` first, then from AppStream release metadata or
  an application `VERSION` file inside the extracted image, and only then
  from the release file name (`_linux_x64`, `-linux-amd64` and similar
  platform suffixes are stripped; existing entries with an empty version are
  healed on load)
- Clickable forward and reverse dependency chips for system packages,
  with back/forward history navigation between viewed packages, and a
  recursive **dependency tree** window
- **Right-click context menu** on every list row for the common package
  actions, copy-name and opening the AUR page
- Search improvements: `Ctrl+F` focus, a clear button, remembered recent
  searches, and matching against provides and groups as well as names,
  ids and descriptions

- Native **Wayland** windowing when the compositor is available, with an
  automatic X11/XWayland fallback otherwise
- Stop a running refresh/update/operation with the footer button or `Esc`,
  with separate timeouts for local queries and for update
  checks/downloads/builds
- Automatically retries update checks and failed downloads/operations on
  weak connections, and makes makepkg's curl retry truncated transfers
- Asks for the sudo password inside the app when no cached credentials are
  available, including for the sudo calls that paru/yay make while building
  and installing; a rejected password keeps the prompt open for a retry
  (with a show-password toggle), and cache cleanups are confirmed first
- A collapsible, resizable **activity log** at the bottom shows the commands
  being run and their live output, grouped per command so parallel commands
  never interleave, with a sticky header that keeps the current command in
  view; expected non-zero results such as "no orphans" or "no updates" are
  shown as neutral notes instead of failures, while detail visibility, panel
  state and height are remembered (copy/clear included)
- The footer progress bar follows the percentage reported by a running
  command instead of staying indeterminate
- **Arch news** from the official RSS feed, fetched through the configured
  proxy, with titles, dates, summaries and a button that opens the full
  announcement; the Arch Linux CN community's Chinese translations are
  available from a source selector and are the default for the Chinese UI.
  News and mirror status are hidden on APT systems, where they do not apply
- **Mirror status** for the mirrors configured in pacman's mirrorlist,
  fetched through the configured proxy and matched against the official
  mirror status JSON, with country, last sync, completion, delay and score.
  The entry is shown on Arch Linux and on derivatives whose mirrorlist uses
  Arch mirrors; Manjaro and CachyOS maintain their own mirror sets, so the
  Arch status feed does not apply there
- Proxy support (HTTP or SOCKS5) with per-backend enable switches; online
  search, Arch news and mirror-status lookups honour the same proxy
- Light / dark / system theme and English / Simplified Chinese UI
- `quickpackagerc` settings in the established format, so existing
  configurations keep working

## Requirements

- .NET SDK 10 (C# 14)
- Linux desktop with Wayland or X11; the system package backend is pacman
  (Arch Linux and its derivatives, such as Manjaro, CachyOS and EndeavourOS)
  or APT/dpkg (Debian, Ubuntu, Linux Mint and their derivatives). The APT
  backend requires dpkg; apt-rpm systems that ship `apt-get` without dpkg
  are not supported

## Project layout

```
QuickPackage.slnx              solution (root)
src/QuickPackage/              the Avalonia application
data/                          desktop entry and AppStream metadata
```

## Build and run

```bash
dotnet build                       # builds QuickPackage.slnx
dotnet run --project src/QuickPackage/QuickPackage.csproj
```

## Publish

```bash
dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained false
# binary in src/QuickPackage/bin/Release/net10.0/linux-x64/publish/QuickPackage
```

Install the desktop entry and the hicolor icon tree from `data/` so the
application shows up in the menu with its own icon:

```bash
cp data/org.quickpackage.QuickPackage.desktop ~/.local/share/applications/
cp -r data/icons/hicolor/* ~/.local/share/icons/hicolor/
update-desktop-database ~/.local/share/applications
gtk-update-icon-cache -f -t ~/.local/share/icons/hicolor
```

## Configuration

Settings live in `$XDG_CONFIG_HOME/quickpackagerc` (default
`~/.config/quickpackagerc`):

- `[General]` — language, theme, startup update check, the local query
  timeout (`CommandTimeout`), the update/download timeout
  (`DownloadTimeout`), the network retry count (`NetworkRetries`), parallel
  uninstalling (`ParallelUninstall`, default true), the AUR
  helper (`paru`/`yay`), the master/detail split ratio
  (`SplitRatioPercent`, default 67 for a 2:1 layout; clamped to 30–70), the
  list sort key and
  direction (`SortKey`, `SortDescending`), ignored packages
  (`IgnoredPackages`, stored as `Backend:name` entries), recent searches
  (`SearchHistory`), the activity log's
  expanded state, height and detail visibility, the sidebar's collapsed
  state (`SidebarCollapsed`), and one `Enable*` key per backend. `EnablePacman`
  and `EnableApt` select the system package manager; when the keys are
  missing the one actually installed is enabled. On APT systems
  `apt list --upgradable` checks against the cached package lists, so use
  **Sync databases** to refresh them first
- `[Proxy]` — mode, host, port and one `Enable*` key per backend

Snapshots are stored next to it in
`$XDG_CONFIG_HOME/quickpackage-snapshots.json`. The snapshot window remembers
whether it should copy icons in
`$XDG_CONFIG_HOME/quickpackage-snapshot-prefs.json`; captured package and
AppImage icons live in
`$XDG_DATA_HOME/quickpackage/snapshot-icons/<snapshot-id>` and are not part of
JSON exports. Snapshots only store AppImage metadata; the AppImage files
remain in the AppImage store and are never copied into a snapshot, so
restore-missing installs package-manager packages only.

Flatpak permission edits are written to the standard user override file
(`$FLATPAK_USER_DIR/overrides/<app-id>`, usually
`$XDG_DATA_HOME/flatpak/overrides/<app-id>`) while preserving unknown groups
and keys. System-wide overrides are read through `flatpak override --system
--show`, and global user overrides are read from the adjacent `global` file.
Dynamic portal permissions use the Flatpak permission store through
`flatpak permission-set` / `flatpak permission-remove`.

The software history centre persists remembered package information in
`$XDG_DATA_HOME/quickpackage/package-catalog.json`. Repository rows that have
never been installed are not added, so the file only contains software that
was actually present at some point. Snapshot-seeded entries stay in the
**unknown state** until a successful backend refresh confirms them; failed
backend queries never mark packages as removed. Flatpak entries are matched
by application id, pacman and AUR share one identity, APT entries are matched
by the dpkg package name, and cargo entries are
matched by crate name, so updates and repository/AUR moves do not create a
false “uninstalled” duplicate.

### Snapshot verification

1. Open **Snapshots** and create one with **Save icons with the snapshot**
   enabled; confirm the list shows an icon count and that
   `$XDG_DATA_HOME/quickpackage/snapshot-icons/<id>` contains PNG/JPEG files.
2. Select the new snapshot and open **Details**; filter by backend, install
   reason and package name, then select a package to inspect its origin,
   version, size, install date, architecture and description.
3. Open **Compare**; the new snapshot is paired with the previous one and the
   summary shows added, removed and updated counts. Switch the status chips
   and confirm the list only shows the selected category.
4. Create a second snapshot after installing or upgrading a package and
   confirm it opens directly on the comparison with the previous snapshot.
5. Install or read an AppImage from the AppImage manager, create a snapshot,
   and confirm it appears under the **AppImage** backend in the detail view
   and can be filtered like any other backend. Reinstall a newer AppImage
   version and confirm the comparison reports it as updated; the snapshot
   stores only its metadata and optional icon, never the AppImage file.
6. Export a snapshot to JSON and import it again; imported snapshots keep
   their package and AppImage data but not the local icon files.

Installed AppImages live in `$XDG_DATA_HOME/quickpackage/appimages` together
with their manifest and icons. Their generated desktop entries are written to
`$XDG_DATA_HOME/applications`.

### AppImage desktop entries

QuickPackage names the generated desktop entry after the AppImage's embedded
`.desktop` file (for example `me.whynbnb.SourceFork.desktop`), so KDE can
match the Wayland window to the launcher. `StartupWMClass` is always written;
when the embedded entry does not provide one, QuickPackage uses the embedded
desktop basename as the fallback. If the name is already used by another
application, the entry falls back to `quickpackage-<id>.desktop`; a desktop
file that does not belong to QuickPackage is never overwritten.

Reinstalling migrates an older `quickpackage-<id>.desktop` entry to the new
name and removes the old file. Because the launcher filename changes, a pinned
entry from an older install may need to be unpinned and pinned once more.

Repeatable manual verification:

1. Install `sourcefork-1.2-linux-x64-aot.AppImage` and confirm that
   `~/.local/share/applications/me.whynbnb.SourceFork.desktop` exists.
2. Confirm that the file contains
   `StartupWMClass=me.whynbnb.SourceFork`, even though the embedded desktop
   file has no `StartupWMClass` key.
3. Install an AppImage whose embedded desktop file contains a
   `StartupWMClass=custom.Class` key and confirm that the generated entry
   keeps `StartupWMClass=custom.Class` unchanged.
4. Launch SourceFork from the application menu under KDE Wayland and confirm
   that the task bar shows a single SourceFork icon and not the generic
   Wayland placeholder.
5. Create a foreign
   `~/.local/share/applications/com.example.Conflict.desktop`, install an
   AppImage whose embedded desktop is `com.example.Conflict.desktop`, and
   confirm that QuickPackage writes `quickpackage-<id>.desktop` instead and
   leaves the foreign file untouched. Repeat with a desktop file that has
   `X-QuickPackage-AppImage=true` and a different
   `X-QuickPackage-AppImage-Id`; it must also fall back.
6. Reinstall the same AppImage and confirm that the old
   `quickpackage-<id>.desktop` file is removed once the new entry is written.
7. Remove the AppImage and confirm that the recorded desktop entry is
   deleted and that the menu cache is refreshed.
8. Inspect an AppImage whose embedded desktop file has spaces or other unsafe
   characters in its name and confirm that the generated file uses a cleaned
   basename (or `quickpackage-<id>.desktop`) and still contains
   `StartupWMClass`.
