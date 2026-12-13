# Troubleshooting

## Start with diagnostics

Open **Help → Diagnose backends**. It lists every tool the enabled backends
need, whether it is required or optional, and whether it was found. The
toolbar also shows a warning icon when a required tool is missing.

Common requirements:

- Arch: `pacman`, `sudo`; `checkupdates` and `paccache` are optional.
- Debian/Ubuntu: `apt-get`, `apt`, `dpkg`, `dpkg-query`, `apt-cache`, `apt-mark`
  and `sudo`.
- Flatpak: `flatpak`.
- cargo: `cargo` and `cargo-install-update`.

## The wrong system backend is selected

QuickPackage selects the system backend from the distribution family and the
real package-manager database. If the wrong one is shown:

1. Open Preferences and check `EnablePacman`, `EnableAur` and `EnableApt`.
2. Make sure only the intended system manager is enabled.
3. Confirm the tools exist: `command -v pacman`, `command -v apt-get`,
   `dpkg-query --version`.

Debian and Ubuntu package a game whose binary is also called `pacman`.
QuickPackage requires `/etc/pacman.conf` and `/var/lib/pacman`, so the game
cannot select the pacman backend.

apt-rpm systems that provide `apt-get` without dpkg are not supported; the
diagnostics will report the missing dpkg tools.

## The AUR scope is empty or incomplete

The complete AUR catalogue is optional and lazily loaded on the first visit
to the AUR scope.

1. Check **Load the complete AUR index** in Preferences. When it is off, the
   AUR scope intentionally shows installed AUR packages only.
2. The first visit downloads the official metadata archive (about 11 MB,
   cached for 24 hours) and converts it to a local cache. It can take a few
   seconds on a slow connection.
3. The activity log reports the failing URL if the download fails. A stale
   cache is reused when available.
4. Delete `$XDG_DATA_HOME/me.whynbnb.QuickPackage/aur-index` to force a new
   download.
5. The AUR new-package filter appears only after the index has loaded and
   resets whenever you leave the AUR scope.

## The new-package filter is empty or wrong

On pacman systems, **new in repository** compares the current sync catalogue
with an Arch Linux Archive repository database from 60 days ago.

- Only official Arch repositories are considered. Packages from derivative or
  third-party repositories such as `endeavouros` or `chaotic-aur` never match.
- The first use downloads the historical index and caches it. A slow or
  blocked network leaves the list empty until the download completes.
- The cache is refreshed when a previously unknown official package name
  appears or after seven days.
- Delete `$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-baseline` and
  `repo-package-first-seen.tsv` to reset the filter.
- Disabling **Show newly added repository packages filter** stops the
  downloads and local index updates.
- The filter is only available in **All packages** and **Not installed**; it
  resets when you move to an installed or update scope.

## sudo password or permission problems

- QuickPackage asks for the sudo password inside the app when no cached
  credentials are available.
- A rejected password keeps the prompt open for a retry.
- paru/yay receive an in-app askpass helper for their own sudo calls.
- If operations still fail, verify `sudo -v` works in a terminal and that the
  user is allowed to run the package manager with sudo.
- On systems without sudo, install sudo or run the app as a user with the
  required privileges.

## APT updates do not appear

1. Press **Sync databases** to run `apt-get update`; APT update checks read the
   cached package lists.
2. Check whether the package is held with `apt-mark showhold`. Held packages
   stay installed but are intentionally not offered as upgrades.
3. Check whether the package is ignored in QuickPackage; it will have an
   Ignored badge. Use **Cancel ignored updates**.
4. Check the origin filter and the updates-only filter.

APT upgrades use `apt-get install --only-upgrade` for the selected packages;
they do not upgrade the whole system.

## `checkupdates` is missing

This is optional. When pacman-contrib is not installed, update checks fall
back to `pacman -Qu`. Install `pacman-contrib` if you want the helper's
temporary-sync behavior.

If `pacman -Qu` reports an outdated or empty result, sync the databases first
(**Sync databases**), then check for updates again. A full `pacman -Syu`
should follow a database sync to avoid a partial upgrade.

## Cache cleanup does not free space

Open **System maintenance → Cache cleanup**. The tab reports the system cache
size and the AUR helper cache when `paru` or `yay` is installed.

- **Clean uninstalled packages** removes cached packages that are no longer
  installed.
- **Keep the latest versions** uses `paccache` when available.
- **Clean all** empties the package cache, including the AUR helper's clone
  directories and built packages.
