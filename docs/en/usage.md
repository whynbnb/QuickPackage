# Usage

## Window layout

- **Sidebar** — package scopes first (**All packages**, **Installed**,
  **Not installed**, **AUR**, **Updates**), then the enabled isolated
  backends and AppImages, then the tool pages (**System maintenance**,
  **Software history center**, **Snapshots**).
- **Resizable sidebar** — drag its right edge; the width is remembered
  (150–360 px, clamped when the window is small). The collapse control under
  the sidebar title switches to a 60 px icon rail.
- **Menus** — **Packages** holds refresh, database sync, update checks,
  snapshots, cache cleanup, Flatpak cleanup, history, software history, local
  package installation, AppImages and the updates view. **Help** holds Arch
  news, mirror status, **Diagnose backends** and About.
- **Unified header** — menu, search, online search, refresh, diagnostics
  warning and multi-select.
- **Filter row** — backend/repository chips and the sort, install-reason,
  new-package, tag, group and clear-filter controls.
- **Master/detail split** — package list on the left and details on the
  right. The split ratio, activity log height and window size are remembered.
- **Activity log** — collapsible, resizable, grouped per command.
- **Footer** — the number of packages currently visible and the active
  command or status message.

## Choosing a scope

1. **All packages** browses repository packages only.
2. **Installed** is the default scope and includes installed AUR packages.
3. **Not installed** browses repository packages that are not installed; AUR
   packages are excluded because they have their own scope.
4. **AUR** browses the complete AUR catalogue when the optional full index is
   loaded. Without it, the scope shows installed AUR packages only.
5. **Updates** lists installed packages with pending updates, including AUR.
6. **Flatpak**, **cargo**, **mise**, **rustup**, **fvm** and **AppImages** are
   isolated scopes. They never mix with system packages or with each other.

On a pacman system the system chips are pacman and AUR. AUR is hidden when
AUR support is disabled or the system uses APT. AUR actions are not offered
for APT packages and pacman actions are not offered for APT packages.

## Finding packages

- Type in the search field or press `Ctrl+F`. Search matches names, package
  ids, descriptions, provides and groups.
- Use the chips and filter row to restrict by install state, origin, group,
  install reason, tags, updates or orphans.
- **New in the repository** — on pacman systems, choose **any time**, **last 7
  days**, **last 30 days** or **last 60 days**. The filter appears in **All
  packages** and **Not installed**, and is disabled in installed/update
  scopes. Only official Arch repositories are considered.
- **AUR first submission** — the AUR scope has the same 7/30/60-day choices,
  based on `FirstSubmitted`. It appears after the AUR index has loaded and
  resets when you leave the AUR scope.
- **Tag filter** — choose **Any tag**, **Desktop app**, a language tag,
  **No tags** or one of your custom tags.
- Click a group pill on a row to filter by that group; clear it with the
  removable filter chip.
- Change the sort key and direction from the sort control. AUR has its own
  menu (name, popularity, votes, last modified) and starts with popularity
  descending; leaving AUR restores the repository sort.
- **Clear filters** resets search, install state, origin, group, reason,
  new-package, tag and update/orphan filters, and exits multi-select.

## Tags and favourites

- Use **Edit tags…** on a package to add or remove custom tags.
- Use the favourite action to mark a package with the ★ tag. Favourites and
  custom tags are keyed by backend-qualified identity and survive
  uninstallation.
- **Desktop app**, **Python**, **Haskell**, **Perl** and **Ruby** tags are
  derived automatically. They can be switched on or off in Preferences.
- A package built over a year ago shows a build-age pill on pacman/AUR rows
  when that tag is enabled.
- Tags can be filtered from the tag control. **No tags** finds packages
  without any tag.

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
reverse dependencies, provides, conflicts, URLs, tags and descriptions. For
AUR packages it also shows votes, popularity, maintainer, first submission
time, last modification time and whether the package is flagged out of date.
For system packages, **Make Explicit** promotes a dependency-installed
package to explicitly installed. **Files** opens the package file list,
including modified configuration files and `.pacnew`/`.pacsave` or
`.dpkg-dist`/`.dpkg-old` remnants.

## Snapshots

1. Open **Snapshots**; it is an inline page in the main window.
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

- **History** is the transaction tab of **System maintenance** and shows
  transactions from `/var/log/pacman.log` or `/var/log/apt/history.log`,
  filtered by installed, upgraded, removed, reinstalled or downgraded.
- **Software history center** lists every package QuickPackage has seen
  installed, including software that has since been removed. It can search,
  filter and sort, and shows version history and install/removal timestamps.
- Both are inline main-window pages.

## System maintenance

Open **System maintenance** for orphan packages, package caches, transaction
history, Arch news and mirror status.

- **Orphans** (pacman only) lists dependency packages that nothing requires
  and can remove the selected rows.
- **Cache cleanup** shows the system package cache and, when an AUR helper is
  installed, its clone and package cache. The full cached package lists are
  visible with a filter box, package/version, size and status. Clean actions
  cover uninstalled packages, keeping the latest versions (with `paccache`),
  or the whole cache.
- **History** is the package transaction log described above.
- **Arch news** reads the official RSS feed or the Arch Linux CN translation.
- **Mirror status** matches the configured mirrorlist against the official
  Arch status feed. It is hidden when the mirrorlist does not use Arch
  mirrors.
- Flatpak runtime cleanup is separate: use **Flatpak cleanup** under the
  **Packages** menu.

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

- Open **AppImages** from the sidebar or the Packages menu; it is an inline
  manager.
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
  selector to switch. Open it from **Help → Arch news** or the maintenance
  page.
- **Mirror status** matches the configured pacman mirrorlist against the
  official Arch mirror status JSON and shows country, last sync, completion,
  delay and score. Open it from **Help → Mirror status** or the maintenance
  page.
- Both are hidden on APT systems. Mirror status is also hidden on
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
