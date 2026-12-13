# Features

QuickPackage separates **system packages** from **isolated toolchains**. The
main package scope belongs to the system package manager; every other
backend has its own sidebar entry and never mixes with the system list.

## System packages

- **pacman + AUR** on Arch, Manjaro, CachyOS, EndeavourOS, Garuda, Artix and
  similar pacman systems. AUR helpers `paru` and `yay` are supported; the
  helper can be selected in Preferences and only installed helpers are
  offered.
- **APT/dpkg** on Debian, Ubuntu, Linux Mint, Pop!_OS, Kali, Deepin, Devuan
  and similar dpkg systems. Installed packages and install reasons come from
  `dpkg-query` and `apt-mark`; available packages and descriptions come from
  `apt-cache dumpavail`; update checks use `apt list --upgradable`; operations
  use `apt-get`.
- **One system manager per machine.** pacman and APT are alternatives.
  QuickPackage checks the distribution family and the real package-manager
  database, so an unrelated executable named `pacman` — the ncurses game
  packaged by Debian and Ubuntu — cannot select the wrong backend.
- **Held APT packages** (`apt-mark hold`) remain visible in the installed
  list and snapshots, but are not offered as upgrades.

## AUR scope

- **The complete AUR index, browsable locally.** With **Load the complete AUR
  index** enabled (the default), QuickPackage downloads the official AUR
  metadata archive at most once a day and keeps a compact cache. The AUR
  sidebar scope can then list, search and inspect every package, including
  packages that are not installed.
- **Quality signals.** AUR rows show votes and popularity, plus a red
  **out of date** badge when the package is flagged. The details pane shows
  votes, popularity, maintainer, first submission time, last modification
  time and out-of-date state.
- **AUR-specific sorting.** While the AUR scope is open, the sort menu offers
  name, popularity, votes and last modified. The scope starts with popularity
  descending and restores the previous repository sort when you leave it.
- **First-submitted filter.** The AUR scope offers **any time / last 7 days /
  last 30 days / last 60 days** based on the AUR `FirstSubmitted` date.
- **Graceful fallback.** Disabling the complete index keeps installed AUR
  packages usable and removes only the uninstalled AUR catalogue. If the
  archive cannot be downloaded, the last cached copy is reused.

## Browsing and filtering

- **Clear scope semantics.** **All packages** and **Not installed** list
  repository packages only. **Installed** and **Updates** include installed
  AUR packages. **AUR** is its own scope for browsing the AUR catalogue.
- Installed, not installed and all-package views are backed by the full
  pacman sync catalogue or the APT archive catalogue. Uninstalled repository
  packages can be searched, inspected and installed without leaving the app.
- Search by name, package id, description, provides and groups, with
  remembered recent searches and `Ctrl+F` focus.
- Origin, group, install-state, install-reason and tag filters. The main scope
  offers system repositories (pacman/AUR or APT suites); an isolated backend
  only offers its own origins.
- **New-package filtering** — **any time / added in the last 7 / 30 / 60
  days** for the official Arch repositories, with an equivalent
  first-submission window for AUR. The repository filter uses an Arch Linux
  Archive baseline and ignores derivative or third-party repositories such as
  `endeavouros` and `chaotic-aur`.
- **Tags and favourites.** Create persistent custom tags, mark favourites,
  and filter by tag or by **No tags**. Tags are keyed by backend-qualified
  package identity and survive uninstallation.
- **Automatic tags.** Installed packages that own a visible, non-terminal
  `.desktop` entry get a **Desktop app** tag. Large language ecosystems get
  prefix-based **Python**, **Haskell**, **Perl** and **Ruby** tags; the
  language runtime itself is never tagged and the app does not guess which
  language it was written in. pacman/AUR packages built over a year ago get a
  build-age warning pill.
- Orphan packages and bulk orphan removal in **System maintenance** for the
  active pacman system.
- Explicit/dependency install-reason tags with one-click promotion to
  explicitly installed.
- Sorting by name, installed/download size, install date, build date, origin
  or update status, with a remembered direction.
- Multi-select mode with select-all, clear, batch install, batch uninstall and
  a **Clear filters** action. The footer shows how many packages the current
  filters leave visible.
- Clickable forward and reverse dependency chips, back/forward navigation
  between viewed packages, and a recursive dependency tree window.

## Transactions and operations

- **Transaction preview** before install, remove, update, reinstall and
  download: pacman uses `--print`, APT uses `apt-get -s`. Dependencies,
  recursive removals, download size and disk change are shown before
  confirmation.
- Install, uninstall, update, reinstall, download-only and downgrade from the
  package cache.
- Install local packages: `.pkg.tar.*` with `pacman -U` or `.deb` with
  `apt-get install`.
- **Update all** covers every enabled backend, while bulk update follows the
  selected system/AUR chip. APT upgrades only the selected packages with
  `apt-get install --only-upgrade` rather than upgrading the whole system.
- **Ignore updates** per package, remembered per backend. pacman/AUR entries
  are passed to pacman and the helper as `--ignore`; APT skips them when
  building its per-package upgrade list.
