# 安装与构建

## 环境要求

- Linux 桌面环境，支持 Wayland 或 X11（自动回退 X11/XWayland）。
- 从源码构建需要 .NET SDK 10（C# 14）；运行框架依赖版本需要 .NET 10 运行时。
- 当前系统包管理器所需的工具：

| 系统 | 必需 | 可选 |
| --- | --- | --- |
| Arch 及衍生版 | `pacman`、`sudo` | `checkupdates`（pacman-contrib）、`paccache`、AUR 使用的 `paru` 或 `yay` |
| Debian、Ubuntu 及衍生版 | `apt-get`、`dpkg`、`dpkg-query`、`apt-cache`、`apt-mark`、`sudo` | `apt`（更完整的 CLI 列表） |
| Flatpak 作用域 | `flatpak` | — |
| cargo 作用域 | `cargo`、`cargo-install-update` | — |
| mise/rustup/fvm 作用域 | 对应工具 | — |

`checkupdates` 不是必需的。没有 pacman-contrib 时，QuickPackage 会回退到
`pacman -Qu` 检查更新。

APT 支持指的是 **dpkg** 体系。只提供 `apt-get` 而没有 dpkg 的 apt-rpm
发行版（例如 PCLinuxOS、ALT Linux）不受支持。

## 从源码构建

在本仓库的检出目录中执行：

```bash
cd QuickPackage

dotnet build QuickPackage.slnx -c Release
dotnet run --project src/QuickPackage/QuickPackage.csproj
```

开发时用 `dotnet run` 启动最方便。

## 发布

框架依赖发布（需要系统安装 .NET 10 运行时）：

```bash
dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained false
```

输出目录：

```text
src/QuickPackage/bin/Release/net10.0/linux-x64/publish/
```

自包含发布（无需系统 .NET 运行时，体积更大）：

```bash
dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained true
```

如果框架依赖版本的 apphost 在当前会话中找不到运行时，可以直接运行托管入口：

```bash
dotnet path/to/publish/QuickPackage.dll
```

## 安装到当前用户

```bash
# 1. 发布
dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained false

# 2. 复制应用
rm -rf ~/.local/lib/quickpackage
mkdir -p ~/.local/lib/quickpackage
cp -r src/QuickPackage/bin/Release/net10.0/linux-x64/publish/. \
  ~/.local/lib/quickpackage/

# 3. 提供启动命令
mkdir -p ~/.local/bin
ln -sf ~/.local/lib/quickpackage/QuickPackage ~/.local/bin/QuickPackage

# 4. 安装桌面入口和图标
mkdir -p ~/.local/share/applications ~/.local/share/icons/hicolor
cp data/org.quickpackage.QuickPackage.desktop ~/.local/share/applications/
cp -r data/icons/hicolor/* ~/.local/share/icons/hicolor/
update-desktop-database ~/.local/share/applications
gtk-update-icon-cache -f -t ~/.local/share/icons/hicolor
```

从桌面环境启动前，确保 `~/.local/bin` 在 `PATH` 中。如果不希望修改
`PATH`，可以把桌面入口里的 `Exec=QuickPackage` 改成启动器的绝对路径。

## 系统级安装

```bash
sudo install -d /opt/quickpackage
sudo cp -r path/to/publish/. /opt/quickpackage/
sudo ln -sf /opt/quickpackage/QuickPackage /usr/local/bin/QuickPackage

sudo install -Dm644 data/org.quickpackage.QuickPackage.desktop \
  /usr/share/applications/org.quickpackage.QuickPackage.desktop
sudo install -d /usr/share/icons/hicolor
sudo cp -r data/icons/hicolor/* /usr/share/icons/hicolor/
sudo update-desktop-database /usr/share/applications
sudo gtk-update-icon-cache -f -t /usr/share/icons/hicolor
```

## 首次启动

- QuickPackage 先加载已安装软件包；未安装和全部视图会加载仓库目录。
- 全新配置下会自动启用当前系统实际存在的系统包管理器。pacman 与 APT 是
  互斥替代关系，普通机器只会启用其中一个。
- 如果工具栏提示缺少工具，打开**诊断后端**查看。详见[故障排查](troubleshooting.md)。
- 在 APT 系统上，如果本地包列表从未刷新过，请先点击**同步数据库**，再检查更新。

## 卸载

删除应用和启动器：

```bash
rm -rf ~/.local/lib/quickpackage
rm -f ~/.local/bin/QuickPackage
rm -f ~/.local/share/applications/org.quickpackage.QuickPackage.desktop
```

可选：删除用户数据：

```bash
rm -f ~/.config/quickpackagerc
rm -f ~/.config/quickpackage-snapshots.json
rm -f ~/.config/quickpackage-snapshot-prefs.json
rm -rf ~/.local/share/quickpackage
```

这些目录包含用户配置、快照、软件历史目录和已管理的 AppImage。删除前请备份。

系统级安装则删除 `/opt/quickpackage`、`/usr/local/bin` 中的启动器、桌面入口和
图标文件。
