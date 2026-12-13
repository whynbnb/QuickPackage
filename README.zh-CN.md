<p align="center">
  <img src="data/icons/hicolor/256x256/apps/me.whynbnb.QuickPackage.png" width="128" alt="QuickPackage 图标">
</p>

<h1 align="center">QuickPackage</h1>

<p align="center">
  在一个窗口里管理系统软件包、Flatpak、开发者工具链和 AppImage。
</p>

<p align="center">
  <a href="README.md">English</a> · <b>简体中文</b>
</p>

---

> Vibe Coding 而成（DeepSeek V4.1 Flash 1017 / OpenCode / HITL）

QuickPackage 是一个使用 C# 14 和 Avalonia 编写的 Linux 包管理器，可作为
Qt 包管理器的替代。它会使用当前系统真正拥有的包管理器：Arch 及衍生版上的
pacman + AUR，或 Debian、Ubuntu 及衍生版上的 APT/dpkg；Flatpak、cargo、
mise、rustup、fvm 和 AppImage 则各自位于独立作用域，不会与系统软件包混在一起。

<p align="center">
  <img src="docs/screenshots/main-zh-CN.png" width="1000"
       alt="QuickPackage 中文主界面，显示已安装软件包列表和软件包详情">
</p>

## 支持的包管理器

| 作用 | 后端 |
| --- | --- |
| 系统软件包 | Arch、Manjaro、CachyOS、EndeavourOS 等使用 pacman + AUR（`paru`/`yay`）；Debian、Ubuntu、Linux Mint、Pop!_OS、Kali 等使用 APT/dpkg |
| 独立作用域 | Flatpak、cargo、mise、rustup、fvm |
| AppImage | 单独管理；快照只记录元数据 |

系统后端会根据发行版家族和真实的包管理器数据库检测，而不只是看可执行文件
名字。普通系统只使用一种系统包管理器：pacman **或** APT，不会同时使用。

## 主要功能

- **统一的软件包浏览**：全部、已安装、未安装视图，支持搜索、来源/组/安装原因/
  标签过滤和更新视图。
- **完整 AUR 目录**：独立 AUR 作用域浏览完整 AUR 元数据索引，显示投票数、热度、
  过期状态，并提供 AUR 专用排序。索引可选、缓存一天，并在首次使用时加载。
- **新增软件包发现**：按 7/30/60 天筛选新加入 Arch 官方仓库的包，以及按首次
  提交时间筛选 AUR 包。衍生和第三方仓库永远不会被计入。
- **标签与收藏**：持久自定义标签、收藏标记、自动桌面应用和语言包标签，以及
  无标签过滤。
- **安全的事务预览**：pacman `--print`、`apt-get -s` 在确认前显示依赖、
  将被移除的包、下载大小和磁盘变化。
- **安装、卸载、更新、重装、仅下载、降级和本地包**：pacman 系统使用
  `.pkg.tar.*`，APT 系统使用 `.deb`。
- **独立后端**：Flatpak、cargo、mise、rustup、fvm 各有自己的列表、更新角标和操作。
- **维护中心**：孤包清理、带完整缓存列表的包缓存清理、事务历史、Arch news 和
  镜像状态集中在一个页面；Flatpak 清理保持独立动作。
- **快照与历史**：内嵌页面记录已安装集合、比较版本、恢复缺失的包，并在软件
  卸载后继续保留记录。
- **Flatpak 权限编辑**：独立窗口编辑每个应用的用户覆盖层和动态门户权限。
- **AppImage 管理器**：检查并集成 AppImage，版本和桌面入口优先使用内嵌元数据。
- **布局记忆**：窗口大小、侧边栏宽度、主从分栏和活动日志高度会在会话之间安全恢复。
- **桌面集成**：按后端配置 HTTP/SOCKS5 代理、应用内 sudo 密码提示、超时与重试、
  活动日志、浅色/深色主题、Wayland 与 X11、英文和简体中文界面。

## 快速开始

要求：.NET SDK 10（C# 14），以及 Wayland 或 X11 桌面环境。系统中必须安装
对应的系统工具：Arch 系需要 `pacman` + `sudo`，Debian 系需要
`apt-get` + `dpkg` + `sudo`。

```bash
# 构建
dotnet build QuickPackage.slnx -c Release

# 从源码运行
dotnet run --project src/QuickPackage/QuickPackage.csproj
```

发布并安装到当前用户：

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

请确保 `~/.local/bin` 在 `PATH` 中，以便桌面入口找到启动器。完整的构建、发布、
系统级安装和卸载说明见[安装与构建](docs/zh-CN/installation.md)。

正式发布产物（Native AOT tarball、`.deb`、Arch 包和 AppImage）由
`./packaging/build.sh` 生成；发布通道矩阵和 arm64 CI 要求见
[packaging/README.md](packaging/README.md)。

## 文档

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

## 开源协议

QuickPackage 是自由软件，采用 GNU General Public License v3.0 或更高版本
（**GPL-3.0-or-later**）发布。完整文本见 [LICENSE](LICENSE)。

## 仓库结构

```text
QuickPackage.slnx              解决方案
src/QuickPackage/              Avalonia 应用
data/                          桌面入口、AppStream 元数据和图标
packaging/                     发布通道和打包脚本
docs/en, docs/zh-CN            双语详细文档
```

<p align="center">
  <a href="README.md">Read in English</a>
</p>
