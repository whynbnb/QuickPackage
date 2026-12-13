# 配置参考

## 文件与目录

| 路径 | 内容 |
| --- | --- |
| `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackagerc`（默认 `~/.config/me.whynbnb.QuickPackage/quickpackagerc`） | 主 INI 配置 |
| `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackage-snapshots.json` | 已保存的软件包快照 |
| `$XDG_CONFIG_HOME/me.whynbnb.QuickPackage/quickpackage-snapshot-prefs.json` | 快照窗口偏好（是否复制图标） |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-catalog.json` | 软件历史目录 |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-tags.json` | 自定义标签与收藏 |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons/<snapshot-id>` | 可选快照图标 |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/appimages` | 已管理的 AppImage 及其清单 |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/aur-index/packages-v1.tsv` | 完整 AUR 元数据快照的紧凑缓存 |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-baseline/` | 缓存的 Arch Linux Archive 仓库基线 |
| `$XDG_DATA_HOME/me.whynbnb.QuickPackage/repo-package-first-seen.tsv` | 仓库包的本地首次出现时间 |
| `$XDG_DATA_HOME/applications` | 生成的 AppImage 桌面入口 |
| `$XDG_DATA_HOME/flatpak/overrides`（或 `$FLATPAK_USER_DIR/overrides`） | Flatpak 每应用用户覆盖层 |

`$XDG_CONFIG_HOME` 默认是 `~/.config`；`$XDG_DATA_HOME` 默认是 `~/.local/share`。

## `[General]`

| 键 | 默认值 | 含义 |
| --- | --- | --- |
| `Language` | `system` | `system`、`en` 或 `zh_CN` |
| `Theme` | `system` | `system`、`light` 或 `dark` |
| `CheckUpdatesOnStart` | `true` | 首次刷新后检查更新 |
| `ParallelUninstall` | `true` | 按后端并行执行卸载队列 |
| `ShowBuildAgeTag` | `true` | 在构建超过一年的 pacman/AUR 包上显示构建时间标签 |
| `ShowDesktopAppTag` | `true` | 根据已安装菜单入口派生**桌面应用**标签 |
| `ShowLanguageTags` | `true` | 根据包名前缀派生 Python/Haskell/Perl/Ruby 标签 |
| `RememberWindowSize` | `true` | 保存并恢复窗口宽高 |
| `EnableRepoNewFilter` | `true` | 提供仓库新增过滤器并允许下载其缓存 |
| `EnableFullAur` | `true` | 为 AUR 作用域加载完整 AUR 索引 |
| `WindowWidth` / `WindowHeight` | `0` / `0` | 上次保存的正常窗口大小；0 表示没有 |
| `SidebarWidth` | `208` | 侧边栏宽度（像素），限制在 150–360 |
| `CommandTimeout` | `30` | 本地查询和元数据超时（秒） |
| `DownloadTimeout` | `3600` | 下载、构建、安装和卸载超时（秒） |
| `NetworkRetries` | `2` | 更新检查和失败网络操作的重试次数 |
| `EnablePacman` | 自动检测 | 启用 pacman 系统后端 |
| `EnableAur` | 自动检测 | 启用系统后端中的 AUR 部分 |
| `EnableApt` | 自动检测 | 启用 APT 系统后端 |
| `EnableFlatpak` | `true` | 启用 Flatpak 后端 |
| `EnableCargo` | `true` | 启用 cargo 后端 |
| `EnableMise` | `false` | 启用 mise 后端 |
| `EnableRustup` | `false` | 启用 rustup 后端 |
| `EnableFvm` | `false` | 启用 fvm 后端 |
| `AurHelper` | 第一个已安装 | `paru` 或 `yay` |
| `IgnoredPackages` | 空 | 逗号分隔的 `Backend:name` |
| `SearchHistory` | 空 | 最近搜索记录 |
| `SortKey` / `SortDescending` | `name` / `false` | 列表排序字段和方向 |
| `NewsSource` | 跟随界面语言 | Arch news 使用 `official` 或 `zh` |
| `SplitRatioPercent` | `67` | 主从分栏比例，限制在 30–70 |
| `SidebarCollapsed` | `false` | 侧边栏折叠状态 |
| `LogPanelExpanded` / `LogDetails` / `LogPanelHeight` | `false` / `true` / `170` | 活动日志状态和高度 |

如果缺少 `EnablePacman` 或 `EnableApt`，QuickPackage 会启用当前系统实际存在的
包管理器。pacman 与 APT 是互斥替代关系，普通机器只启用其中一个。

忽略列表按后端保存，例如：

```ini
IgnoredPackages=Pacman:linux,Apt:linux-image-amd64,Flatpak:org.example.App
```

pacman 与 AUR 共用一个身份，因此 `Pacman:name` 也覆盖 AUR 结果。旧版裸名称会
自动迁移到 pacman/AUR 键。

## `[Proxy]`

