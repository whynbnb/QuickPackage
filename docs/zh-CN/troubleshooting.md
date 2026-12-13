# 故障排查

## 先看诊断

从 **帮助 → 后端诊断** 打开。它会列出所有已启用后端需要的工具、是否必需以及
是否找到。缺少必需工具时工具栏也会显示警告图标。

常见要求：

- Arch：`pacman`、`sudo`；`checkupdates` 和 `paccache` 可选。
- Debian/Ubuntu：`apt-get`、`apt`、`dpkg`、`dpkg-query`、`apt-cache`、`apt-mark`、
  `sudo`。
- Flatpak：`flatpak`。
- cargo：`cargo` 和 `cargo-install-update`。

## 选错了系统后端

QuickPackage 根据发行版家族和真实包管理器数据库选择系统后端。如果显示错误：

1. 打开设置，检查 `EnablePacman`、`EnableAur`、`EnableApt`。
2. 确保只启用了预期的系统包管理器。
3. 确认工具存在：`command -v pacman`、`command -v apt-get`、
   `dpkg-query --version`。

Debian/Ubuntu 仓库里有一个二进制也叫 `pacman` 的游戏。QuickPackage 要求
`/etc/pacman.conf` 和 `/var/lib/pacman` 同时存在，因此游戏不会误选 pacman 后端。

只提供 `apt-get` 而没有 dpkg 的 apt-rpm 系统不受支持，诊断会提示缺失 dpkg 工具。

## AUR 作用域为空或不完整

完整 AUR 目录是可选项，会在首次进入 AUR 作用域时延迟加载。

1. 检查设置中的**加载完整 AUR 索引**。关闭时，AUR 作用域会有意只显示已安装的
   AUR 包。
2. 首次访问会下载官方元数据快照（约 11 MB，缓存 24 小时）并转换为本地缓存；
   慢网络下可能需要几秒钟。
3. 下载失败时活动日志会显示失败的 URL；有旧缓存时会继续使用。
4. 删除 `$XDG_DATA_HOME/me.whynbnb.QuickPackage/aur-index` 可强制重新下载。
5. AUR 新增过滤器只在索引加载后显示，离开 AUR 作用域时会重置。

## 新增软件包过滤器为空或结果不对

在 pacman 系统上，**新增软件包**会把当前同步目录与 60 天前的 Arch Linux
Archive 仓库数据库比较。

- 只考虑 Arch 官方仓库。`endeavouros`、`chaotic-aur` 等衍生或第三方仓库中的包
  永远不会匹配。
- 首次使用会下载历史索引并缓存。网络较慢或被屏蔽时，下载完成前列表会保持为空。
- 出现之前未知的官方包名或超过 7 天后，缓存会刷新。
- 删除 `$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-baseline` 和
  `repo-package-first-seen.tsv` 可重置过滤器。
- 关闭**显示仓库新增软件包过滤**会停止下载和本地索引更新。
- 该过滤器只在**全部包**和**未安装**中提供；切换到已安装或更新作用域时会重置。

## sudo 密码或权限问题

- 没有缓存的 sudo 凭据时，QuickPackage 会在应用内询问密码。
- 密码错误时提示会保持打开，可以重试。
- paru/yay 的 sudo 调用会使用应用内 askpass 助手。
- 如果操作仍然失败，在终端确认 `sudo -v` 正常，且当前用户有权通过 sudo
  运行包管理器。
- 系统没有 sudo 时，请安装 sudo，或使用具备所需权限的用户运行应用。

## APT 更新不显示

1. 点击**同步数据库**执行 `apt-get update`；APT 更新检查读取本地缓存的包列表。
2. 用 `apt-mark showhold` 检查软件包是否被 hold。被 hold 的包仍然已安装，
   但会有意不显示为可更新。
3. 检查是否在 QuickPackage 中忽略了更新；忽略的包会显示 Ignored 角标。
   使用**取消忽略更新**恢复。
4. 检查来源过滤和“仅更新”过滤是否把它们隐藏了。

APT 升级只对选中的包执行 `apt-get install --only-upgrade`，不会升级整个系统。

## 缺少 `checkupdates`

它不是必需的。没有 pacman-contrib 时，更新检查会回退到 `pacman -Qu`。
如果需要它临时同步数据库的行为，请安装 `pacman-contrib`。

如果 `pacman -Qu` 结果为空或过旧，先点击**同步数据库**，再检查更新。同步数据库
后应执行完整的 `pacman -Syu`，避免部分升级。

## 缓存清理没有释放空间

打开**系统维护 → 缓存清理**。该标签页显示系统缓存大小；安装了 `paru` 或 `yay`
时还显示 AUR 助手缓存。