- Flatpak runtime cleanup is separate: use **Packages → Flatpak cleanup**.
- A package manager or helper can hold its lock; close a running transaction
  and retry.

## Window size or sidebar width is not restored

Window size memory is a setting (**Remember window size**, default on).

- A saved size that no longer fits the current work area is discarded and the
  default 1320×820 is used. This is expected after changing monitors or
  scaling.
- Turning the setting off clears the saved size.
- Delete `WindowWidth`, `WindowHeight` or `SidebarWidth` from
  `quickpackagerc` to reset the geometry.
- The sidebar width is clamped to 150–360 px and shrinks on very narrow
  windows.

## Tags are missing or unexpected

- **Desktop app** is derived from installed packages' `.desktop` entries and
  is never applied to uninstalled packages.
- Language tags only cover `python-`, `haskell-`, `perl-` and `ruby-`
  package-name prefixes. They identify language packages, not the language an
  application is written in; the runtime itself is excluded.
- The build-age pill only applies to pacman/AUR packages built over a year
  ago.
- Custom tags and favourites live in `package-tags.json` and survive
  uninstallation. Delete that file to reset them.

## Mirror status is hidden or empty

Mirror status matches the configured pacman mirrorlist against the official
Arch mirror status feed. It is available from **Help → Mirror status** and
the maintenance page.

- On APT systems both Arch news and mirror status are hidden.
- On Manjaro, CachyOS and other derivatives that maintain their own mirror
  set, the entry is hidden unless the mirrorlist actually contains Arch
  mirrors.
- If the entry is visible but empty, verify that `/etc/pacman.d/mirrorlist`
  contains `Server =` lines and that the network/proxy can reach
  `archlinux.org`.

## Arch news is missing

Arch news and mirror status are Arch-only entries and are hidden on APT
systems. On pacman systems, check the source selector (official English or
Arch Linux CN Chinese) and the proxy settings. They are available under
**Help** and in the maintenance page.

## Timeouts and network failures

- `CommandTimeout` controls local queries and metadata.
- `DownloadTimeout` controls downloads, builds, installs and removals.
- `NetworkRetries` retries update checks and failed network operations.
- Increase the timeouts in Preferences on slow connections, then retry.
- The activity log shows the exact command and its output; check it for the
  failing URL or mirror.

## Proxy problems

- Set the proxy mode, host and port in Preferences.
- Enable the proxy for each backend that should use it.
- The proxy test button uses a simple HTTPS request; a blocked test host does
  not necessarily mean the package mirrors are blocked.
- APT operations re-apply proxy variables through `sudo env`; if a system-wide
  sudo policy blocks environment changes, configure the proxy in APT itself.
- pacman and AUR helpers may require proxy configuration in
  `/etc/pacman.conf` or the helper's own settings when sudo strips variables.

## Uninstall is slow

Uninstalling runs one queue per backend in parallel, and requests inside a
queue are serial to respect package-manager locks. Each APT removal is a
separate apt-get call, so many packages take longer than one bulk removal.

Disable **Uninstall packages in parallel** in Preferences for strictly serial
behavior. Only the affected backends are reloaded and no update check is run.

## Wayland or window/icon issues

- QuickPackage uses Wayland when available and falls back to X11/XWayland.
- AppImage desktop entries always write `StartupWMClass`; if a launcher was
  pinned before the entry was migrated, unpin and pin it again.
- If the window appears without a taskbar icon, check that the desktop entry
  installed from `data/` is in `$XDG_DATA_HOME/applications` and that the icon
  theme cache was refreshed.

## Where the logs are

- Application activity: the in-app activity log.
- pacman transactions: `/var/log/pacman.log`.
- APT transactions: `/var/log/apt/history.log`.
- Configuration: `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackagerc`.
- Data, tags and caches: see [Configuration](configuration.md).

## Reset a broken configuration

Back up the files first, then remove the relevant one:

- settings: `quickpackagerc`;
- snapshots: `quickpackage-snapshots.json`;
- snapshot preference: `quickpackage-snapshot-prefs.json`;
- software history: `$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-catalog.json`;
- tags and favourites:
  `$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-tags.json`;
- AUR cache: `$XDG_DATA_HOME/me.whynbnb.QuickPackage/aur-index`;
- new-package caches: `$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-baseline`
  and `repo-package-first-seen.tsv`.
