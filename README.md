<p align="center">
  <img src="data/icons/hicolor/256x256/apps/me.whynbnb.QuickPackage.png" width="128" alt="QuickPackage icon">
</p>

<h1 align="center">QuickPackage</h1>

<p align="center">
  One desktop window for system packages, Flatpak, developer toolchains and AppImages.
</p>

<p align="center">
  <b>English</b> · <a href="README.zh-CN.md">简体中文</a>
</p>

---

> Made with vibe coding (DeepSeek V4.1 Flash 1017 / OpenCode / HITL)

QuickPackage is a Qt-replacement package manager for Linux, built with C# 14
and Avalonia. It uses the package manager that actually owns the machine —
pacman plus AUR on Arch and its derivatives, or APT/dpkg on Debian, Ubuntu
and their derivatives — and keeps Flatpak, cargo, mise, rustup, fvm and
AppImages in separate scopes that never mix with system packages.

<p align="center">
  <img src="docs/screenshots/main-en.png" width="1000"
       alt="QuickPackage main window showing installed packages and package details">
</p>

## Supported package managers

| Role | Backends |
| --- | --- |
| System packages | pacman + AUR (`paru`/`yay`) on Arch, Manjaro, CachyOS, EndeavourOS and similar; APT/dpkg on Debian, Ubuntu, Linux Mint, Pop!_OS, Kali and similar |
| Isolated scopes | Flatpak, cargo, mise, rustup, fvm |
| AppImages | Managed separately; snapshots record metadata only |

The system backend is detected from the distribution family and the real
package-manager database, not just from executable names. A normal system
uses one system manager: pacman **or** APT, never both.

## Highlights

- **Unified package browsing** — all, installed and not-installed views,
  search, origin/group/reason/tag filters and an update view.
- **Complete AUR catalogue** — a dedicated AUR scope browses the full AUR
  metadata index, with votes, popularity, out-of-date state and AUR-specific
  sorting. The index is optional, cached for a day and loaded on first use.
- **New-package discovery** — 7/30/60-day filters for packages newly added to
  the official Arch repositories and for newly submitted AUR packages.
  Derivative and third-party repositories are never included.
- **Tags and favourites** — persistent custom tags, a favourite marker,
  automatic desktop-app and language-package tags, and a filter for untagged
  packages.
- **Safe transactions** — pacman `--print` and `apt-get -s` previews show
  dependencies, removals, download size and disk change before you confirm.
- **Install, remove, update, reinstall, download-only, downgrade and local
  packages** — `.pkg.tar.*` on pacman systems and `.deb` on APT systems.
- **Isolated backends** — Flatpak, cargo, mise, rustup and fvm each have
  their own list, update badge and actions.
- **Maintenance centre** — orphan removal, package-cache cleanup with the full
  cached lists, transaction history, Arch news and mirror status in one page;
  Flatpak cleanup stays a separate action.
- **Snapshots and history** — inline pages for capturing installed sets,
  comparing versions, restoring missing packages and remembering software
  after it is uninstalled.
- **Flatpak permission editing** — a dedicated window for the per-application
  user override layer and dynamic portal permissions.
- **AppImage manager** — inspect and integrate AppImages, with embedded
  metadata used for versions and desktop entries.
- **Remembered layout** — window size, sidebar width, master/detail split and
  activity log height are restored safely between sessions.
- **Desktop integration** — HTTP/SOCKS5 proxies per backend, sudo prompts in
  the app, retries and timeouts, activity log, light/dark themes, Wayland and
  X11, English and Simplified Chinese UI.

## Quick start

Requirements: .NET SDK 10 (C# 14) and a Linux desktop with Wayland or X11.
The matching system tools must be installed: `pacman` + `sudo` on Arch
systems, or `apt-get` + `dpkg` + `sudo` on Debian systems.

```bash
# Build
dotnet build QuickPackage.slnx -c Release

# Run from the source tree
dotnet run --project src/QuickPackage/QuickPackage.csproj
```

Publish and install for the current user:

```bash
dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained false

mkdir -p ~/.local/lib/quickpackage ~/.local/bin \
  ~/.local/share/applications ~/.local/share/icons/hicolor
cp -r src/QuickPackage/bin/Release/net10.0/linux-x64/publish/. \
  ~/.local/lib/quickpackage/
ln -sf ~/.local/lib/quickpackage/QuickPackage ~/.local/bin/QuickPackage
cp data/me.whynbnb.QuickPackage.desktop ~/.local/share/applications/
cp -r data/icons/hicolor/* ~/.local/share/icons/hicolor/
update-desktop-database ~/.local/share/applications
gtk-update-icon-cache -f -t ~/.local/share/icons/hicolor
```

Keep `~/.local/bin` in `PATH` so the desktop entry can find the launcher. See
[Installation](docs/en/installation.md) for the full build, publish,
system-wide and uninstall instructions.

Official release artifacts (Native AOT tarball, `.deb`, Arch package and
AppImage) are built with `./packaging/build.sh`; see
[packaging/README.md](packaging/README.md) for the channel matrix and the arm64
CI requirements.

## Documentation

| English | 简体中文 |
| --- | --- |
| [Documentation index](docs/en/README.md) | [文档索引](docs/zh-CN/README.md) |
| [Features](docs/en/features.md) | [功能说明](docs/zh-CN/features.md) |
| [Installation](docs/en/installation.md) | [安装与构建](docs/zh-CN/installation.md) |
| [Usage](docs/en/usage.md) | [使用指南](docs/zh-CN/usage.md) |
| [Configuration](docs/en/configuration.md) | [配置参考](docs/zh-CN/configuration.md) |
| [Backends](docs/en/backends.md) | [后端说明](docs/zh-CN/backends.md) |
| [Troubleshooting](docs/en/troubleshooting.md) | [故障排查](docs/zh-CN/troubleshooting.md) |
| [Development](docs/en/development.md) | [开发与验证](docs/zh-CN/development.md) |

## License

QuickPackage is free software released under the GNU General Public License,
version 3.0 or later (**GPL-3.0-or-later**). See [LICENSE](LICENSE) for the
full text.

## Repository layout

```text
QuickPackage.slnx              solution
src/QuickPackage/              Avalonia application
data/                          desktop entry, AppStream metadata and icons
packaging/                     release channels and package builders
docs/en, docs/zh-CN            detailed bilingual documentation
```

<p align="center">
  <a href="README.zh-CN.md">阅读中文版</a>
</p>