- Uninstalling runs one removal queue per backend in parallel (pacman and AUR
  share a queue); commands inside a queue stay serial so package-manager
  locks are respected. Only the affected backends are reloaded and no
  network update check is run. `ParallelUninstall` can disable parallelism.

## Isolated backends

- **Flatpak** applications and runtimes, with rich details: origin remote,
  branch, system/user installation, runtime, SDK, license, commit date and
  sandbox permissions.
- **Flatpak permission management** for installed applications: shared
  resources, sockets, devices, features, filesystem access, persistent paths,
  environment variables, session/system D-Bus names and USB device rules.
  The editor writes the per-application user override layer, shows where each
  value comes from, and can reset to application defaults. Dynamic portal
  permissions are edited through the Flatpak permission store.
- **cargo** installed binaries with update checks through
  `cargo-install-update`.
- Optional **mise**, **rustup** and **fvm** toolchain scopes with their own
  update badges.

## Maintenance, snapshots and history

- **System maintenance** is one inline page with tabs for orphan packages,
  package caches, package transaction history, Arch news and mirror status.
  The cache tab shows the complete cached package lists with a filter box,
  package/version, size and status, plus the AUR helper's clone and package
  cache. Flatpak runtime cleanup is a separate **Flatpak cleanup** action
  under the Packages menu.
- **Snapshots** use each backend's native export where available: pacman/AUR
  installed lists, dpkg's installed list, Flatpak refs and cargo's install
  list, with a fallback to the normal listing.
- Snapshot entries keep backend, repository, description, size, install date,
  architecture, orphan state and — for system packages — the
  explicit/dependency reason.
- Snapshot details with icon, search and backend/reason filters; comparison
  against another snapshot (the previous one by default) with added, removed,
  updated and unchanged packages and a change filter.
- Optional snapshot icons stored under
  `$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons/<snapshot-id>`; icons are not
  part of JSON exports.
- Snapshots can be exported/imported as JSON, and a selected snapshot can
  restore missing packages.
- **Package history** parsed from `/var/log/pacman.log` or
  `/var/log/apt/history.log` with installed, upgraded, removed, reinstalled
  and downgraded filters.
- **Software history centre** remembers every package QuickPackage has seen
  installed, including later-uninstalled software, with backend, source,
  description, architecture, sizes, install reason, first/last seen times,
  last install/removal times and a bounded version history. Snapshot-seeded
  entries stay in the unknown state until a successful refresh confirms them.
- Snapshots, software history and maintenance are inline pages in the main
  window; they do not open separate windows.

## AppImages

- Inspect an AppImage's embedded desktop metadata without installing it.
- Integrate an AppImage into the application menu: copy it to
  `$XDG_DATA_HOME/me.whynbnb.QuickPackage/appimages`, mark it executable, extract the
  icon and write a desktop entry.
- Launch, locate and remove installed AppImages; fall back to extract-and-run
  when FUSE is unavailable.
- Version selection prefers embedded `X-AppImage-Version`, then AppStream
  release metadata or an internal `VERSION` file, and only then the release
  file name.
- Desktop entries prefer the embedded desktop basename as the file id so
  Wayland window matching works; `StartupWMClass` is always written, old
  entries are migrated, and foreign desktop files are never overwritten.
- AppImages appear in snapshots as metadata only; their files are never
  copied into a snapshot.

## Connectivity, diagnostics and UI

- Backend diagnostics report missing tools (`pacman`, `sudo`, `checkupdates`,
  `paccache`, `paru`/`yay`, `apt-get`, `apt`, `dpkg`, `apt-cache`,
  `apt-mark`, `flatpak`, `cargo-install-update`, mise/rustup/fvm) and warn in
  the toolbar. Open them from **Help → Diagnose backends**. `checkupdates` is
  optional: update checks fall back to `pacman -Qu`.
- Explicit database sync for pacman (`-Sy`), APT (`apt-get update`) and
  Flatpak appstream metadata, with the pacman partial-upgrade warning.
- HTTP or SOCKS5 proxy support with per-backend enable switches; online
  search, Arch news, mirror status and package operations honour the proxy.
- sudo password prompt inside the app, including for the sudo calls made by
  paru/yay; rejected passwords keep the prompt open for a retry.
- Separate timeouts for local queries and downloads/builds, automatic retries
  on weak connections, and makepkg curl retry configuration.
- Collapsible and resizable activity log grouped per command, with expected
  non-zero results shown as neutral notes; the footer progress bar follows
  reported percentages.
- **Arch news** with a Chinese source from Arch Linux CN, and **mirror
  status** matched against the official Arch status feed, available from
  **Help** and the maintenance page. Mirror status is shown only when the
  configured mirrorlist actually uses Arch mirrors.
- **Remembered layout** — the window size, sidebar width, master/detail split
  and activity log height are restored between sessions. Window size memory
  is a setting and falls back to the default when a saved size no longer fits
  the current screen.
- Native Wayland with X11/XWayland fallback, light/dark/system themes and
  English/Simplified Chinese UI.