- **清理未安装包**删除已不再安装的缓存包。
- **保留最新版本**在有 `paccache` 时使用它。
- **全部清理**清空包缓存，包括 AUR 助手的克隆目录和构建包。
- Flatpak 运行时清理是独立动作：使用**软件包 → Flatpak 清理**。
- 包管理器或助手可能持有锁；先结束正在运行的事务再重试。

## 窗口大小或侧边栏宽度没有恢复

窗口大小记忆是一个设置项（**记住窗口大小**，默认开启）。

- 保存的尺寸不再适合当前工作区时会放弃恢复，改用默认的 1320×820。更换显示器
  或缩放比例后出现这种情况是正常的。
- 关闭该设置会清除已保存的尺寸。
- 从 `quickpackagerc` 删除 `WindowWidth`、`WindowHeight` 或 `SidebarWidth`
  可重置几何信息。
- 侧边栏宽度限制在 150–360 px，窗口很窄时会自动收紧。

## 标签缺失或不符合预期

- **桌面应用**来自已安装包的 `.desktop` 入口，不会应用到未安装包。
- 语言标签只覆盖 `python-`、`haskell-`、`perl-`、`ruby-` 包名前缀。它们标识
  语言包，而不是应用是用哪种语言编写的；语言运行时本身不标记。
- 构建时间警告只用于构建超过一年的 pacman/AUR 包。
- 自定义标签和收藏保存在 `package-tags.json`，卸载后仍然保留。删除该文件可
  重置它们。

## 镜像状态隐藏或为空

镜像状态会把 pacman mirrorlist 与 Arch 官方镜像状态源匹配。可从
**帮助 → 镜像状态** 和维护页面打开。

- APT 系统上 Arch news 和镜像状态都会隐藏。
- Manjaro、CachyOS 等使用自己镜像集的衍生版，如果 mirrorlist 不包含 Arch
  镜像，该入口会隐藏。
- 如果入口可见但为空，确认 `/etc/pacman.d/mirrorlist` 中有 `Server =` 行，
  且网络/代理可以访问 `archlinux.org`。

## 没有 Arch news

Arch news 和镜像状态是 Arch 专属入口，在 APT 系统上隐藏。在 pacman 系统上，
检查来源选择器（官方英文或 Arch Linux CN 中文）以及代理设置。它们位于
**帮助**菜单和维护页面中。

## 超时和网络失败

- `CommandTimeout` 控制本地查询和元数据。
- `DownloadTimeout` 控制下载、构建、安装和卸载。
- `NetworkRetries` 控制更新检查和失败网络操作的重试。
- 慢网络下可以在设置中增大超时后重试。
- 活动日志会显示完整命令和输出，可从中查找失败的 URL 或镜像。

## 代理问题

- 在设置中填写代理模式、主机和端口。
- 为需要使用代理的后端分别启用。
- 代理测试按钮只是简单 HTTPS 请求；测试主机被屏蔽不代表软件源被屏蔽。
- APT 操作会通过 `sudo env` 重新应用代理变量；如果系统 sudo 策略禁止修改环境，
  需要在 APT 自身配置代理。
- sudo 清除变量时，pacman 和 AUR 助手可能需要在 `/etc/pacman.conf` 或助手
  自己的设置中配置代理。

## 卸载很慢

卸载会按后端并行排队，同一队列内串行执行以尊重包管理器锁。每个 APT 卸载都是
一次独立的 apt-get 调用，因此包很多时会比一次性批量卸载慢。

在设置中关闭**并行卸载**可改为严格串行。卸载只刷新受影响的后端，不执行更新检查。

## Wayland 或窗口/图标问题

- 可用时使用 Wayland，否则回退 X11/XWayland。
- AppImage 桌面入口始终写入 `StartupWMClass`；如果旧入口在迁移前被固定到任务栏，
  取消固定后重新固定即可。
- 如果窗口没有任务栏图标，确认从 `data/` 安装的桌面入口位于
  `$XDG_DATA_HOME/applications`，并刷新了图标缓存。

## 日志位置

- 应用活动：应用内活动日志。
- pacman 事务：`/var/log/pacman.log`。
- APT 事务：`/var/log/apt/history.log`。
- 配置：`$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackagerc`。
- 数据、标签和缓存：见[配置参考](configuration.md)。

## 重置损坏的配置

先备份，再删除对应文件：

- 设置：`quickpackagerc`；
- 快照：`quickpackage-snapshots.json`；
- 快照偏好：`quickpackage-snapshot-prefs.json`；
- 软件历史：`$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-catalog.json`；
- 标签与收藏：`$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-tags.json`；
- AUR 缓存：`$XDG_DATA_HOME/me.whynbnb.QuickPackage/aur-index`；
- 新增软件包缓存：`$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-baseline`
  和 `repo-package-first-seen.tsv`。
