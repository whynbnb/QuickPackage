# 后端说明

QuickPackage 有一个**系统**包管理器和一组**独立**后端。系统包管理器拥有主
软件包作用域；独立后端不会与它或其他后端混合。

## 系统后端检测

系统后端由以下因素决定：

1. 已启用的后端设置（`EnablePacman`、`EnableAur`、`EnableApt`）；
2. `/etc/os-release` 中的发行版家族（`ID`、`ID_LIKE`）；
3. 真实的包管理器数据库，而不只是可执行文件名字。

pacman 需要 `PATH` 中存在 `pacman`、`/etc/pacman.conf` 和 `/var/lib/pacman`。
APT 需要 `apt-get`、`apt`、`dpkg`、`dpkg-query` 和 `/var/lib/dpkg/status`。

数据库检查很重要，因为 Debian/Ubuntu 仓库里有一个同名的 ncurses 游戏，它的
二进制也叫 `pacman`。安装了该游戏的机器不能被识别成 pacman 系统。正常机器上
两种包管理器不会共存；如果同时安装，则按发行版家族决定：

- Debian 家族 → APT；
- Arch 家族 → pacman。

APT 指的是 **dpkg** 体系。只提供 `apt-get` 而没有 dpkg 的 apt-rpm 系统
（PCLinuxOS、ALT Linux 等）不受支持，诊断会显示缺失的 dpkg 工具。

## pacman 与 AUR

适用于 Arch、Manjaro、CachyOS、EndeavourOS、Garuda、Artix 等系统。

- 已安装包：`pacman -Qi`
- 可用包和元数据：`pacman -Si`
- 孤包：`pacman -Qdtq`
- 文件列表：`pacman -Ql`
- 安装/卸载：`pacman -S` / `pacman -Rns`
- 本地包：`pacman -U`
- 更新检查：`checkupdates`；没有 pacman-contrib 时回退到 `pacman -Qu`
- 完整升级：`pacman -Syu`
- AUR 更新：`paru -Sua` 或 `yay -Sua`
- 缓存清理：优先 `paccache`，否则 `pacman -Sc` / `-Scc`
- 历史：`/var/log/pacman.log`

AUR 助手在设置中选择。只提供已安装的助手；支持 `paru` 和 `yay`。被忽略的
pacman/AUR 包会作为 `--ignore` 传给 pacman 和助手。

### AUR 目录与元数据

AUR 作用域读取官方 AUR 元数据快照
`https://aur.archlinux.org/packages-meta-v1.json.gz`，而不是发起宽泛的 RPC
搜索。压缩包约 11 MB，解压后约 58 MB JSON；QuickPackage 边下载边解析，写入
每行一个包的紧凑 TSV 缓存（约 22 MB），并在 24 小时内复用。下载失败时回退到
上一次缓存。

每个条目提供包名、版本、描述、URL、维护者、投票数、热度、过期时间戳、
`FirstSubmitted` 和 `LastModified`。AUR 作用域用这些值显示行信息、详情、排序
菜单和 7/30/60 天首次提交过滤器。索引合并后，已安装的 AUR 包也会补齐相同
元数据。

关闭**加载完整 AUR 索引**后不会下载该快照，AUR 作用域只包含已安装的 AUR 包。

### 仓库新增基线

pacman 本地数据库没有“包加入仓库”的日期。**新增软件包**过滤器把当前同步目录
与 60 天前的 Arch Linux Archive 仓库数据库比较。只比较官方仓库（`core`、
`extra`、`multilib`、`community`、它们的 testing 变体以及
`gnome-unstable`/`kde-unstable`）；衍生或第三方仓库永远不会参与。

基线缓存在数据目录下，直到出现基线不认识的官方包名，或缓存超过 7 天时刷新。
本地首次出现索引提供离线回退和 7/30 天窗口的构建日期代理。关闭该过滤器会停止
这些下载和索引更新。

pacman 不能部分升级。更新操作使用一次完整的 `-Syu`；在只同步数据库而不升级时，
应用会先提示部分升级风险。

## APT 与 dpkg

