# Installation

## Requirements

- Linux desktop with Wayland or X11 (X11/XWayland fallback is automatic).
- .NET SDK 10 (C# 14) to build from source, or the .NET 10 runtime to run a
  framework-dependent build.
- The system tools for the package manager that owns the machine:

| System | Required | Optional |
| --- | --- | --- |
| Arch and derivatives | `pacman`, `sudo` | `checkupdates` (pacman-contrib), `paccache`, `paru` or `yay` for AUR |
| Debian, Ubuntu and derivatives | `apt-get`, `apt`, `dpkg`, `dpkg-query`, `apt-cache`, `apt-mark`, `sudo` | — |
| Flatpak scope | `flatpak` | — |
| cargo scope | `cargo`, `cargo-install-update` | — |
| mise/rustup/fvm scopes | the matching tool | — |

`checkupdates` is optional. When pacman-contrib is not installed,
QuickPackage falls back to `pacman -Qu` for update checks.

APT support means the **dpkg** stack. apt-rpm distributions that ship
`apt-get` without dpkg (for example PCLinuxOS or ALT Linux) are not
supported.

## Build from source

From a checkout of this repository:

```bash
cd QuickPackage

dotnet build QuickPackage.slnx -c Release
dotnet run --project src/QuickPackage/QuickPackage.csproj
```

`dotnet run` is the quickest way to try the application during development.

## Publish

Framework-dependent publish (requires the .NET 10 runtime):

```bash
dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained false
```

The output is in:

```text
src/QuickPackage/bin/Release/net10.0/linux-x64/publish/
```

Self-contained publish (no .NET runtime required, larger output):

```bash
dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained true
```

If the framework-dependent apphost cannot find the runtime in your session,
run the managed entry point instead:

```bash
dotnet path/to/publish/QuickPackage.dll
```

## Install for the current user

```bash
# 1. Publish
dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained false

# 2. Copy the application
rm -rf ~/.local/lib/quickpackage
mkdir -p ~/.local/lib/quickpackage
cp -r src/QuickPackage/bin/Release/net10.0/linux-x64/publish/. \
  ~/.local/lib/quickpackage/

# 3. Make the launcher available
mkdir -p ~/.local/bin
ln -sf ~/.local/lib/quickpackage/QuickPackage ~/.local/bin/QuickPackage

# 4. Install the desktop entry and icons
mkdir -p ~/.local/share/applications ~/.local/share/icons/hicolor
cp data/me.whynbnb.QuickPackage.desktop ~/.local/share/applications/
cp -r data/icons/hicolor/* ~/.local/share/icons/hicolor/
update-desktop-database ~/.local/share/applications
gtk-update-icon-cache -f -t ~/.local/share/icons/hicolor
```

Make sure `~/.local/bin` is in `PATH` before launching from the desktop
environment. If you prefer not to touch `PATH`, change `Exec=QuickPackage` in
the desktop entry to the absolute path of the launcher.

## System-wide install

```bash
sudo install -d /opt/quickpackage
sudo cp -r path/to/publish/. /opt/quickpackage/
sudo ln -sf /opt/quickpackage/QuickPackage /usr/local/bin/QuickPackage

sudo install -Dm644 data/me.whynbnb.QuickPackage.desktop \
  /usr/share/applications/me.whynbnb.QuickPackage.desktop
sudo install -d /usr/share/icons/hicolor
sudo cp -r data/icons/hicolor/* /usr/share/icons/hicolor/
sudo update-desktop-database /usr/share/applications
sudo gtk-update-icon-cache -f -t /usr/share/icons/hicolor
```

## First launch

- QuickPackage loads installed packages first; the not-installed and all
  views load the repository catalogue.
- On a fresh configuration it enables the system manager that is actually
  present. pacman and APT are alternatives, so a normal machine enables only
  one of them.
- The complete AUR index is downloaded lazily the first time the **AUR**
  scope is opened. The repository new-package filter downloads its historical
  baseline the first time a 7/30/60-day window is selected.
- Open **Help → Diagnose backends** if the toolbar reports missing tools. See
  [Troubleshooting](troubleshooting.md).
- On APT systems, press **Sync databases** before checking for updates if the
  local package lists have never been refreshed.

## Uninstall

Remove the application and launcher:

```bash
rm -rf ~/.local/lib/quickpackage
rm -f ~/.local/bin/QuickPackage
rm -f ~/.local/share/applications/me.whynbnb.QuickPackage.desktop
```

Optionally remove user data:

```bash
rm -rf ~/.config/me.whynbnb.QuickPackage
rm -rf ~/.local/share/me.whynbnb.QuickPackage
```

These directories contain user configuration, snapshots, the software
history catalogue, custom tags, managed AppImages and optional AUR/repository
caches. Back them up before deleting.

For a system-wide install, remove `/opt/quickpackage`, the launcher in
`/usr/local/bin`, the desktop entry and the icon files instead.
