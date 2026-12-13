# Backends

QuickPackage has one **system** package manager and a set of **isolated**
backends. The system manager owns the main package scope; isolated backends
never mix with it or with each other.

## System backend detection

The system backend is selected from:

1. the enabled backend settings (`EnablePacman`, `EnableAur`, `EnableApt`);
2. the distribution family from `/etc/os-release` (`ID`, `ID_LIKE`);
3. the real package-manager database, not just executable names.

pacman requires `pacman` in `PATH`, `/etc/pacman.conf` and `/var/lib/pacman`.
APT requires `apt-get`, `apt`, `dpkg`, `dpkg-query` and
`/var/lib/dpkg/status`.

The database checks matter because Debian and Ubuntu package an unrelated
ncurses game whose binary is also called `pacman`. A machine with that game
must not select the pacman backend. On a normal machine the two managers do
not coexist; when both are installed, the distribution family decides:

- Debian family → APT;
- Arch family → pacman.

APT means the **dpkg** stack. apt-rpm systems that provide `apt-get` without
dpkg (PCLinuxOS, ALT Linux and similar) are not supported and the diagnostics
report the missing dpkg tools.

## pacman and AUR

Used on Arch, Manjaro, CachyOS, EndeavourOS, Garuda, Artix and similar
systems.

- Installed packages: `pacman -Qi`
- Available packages and metadata: `pacman -Si`
- Orphans: `pacman -Qdtq`
- File list: `pacman -Ql`
- Install/remove: `pacman -S` / `pacman -Rns`
- Local archive: `pacman -U`
- Update check: `checkupdates`, falling back to `pacman -Qu` when
  pacman-contrib is not installed
- Full upgrade: `pacman -Syu`
- AUR updates: `paru -Sua` or `yay -Sua`
- Cache cleanup: `paccache` when available, otherwise `pacman -Sc` / `-Scc`
- History: `/var/log/pacman.log`

The AUR helper is chosen in Preferences. Only installed helpers are offered;
`paru` and `yay` are supported. Ignored pacman/AUR packages are passed to
pacman and the helper as `--ignore`.

### AUR catalogue and metadata

The AUR scope reads the official AUR metadata archive,
`https://aur.archlinux.org/packages-meta-v1.json.gz`, rather than issuing
broad RPC search requests. The archive is about 11 MB compressed and expands
to about 58 MB of JSON; QuickPackage streams it into a compact one-line-per-
package TSV cache (about 22 MB) and reuses that cache for 24 hours. A failed
download falls back to the previous cache.

Each entry provides the package name, version, description, URL, maintainer,
votes, popularity, out-of-date timestamp, `FirstSubmitted` and
`LastModified`. The AUR scope uses these values for its rows, details, sort
menu and 7/30/60-day first-submission filter. Installed AUR packages inherit
the same metadata when the archive is merged.

When **Load the complete AUR index** is disabled, the archive is not
downloaded and the AUR scope contains installed AUR packages only.

### Repository new-package baseline

pacman's local database has no package-addition date. The **new in repository**
filter compares today's sync catalogue with an Arch Linux Archive repository
database from 60 days ago. Only official repositories are compared (`core`,
`extra`, `multilib`, `community`, their testing variants and
`gnome-unstable`/`kde-unstable`); derivative and third-party repositories are
never included.

The baseline is cached under the data directory and reused until an official
package name appears that it does not know, or until the cache is seven days
old. A local first-seen index provides the offline fallback and the build-date
proxy for the 7- and 30-day windows. Disabling the filter prevents these
downloads and index updates.

pacman must never be partially updated. Update operations use one full
`-Syu`; the app warns about the partial-upgrade risk before syncing databases
without upgrading.

## APT and dpkg

Used on Debian, Ubuntu, Linux Mint, Pop!_OS, Kali, Deepin, Devuan and similar
dpkg systems.

- Installed packages and status: `dpkg-query`
- Install reasons: `apt-mark showmanual` / `showhold`
- Available packages and descriptions: `apt-cache dumpavail`
- Candidate versions, suites and origins: `apt list`
- Update check: `apt list --upgradable`
- Install/remove/reinstall/download-only:
  `apt-get install` / `apt-get remove` / `--reinstall` / `--download-only`
- Upgrade selected packages: `apt-get install --only-upgrade`
- Local package: `apt-get install ./package.deb`
- Cached-version downgrade: `apt-get install --allow-downgrades`
- Orphans: `apt-get -s autoremove --purge`
- Package files: `dpkg -L`, plus conffile remnants
- Cache cleanup: `apt-get autoclean` / `apt-get clean`
- History: `/var/log/apt/history.log`

Package sections are surfaced as groups. Origins are APT suites such as
`stable`, `noble-updates` or `trixie-security`.

**Held packages.** `apt-mark hold` changes the dpkg status to `hi`. Such a
package is installed and remains visible in the list, snapshots and version
queries, but it is removed from the upgradable set so the UI does not offer an
upgrade that apt-get would refuse.

**Noninteractive operations.** Privileged APT calls use
`sudo env LANG=C LC_ALL=C DEBIAN_FRONTEND=noninteractive
APT_LISTCHANGES_FRONTEND=none NEEDRESTART_MODE=a apt-get ...`. sudo's default
`env_reset` would otherwise strip the frontend and proxy variables.

APT update checks read the cached package lists. Use **Sync databases**
(`apt-get update`) first if the lists are stale. APT upgrades only the
selected packages, not the whole system.

## Flatpak

- List: `flatpak list --app --columns=...`
- Details: `flatpak info`
- Install/update/uninstall: `flatpak install -y`, `flatpak update -y`,
  `flatpak uninstall -y`
- Permissions: per-application user override file, plus
  `flatpak override --show`, `flatpak permission-set` and
  `flatpak permission-remove`
- Unused runtimes: `flatpak uninstall --unused -y`

Flatpak applications are identified by their application id. Details include
remote, branch, installation, runtime, SDK, license, commit date and sandbox
permissions.

## cargo

- Installed binaries: cargo install metadata
- Updates: `cargo install-update` / `cargo-install-update`
- Reinstall/uninstall: the matching cargo commands

cargo packages are identified by crate name.

## mise, rustup and fvm

These are optional isolated scopes, disabled by default:

- **mise** — tool versions from mise; upgrades use `mise upgrade`.
- **rustup** — toolchains and targets; updates use `rustup update`.
- **fvm** — Flutter versions managed by fvm.

They have their own sidebar entries and update badges.

## AppImage

AppImages are not installed through a package manager. QuickPackage copies the
file into its own store, marks it executable, extracts the icon and writes a
desktop entry. The AppImage backend appears in snapshots as metadata only;
its files are never copied into a snapshot.

Version selection prefers the embedded `X-AppImage-Version`, then AppStream
release metadata or an internal `VERSION` file, and only then the release file
name. Desktop entries prefer the embedded desktop basename so Wayland window
matching works, always write `StartupWMClass`, migrate old entries, and never
overwrite a foreign desktop file.

## Isolation rules

- The main list contains only the active system backend.
- **All packages** and **Not installed** list repository packages only;
  **Installed** and **Updates** include installed AUR packages; **AUR** has
  its own catalogue scope.
- Each isolated backend has its own query, filters, actions and update badge.
- Dependency resolution, file lists and install-reason actions only run for
  the backends that support them.
- pacman-only actions are not shown for APT packages, and APT-only actions are
  not shown for pacman packages.
- Ignored updates, snapshots and the software history use backend-qualified
  identities.
