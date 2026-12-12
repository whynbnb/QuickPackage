# Usage

## Window layout

- **Sidebar** — installed packages and the update/orphan views are the home
  scope. All packages and not-installed browsing sit below a divider. The
  isolated backends and tools (history, snapshots, software history, cache,
  AppImages, news, mirror status, diagnostics) follow.
- **Collapse control** — directly under the sidebar title; the collapsed
  icon rail state is remembered.
- **Unified header** — menu, search and global actions.
- **Filter row** — system/AUR chips, install-state, origin, group, reason,
  update and orphan filters.
- **Master/detail split** — package list on the left and details on the
  right; the split ratio and activity log height are remembered.
- **Activity log** — collapsible, resizable, grouped per command.

## Choosing a scope

1. **Installed** is the default system-package scope.
2. **All packages** and **Not installed** browse the repository catalogue.
3. **Flatpak**, **cargo**, **mise**, **rustup** and **fvm** are isolated
   scopes. They never mix with system packages or with each other.
4. **Updates**, **orphans**, **history**, **snapshots**, **software
   history**, **cache**, **AppImages**, **news**, **mirror status** and
   **diagnostics** are separate entries.

On a pacman system the system chips are pacman and AUR. On an APT system the
system chip is APT. AUR actions are not offered for APT packages and pacman
actions are not offered for APT packages.

## Finding packages

- Type in the search field or press `Ctrl+F`. Search matches names, package
  ids, descriptions, provides and groups.
- Use the chips and filter row to restrict by install state, origin, group,
  install reason, updates or orphans.
- Click a group pill on a row to filter by that group; clear it with the
  removable filter chip.
- Change the sort key and direction from the sort control; the choice is
  remembered.
- **Clear filters** resets search, install state, origin, group,
  update/orphan filters and exits multi-select.

## Selecting packages

- Click a row to show its details.
- Hover a dependency or reverse-dependency chip and click it to navigate to
  that package. The toolbar keeps back/forward history.
- Open the dependency tree from the detail pane for a recursive view.
- Enable multi-select to show checkboxes. The selection bar supports
  select-all, clear, batch install and batch uninstall.

## Installing and removing

- Use the row/detail actions or the context menu.
- **Install**, **Uninstall**, **Update**, **Reinstall**, **Download only**
  and **Downgrade** are offered when applicable.
- Before the operation runs, a transaction preview shows the commands,
  dependencies, removals, download size and disk change. Review it and
  confirm.
- A sudo password prompt appears when no cached credentials are available.
- Uninstalling uses one queue per backend. Queues run in parallel; commands
  inside a queue run serially to respect package-manager locks. Only the
  affected backends are reloaded and no update check is run.
- **Update all** covers every enabled backend. The bulk update action
  follows the selected system/AUR chip.
- APT upgrades only the selected packages with
  `apt-get install --only-upgrade`; it does not upgrade the whole system.
  Held packages are skipped.
- **Ignore updates** hides a package from future update checks. The ignore
  key is per backend, so equal names in different backends stay independent.
  Use **Cancel ignored updates** to restore it.

## Package details

The detail pane shows architecture, versions, install reason, origin,
groups/sections, download and installed size, dates, dependencies,
reverse dependencies, provides, conflicts, URLs and descriptions. For
system packages, **Make Explicit** promotes a dependency-installed package to
explicitly installed. **Files** opens the package file list, including
modified configuration files and `.pacnew`/`.pacsave` or
`.dpkg-dist`/`.dpkg-old` remnants.

## Snapshots

1. Open **Snapshots** and create a snapshot.
2. Enable **Save icons with the snapshot** if you want package/AppImage icons
   copied into the local snapshot store.
3. Select a snapshot to open **Details**; search and filter by backend,
   install reason or package name.
4. Open **Compare** to pair the snapshot with another one (the previous
   snapshot by default). Switch between added, removed, updated and unchanged
   packages.
5. Export or import snapshots as JSON. Icons are local-only and are not
   included in the export.
6. **Restore missing** installs snapshot packages that are no longer present.
   AppImages are metadata-only in snapshots, so restore covers
   package-manager packages only.

## History

- **Package history** shows transactions from `/var/log/pacman.log` or
  `/var/log/apt/history.log`, filtered by installed, upgraded, removed,
  reinstalled or downgraded.
- **Software history center** lists every package QuickPackage has seen
  installed, including software that has since been removed. It can search,
  filter and sort, and shows version history and install/removal timestamps.

## Flatpak permissions

Open a Flatpak application's details and choose the permission editor. It
edits the per-application user override layer:

- shared resources, sockets, devices and features;
- filesystem access and persistent paths;
- environment variables;
- session and system D-Bus names;
- USB device rules.

The editor shows whether a value comes from the application defaults, a
system/global override or the user, and can reset everything to application
defaults. Dynamic portal permissions are managed through the Flatpak
permission store.

## AppImages

- Open **AppImages** to inspect or install a file.
- **Install/Integrate** copies the file into the AppImage store, marks it
  executable, extracts the icon and writes a desktop entry.
- Installed AppImages can be launched, located and removed from the same
  window.
- Versions prefer embedded metadata; the release file name is only a
  fallback.
- If FUSE is unavailable, QuickPackage extracts and runs the AppImage.
- AppImages are recorded in snapshots as metadata only; the file is never
  copied into a snapshot.

## News and mirror status

- **Arch news** reads the official Arch RSS feed; in the Chinese UI the Arch
  Linux CN translation source is available and is the default. Use the source
  selector to switch.
- **Mirror status** matches the configured pacman mirrorlist against the
  official Arch mirror status JSON and shows country, last sync, completion,
  delay and score.
- Both entries are hidden on APT systems. Mirror status is also hidden on
  derivatives whose mirrorlist does not use Arch mirrors.

## Activity log and cancellation

- The log groups output per command and keeps parallel commands separate.
- Expected non-zero results such as “no updates” or “no orphans” are shown
  as neutral notes rather than failures.
- Stop a running refresh, update or operation with the footer button or
  `Esc`.
- Copy or clear the log from its header. Log height, expanded state and
  detail visibility are remembered.

## Keyboard and desktop

- `Ctrl+F` focuses search.
- `F5` refreshes the package lists.
- `Ctrl+U` checks for updates.
- `Ctrl+Q` quits.
- `Ctrl+Shift+OemComma` opens Preferences.
- Wayland is used natively when available, with X11/XWayland fallback.