| 键 | 含义 |
| --- | --- |
| `Mode` | `0` 无代理，`1` HTTP，`2` SOCKS5 |
| `Host` | 代理主机 |
| `Port` | 代理端口 |
| `EnablePacman`、`EnableAur`、`EnableApt`、`EnableFlatpak`、`EnableCargo`、`EnableMise`、`EnableRustup`、`EnableFvm` | 逐后端代理开关 |

代理环境变量会传给包管理工具。特权 APT 调用会通过 `sudo env` 重新应用环境，
避免 sudo 的 `env_reset` 丢弃代理或非交互前端设置。

## 软件包标签

自定义标签和收藏保存在
`$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-tags.json`。条目按带后端限定的
软件包身份保存，因此卸载后仍然存在，也不会在不同后端之间串名。收藏使用保留
标签值保存。

**桌面应用**、**Python**、**Haskell**、**Perl**、**Ruby** 标签在显示时派生，
不会写入该文件。桌面标签来自拥有可见且非终端 `.desktop` 入口的已安装包；
语言标签按包名前缀判断，语言运行时本身（例如 `python`、`perl`、`ruby`）
永远不会被标记。

## AUR 索引缓存

开启**加载完整 AUR 索引**后，AUR 作用域最多每 24 小时下载一次
`https://aur.archlinux.org/packages-meta-v1.json.gz`，并转换为紧凑的
`aur-index/packages-v1.tsv` 缓存。压缩包约 11 MB，缓存约 22 MB。下载失败时
回退到上一次缓存；从不打开 AUR 作用域时不会发起额外网络请求。

删除 `aur-index` 目录可强制下次进入 AUR 时重新下载。关闭该设置后只显示已安装
的 AUR 包。

## 新增软件包缓存

仓库新增过滤器会把当前同步目录与 60 天前的 Arch Linux Archive 仓库数据库进行
比较。基线保存在 `repo-baseline/` 中：一个状态文件，以及每个官方仓库一份带日期
的包名列表。只要没有出现新的官方包名，且缓存未超过 7 天，就会继续复用。
只比较 `core`、`extra`、`multilib`、它们的 testing 变体以及 `community`；
`endeavouros`、`chaotic-aur` 等衍生或第三方仓库会被排除。

`repo-package-first-seen.tsv` 记录 QuickPackage 在本地首次看到每个官方仓库包的
时间，用于离线回退和 7/30 天窗口的构建日期代理。

关闭**显示仓库新增软件包过滤**会同时停止归档下载和该本地索引的更新。删除这两个
缓存后，下次使用过滤器时会重新建立。

AUR 新增过滤器直接读取 AUR 索引中的 `FirstSubmitted`，不需要额外缓存。

## 快照

快照以 JSON 保存在配置文件旁边。每个条目记录后端、名称、版本、来源、描述、
大小、安装日期、架构、孤包状态；pacman/AUR/APT 还会记录安装原因。AppImage
条目只有元数据，绝不复制 AppImage 文件。

图标是可选的，仅保存在本地：
`$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons/<snapshot-id>`，不会进入 JSON
导出/导入。

快照窗口偏好文件只有一行 `saveIcons=true|false`。

## 软件历史

历史目录保存在 `$XDG_DATA_HOME/me.whynbnb.QuickPackage/package-catalog.json`，在后端成功
刷新后更新。查询失败不会把软件包标记为已移除。软件身份规则：

- Flatpak 使用应用 ID；
- pacman/AUR 共用一个家族；
- APT 使用 dpkg 包名；
- mise 使用工具名；
- AppImage 使用显示名称。

从未安装过的仓库包不会被加入。

## Flatpak 覆盖层

权限编辑器只写入每应用的用户覆盖文件，并保留未知组和键。系统覆盖通过
`flatpak override --system --show` 读取；全局用户覆盖来自相邻的 `global` 文件。
动态门户权限通过 `flatpak permission-set` / `flatpak permission-remove` 修改。

## AppImage

已管理文件位于 `$XDG_DATA_HOME/me.whynbnb.QuickPackage/appimages`，包含 `index.json` 清单
和提取的图标。生成的桌面入口位于 `$XDG_DATA_HOME/applications`。入口名称优先
使用内嵌 desktop 文件名；冲突时回退到 `quickpackage-<id>.desktop`，绝不覆盖
外来桌面文件。

## 窗口布局

窗口大小保存在 `WindowWidth` 和 `WindowHeight`。开启**记住窗口大小**时，退出
会保存尺寸，下次启动时恢复。如果保存的尺寸不再适合当前工作区，会放弃恢复并
使用默认的 1320×820。关闭该设置会清除已保存的值。

`SidebarWidth` 记住可调整的侧边栏宽度（150–360 px，折叠后为 60 px 图标栏）。
`SplitRatioPercent` 和 `LogPanelHeight` 记住主从分栏比例和活动日志高度。

## 重置

删除 `quickpackagerc` 可重置设置；删除快照 JSON 和
`$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons` 可重置快照；删除
`package-catalog.json` 可重置软件历史；删除 `package-tags.json` 可重置标签；
删除 `aur-index`、`repo-baseline` 和 `repo-package-first-seen.tsv` 可重置 AUR
与新增软件包缓存。操作前请先备份需要保留的数据。