适用于 Debian、Ubuntu、Linux Mint、Pop!_OS、Kali、Deepin、Devuan 等 dpkg 系统。

- 已安装包和状态：`dpkg-query`
- 安装原因：`apt-mark showmanual` / `showhold`
- 可用包和描述：`apt-cache dumpavail`
- 候选版本、suite 和来源：`apt list`
- 更新检查：`apt list --upgradable`
- 安装/卸载/重装/仅下载：
  `apt-get install` / `apt-get remove` / `--reinstall` / `--download-only`
- 升级选中包：`apt-get install --only-upgrade`
- 本地包：`apt-get install ./package.deb`
- 缓存降级：`apt-get install --allow-downgrades`
- 孤包：`apt-get -s autoremove --purge`
- 文件列表：`dpkg -L`，以及配置文件残留
- 缓存清理：`apt-get autoclean` / `apt-get clean`
- 历史：`/var/log/apt/history.log`

软件包 section 会作为组显示。来源是 APT suite，例如 `stable`、`noble-updates`
或 `trixie-security`。

**Hold 包。** `apt-mark hold` 会把 dpkg 状态变为 `hi`。这类包仍然已安装，会
继续显示在列表、快照和版本查询中，但会从可更新集合中移除，避免 UI 提供
apt-get 会拒绝的升级。

**非交互操作。** 特权 APT 调用使用
`sudo env LANG=C LC_ALL=C DEBIAN_FRONTEND=noninteractive
APT_LISTCHANGES_FRONTEND=none NEEDRESTART_MODE=a apt-get ...`。
sudo 默认的 `env_reset` 否则会清除非交互前端和代理变量。

APT 更新检查读取本地缓存的包列表。如果列表过旧，请先点击**同步数据库**
（`apt-get update`）。APT 只升级选中的包，不会升级整个系统。

## Flatpak

- 列表：`flatpak list --app --columns=...`
- 详情：`flatpak info`
- 安装/更新/卸载：`flatpak install -y`、`flatpak update -y`、
  `flatpak uninstall -y`
- 权限：每应用用户覆盖文件，以及 `flatpak override --show`、
  `flatpak permission-set`、`flatpak permission-remove`
- 未使用运行时：`flatpak uninstall --unused -y`

Flatpak 应用按应用 ID 识别。详情包括远程、分支、安装位置、运行时、SDK、
许可证、提交日期和沙箱权限。

## cargo

- 已安装二进制：cargo 安装元数据
- 更新检查：`cargo install-update --list`
- 安装/更新：`cargo install`
- 卸载：`cargo uninstall`

cargo 软件包按 crate 名称识别。

## mise、rustup 与 fvm

这些是可选的独立作用域，默认关闭：

- **mise** — 从 mise 读取工具版本；升级使用 `mise upgrade`。
- **rustup** — 工具链和目标；更新使用 `rustup update`。
- **fvm** — 由 fvm 管理的 Flutter 版本。

它们有自己的侧边栏入口和更新角标。

## AppImage

AppImage 不通过包管理器安装。QuickPackage 把文件复制到自己的存储、设置可执行
权限、提取图标并写入桌面入口。在快照中 AppImage 后端只记录元数据，文件绝不
复制进快照。

版本优先使用内嵌 `X-AppImage-Version`，其次 AppStream 发布元数据或内部
`VERSION` 文件，最后才回退文件名。桌面入口优先使用内嵌 desktop 文件名，
以保证 Wayland 窗口匹配；始终写入 `StartupWMClass`，迁移旧条目，且绝不覆盖
外来桌面文件。

## 隔离规则

- 主列表只包含当前系统后端。
- **全部包**和**未安装**只列出仓库包；**已安装**和**更新**包含已安装的 AUR 包；
  **AUR** 有独立的目录作用域。
- 每个独立后端有自己的查询、过滤、操作和更新角标。
- 依赖解析、文件列表和安装原因操作只对支持它们的后端运行。
- APT 软件包不会显示 pacman 专属操作，pacman 软件包也不会显示 APT 专属操作。
- 忽略更新、快照和软件历史使用带后端限定的身份。
