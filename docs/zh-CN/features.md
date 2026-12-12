# 功能说明

QuickPackage 将**系统软件包**与**独立工具链**分开。主软件包作用域属于系统包管理器；
其他后端各有侧边栏入口，不会与系统列表混在一起。

## 系统软件包

- **pacman + AUR**：适用于 Arch、Manjaro、CachyOS、EndeavourOS、Garuda、
  Artix 等 pacman 系发行版。支持 `paru` 和 `yay`，可在设置中选择已安装的
  AUR 助手。
- **APT/dpkg**：适用于 Debian、Ubuntu、Linux Mint、Pop!_OS、Kali、Deepin、
  Devuan 等 dpkg 系发行版。已安装包和安装原因来自 `dpkg-query` 与
  `apt-mark`；可用包和描述来自 `apt-cache dumpavail`；更新检查使用
  `apt list --upgradable`；操作使用 `apt-get`。
- **每台机器只使用一种系统包管理器。** pacman 与 APT 是互斥替代关系。
  QuickPackage 根据发行版家族和真实包管理器数据库判断，因此 Debian/Ubuntu
  仓库里那个同名的 ncurses 游戏 `pacman` 不会误触发 pacman 后端。
- **被 hold 的 APT 包**（`apt-mark hold`）仍显示在已安装列表和快照中，
  但不会出现在可更新列表里。

## 浏览与过滤

- 已安装、未安装、全部视图，基于完整的 pacman 同步目录或 APT 归档目录；
  未安装的仓库包可以直接搜索、查看和安装。
- 按名称、包 ID、描述、Provides 和组搜索，支持最近搜索和 `Ctrl+F` 聚焦。
- 来源、组、安装状态、安装原因过滤。主作用域提供系统仓库（pacman/AUR 或
  APT suite），独立后端只提供自己的来源。
- 当前系统后端的孤包视图和批量删除。
- 显式安装/依赖安装标签，一键转为显式安装。
- 按名称、安装大小/下载大小、安装日期、构建日期、来源或更新状态排序，
  并记住排序方向。
- 多选模式：全选、清除、批量安装、批量卸载和**清除过滤器**。
- 可点击的正向/反向依赖标签、软件包前进/后退导航，以及递归依赖树窗口。

## 事务与操作

- 安装、卸载、更新、重装、仅下载前提供**事务预览**：pacman 使用
  `--print`，APT 使用 `apt-get -s`，确认前可看到依赖、递归移除、下载大小和
  磁盘变化。
- 支持安装、卸载、更新、重装、仅下载，以及从包缓存降级。
- 安装本地包：pacman 系统使用 `pacman -U` 安装 `.pkg.tar.*`，APT 系统使用
  `apt-get install` 安装 `.deb`。
- **全部更新**覆盖所有已启用后端；批量更新跟随当前系统/AUR chip。APT 只升级
  选中的包（`apt-get install --only-upgrade`），不会升级整个系统。
- **忽略更新**按后端分别记忆。pacman/AUR 条目会作为 `--ignore` 传给 pacman
  和 AUR 助手；APT 在构造单包升级列表时跳过。
- 卸载按后端并行排队（pacman 与 AUR 共用队列），同一队列内串行执行以尊重
  包管理器锁；只刷新受影响的后端，不执行网络更新检查。可在设置中通过
  `ParallelUninstall` 关闭并行。

## 独立后端

- **Flatpak**：应用和运行时，详情包括来源远程、分支、系统/用户安装、运行时、
  SDK、许可证、提交日期和沙箱权限。
- **Flatpak 权限管理**：编辑共享资源、socket、设备、特性、文件系统访问、
  持久路径、环境变量、会话/系统 D-Bus 名称和 USB 设备规则。编辑器写入每个
  应用的用户覆盖层，显示每个值来自应用、系统/全局覆盖还是用户，并可恢复默认。
  动态门户权限通过 Flatpak permission store 编辑。
- **cargo**：已安装二进制，通过 `cargo-install-update` 检查更新。
- 可选的 **mise**、**rustup**、**fvm** 工具链作用域，各有独立更新角标。

## 快照与历史

- **快照**优先使用各后端原生导出：pacman/AUR 已安装列表、dpkg 已安装列表、
  Flatpak refs、cargo 安装列表；不可用时回退到普通列表。
- 快照条目保留后端、仓库、描述、大小、安装日期、架构、孤包状态；系统包还会
  保留显式/依赖安装原因。
- 快照详情支持图标、搜索、后端/原因过滤；可与另一个快照（默认上一个）比较，
  显示新增、移除、更新和未变化，并支持变化过滤器。
- 可选快照图标保存在
  `$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons/<snapshot-id>`，不会进入 JSON 导出。
- 快照可导出/导入 JSON，并可为选中快照恢复缺失的包。
- **包历史**读取 `/var/log/pacman.log` 或 `/var/log/apt/history.log`，支持
  安装、升级、移除、重装、降级过滤。
- **软件历史中心**记录 QuickPackage 见过的所有已安装软件，包括后来卸载的软件；
  保存后端、来源、描述、架构、大小、安装原因、首次/最后出现时间、最后安装/
  卸载时间和有界的版本历史。由快照补充的条目在成功刷新确认前保持“未知”状态。

## AppImage

- 不安装也可以查看 AppImage 内嵌的桌面元数据。
- 一键集成到应用菜单：复制到 `$XDG_DATA_HOME/me.whynbnb.QuickPackage/appimages`，
  设置可执行权限，提取图标并写入桌面入口。
- 支持启动、定位和删除已安装 AppImage；FUSE 不可用时回退到解包运行。
- 版本优先读取内嵌 `X-AppImage-Version`，其次 AppStream 发布元数据或内部
  `VERSION` 文件，最后才回退到文件名。
- 桌面入口优先使用内嵌 desktop 文件名作为文件 ID，以便 Wayland 窗口匹配；
  始终写入 `StartupWMClass`，迁移旧条目，且绝不覆盖外来桌面文件。
- AppImage 在快照中只记录元数据，绝不复制 AppImage 文件。

## 网络、诊断与界面

- 后端诊断会报告缺失工具（`pacman`、`sudo`、`checkupdates`、`paccache`、
  `paru`/`yay`、`apt-get`、`apt`、`dpkg`、`apt-cache`、`apt-mark`、
  `flatpak`、`cargo-install-update`、mise/rustup/fvm），并在工具栏提示。
  `checkupdates` 为可选项：缺失时回退到 `pacman -Qu`。
- 显式同步数据库：pacman（`-Sy`）、APT（`apt-get update`）和 Flatpak
  appstream 元数据，并保留 pacman 部分升级警告。
- HTTP 或 SOCKS5 代理，支持逐后端启用；在线搜索、Arch news、镜像状态和
  软件包操作都遵循代理设置。
- 应用内 sudo 密码提示，包括 paru/yay 内部调用的 sudo；密码错误时保持提示，
  可重试。
- 本地查询与下载/构建分别设置超时，弱网自动重试，并为 makepkg 的 curl
  配置传输重试。
- 可折叠、可调整高度的活动日志，按命令分组，预期的非零结果以中性提示显示；
  底部进度条跟随命令报告的比例。
- **Arch news** 支持 Arch Linux CN 中文源；**镜像状态**与 Arch 官方状态源匹配。
  只有当前 mirrorlist 确实使用 Arch 镜像时才显示镜像状态。
- 原生 Wayland，回退 X11/XWayland；浅色/深色/跟随系统主题；英文/简体中文界面。
