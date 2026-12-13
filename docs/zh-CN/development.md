# 开发与验证

## 项目结构

```text
QuickPackage.slnx              解决方案
src/QuickPackage/              Avalonia 应用
src/QuickPackage/Core/         包管理器、模型、存储和服务
src/QuickPackage/ViewModels/   MVVM 视图模型
src/QuickPackage/Views/        AXAML 窗口和视图
src/QuickPackage/Assets/       嵌入的应用资源
data/                          桌面入口、AppStream 元数据和图标
docs/en, docs/zh-CN            双语详细文档
packaging/                     发布通道和打包脚本
```

应用目标为 .NET 10、C# 14 和 Avalonia 12。软件包操作由 `PackageManager`
协调；APT 侧查询和辅助方法位于 `PackageManager.Apt.cs`，发行版信息位于
`SystemInfo`。

值得了解的功能组件：

- `Core/AurIndexStore.cs` 下载、流式解析并缓存完整 AUR 元数据快照为紧凑 TSV。
- `Core/RepoBaseline.cs` 和 `Core/RepoPackageIndex.cs` 实现官方仓库新增过滤器
  及其离线回退。
- `Core/PackageTags.cs`、`Core/PackageLanguages.cs` 和
  `Core/DesktopAppIndex.cs` 提供自定义标签、语言前缀和派生桌面应用标签。
- `ViewModels/MainWindowViewModel.Maintenance.cs`、`SoftwareHistoryView` 和
  `SnapshotsView` 支撑内嵌的维护、历史和快照页面。
- `ViewModels/BulkObservableCollection.cs` 一次性替换软件包列表，避免 10 万+
  AUR 行逐项触发变更通知。

## 构建与发布

```bash
dotnet build QuickPackage.slnx -c Release
dotnet run --project src/QuickPackage/QuickPackage.csproj

dotnet publish src/QuickPackage/QuickPackage.csproj \
  -c Release -r linux-x64 --self-contained false
```

发布输出：

```text
src/QuickPackage/bin/Release/net10.0/linux-x64/publish/
```

## 发布打包

正式发布使用 Native AOT，并由 `packaging/` 脚本生成 tarball、`.deb`、Arch
`.pkg.tar.zst` 和 AppImage：

```bash
./packaging/build.sh                 # 当前架构：AOT + 全部包格式
./packaging/build.sh --formats tar   # 只生成便携 tarball
```

- AOT 是主发布通道；deb 和 pacman 包都从 AOT 产物打包。
- x64 可在本机构建；**arm64 AOT 不能交叉编译**，必须使用 arm64 CI 或机器。
- 发布 deb 应在 Ubuntu 22.04 上构建，以较旧的 glibc 为基线。
- `aot-static` 仍为实验通道，默认不发布；AppImage 是推荐的单文件方案。
- AUR 暂不发布；`packaging/arch/PKGBUILD.in` 仅为模板。
- 发布工作流只对 `v1.0` 及之后的 tag 生效（`v[1-9]*.*`），`v0.*` 会被忽略。

完整说明见 [packaging/README.md](../../packaging/README.md)。

## 本地化规则

- UI 源语言是英文。新增用户可见字符串时使用英文原文作为键。
- 每个新字符串都必须加入 `Core/TranslationsZh.cs`，中文界面不能静默回退英文。
- 后端名称通过 `BackendInfo.NameKey` 和 `Loc.T` 本地化。
- 视图中不得硬编码用户可见的后端名称。
- 切换语言必须立即更新标签；不要把翻译结果缓存在不会刷新的字段中。

## 后端规则

- 主软件包作用域只属于当前系统包管理器。
- 独立后端不得与系统列表或其他后端混合。
- 后端专属操作不能出现在无关后端上。APT 包不显示 pacman 专属操作，
  pacman 包也不显示 APT 专属操作。
- 忽略更新、快照和软件历史的身份都必须带后端限定。
- 卸载只刷新受影响的后端，不执行网络更新检查。
- 不要假定精确的发行版名称。Arch 和 Debian 都有大量衍生版；判断真实包管理器
  时应检查包管理器数据库。

## 提交约定

- 仅在明确要求时提交。
- 使用小写英文 `feat:` 或 `fix:` 提交信息。
- 永远不要推送。
- 提交后保持工作区干净。

## 手动验证：快照

1. 打开**快照**并启用**随快照保存图标**创建快照；确认列表显示图标数量，
   且 `$XDG_DATA_HOME/me.whynbnb.QuickPackage/snapshot-icons/<id>` 中有 PNG/JPEG 文件。
2. 选择快照打开**详情**；按后端、安装原因和名称过滤，检查来源、版本、大小、
   安装日期、架构和描述。
3. 打开**比较**；快照与上一个配对，摘要显示新增、移除、更新数量。切换状态
   chip，确认只显示对应类别。
4. 安装或升级软件包后再创建第二个快照，确认它直接与上一个快照比较。
5. 安装或读取一个 AppImage，创建快照，确认它出现在 **AppImage** 后端并可像
   其他后端一样过滤。安装更新版本后确认比较显示为已更新；快照只保存元数据和
   可选图标，绝不保存 AppImage 文件。
6. 导出快照为 JSON 再导入；导入的快照保留软件包和 AppImage 数据，但不包含
   本地图标文件。

## 手动验证：AppImage 桌面入口

QuickPackage 使用 AppImage 内嵌的 `.desktop` 文件名生成桌面入口（例如
`me.whynbnb.SourceFork.desktop`），以便 KDE 将 Wayland 窗口与启动器匹配。
始终写入 `StartupWMClass`；内嵌入口没有时，使用内嵌 desktop 文件名作为回退。
如果名称已被其他应用占用，则回退到 `quickpackage-<id>.desktop`；不属于
QuickPackage 的桌面文件绝不会被覆盖。

重新安装会把旧的 `quickpackage-<id>.desktop` 迁移到新名称并删除旧文件。由于
启动器文件名会变化，旧安装固定的任务栏条目可能需要取消固定后重新固定。

1. 安装 `sourcefork-1.2-linux-x64-aot.AppImage`，确认存在
   `~/.local/share/applications/me.whynbnb.SourceFork.desktop`。
2. 即使内嵌 desktop 没有 `StartupWMClass`，确认生成文件包含
   `StartupWMClass=me.whynbnb.SourceFork`。
3. 安装一个内嵌 desktop 带有 `StartupWMClass=custom.Class` 的 AppImage，
   确认生成的入口保持该值不变。
4. 在 KDE Wayland 下从应用菜单启动 SourceFork，确认任务栏只显示一个 SourceFork
   图标，而不是通用 Wayland 占位图标。
5. 创建一个外来的 `~/.local/share/applications/com.example.Conflict.desktop`，
   安装内嵌 desktop 为 `com.example.Conflict.desktop` 的 AppImage，确认
   QuickPackage 写入 `quickpackage-<id>.desktop`，且外来文件保持不变。再用带有
   `X-QuickPackage-AppImage=true` 但 `X-QuickPackage-AppImage-Id` 不同的文件
   重复测试，也必须回退。
6. 重新安装同一个 AppImage，确认新入口写入后旧的
   `quickpackage-<id>.desktop` 被删除。
7. 删除 AppImage，确认记录的桌面入口被删除并刷新菜单缓存。
8. 检查内嵌 desktop 文件名包含空格或其他不安全字符的 AppImage，确认生成文件
   使用清理后的 basename（或 `quickpackage-<id>.desktop`），且仍包含
   `StartupWMClass`。

## 手动验证：AUR 与新增软件包过滤

1. 开启**加载完整 AUR 索引**，打开 **AUR** 作用域，确认首次访问会下载快照，
   并列出完整目录。24 小时内再次进入，确认使用本地缓存而不重新下载。
2. 确认 AUR 行显示投票数/热度，适用时显示过期标签；详情页显示投票数、热度、
   维护者、提交时间和最后更新时间。
3. 确认 AUR 作用域默认按热度降序；离开后恢复之前的仓库排序。
4. 应用 AUR 7/30/60 天首次提交过滤，并与缓存 TSV 的行数比较。
5. 在 pacman 系统上打开**全部包 → 新增软件包**，确认首次使用会下载历史基线；
   确认衍生仓库中的包永远不会出现。
6. 关闭**显示仓库新增软件包过滤**并重启，确认过滤器隐藏且不会尝试下载基线。
7. 关闭**加载完整 AUR 索引**，确认 AUR 作用域回退为已安装的 AUR 包，并且不
   下载快照。

## 手动验证：标签与布局记忆

1. 给已安装包添加自定义标签和收藏，然后卸载它。确认标签仍出现在软件历史、
   标签过滤器和 `package-tags.json` 中。
2. 在设置中分别开关**标记桌面应用**、**标记语言包**和
   **为构建超过 1 年的软件包显示标签**，确认标签无需重启即可消失和恢复。
3. 确认 `python-*` 包获得 Python 标签，而 `python` 运行时不会；`yt-dlp`
   不会获得猜测的语言标签。
4. 调整窗口、侧边栏和活动日志大小，重启后确认三者都恢复。
5. 关闭**记住窗口大小**并重启，确认使用默认 1320×820；随后恢复设置。
6. 把保存的窗口尺寸移到当前工作区之外（或断开显示器），确认应用回退到默认
   大小而不是打开在屏幕之外。

## 手动验证：APT 与 pacman

- 在 Debian/Ubuntu 测试机上加载软件包、检查更新、安装软件包、查看文件和安装
  原因，然后卸载。
- 测试 hold 包：`apt-mark hold pkg`；软件包必须仍显示为已安装，但不再出现在
  可更新列表。`apt-mark unhold pkg` 后恢复。
- 在 APT 上测试本地 `.deb`，在 pacman 上测试 `.pkg.tar.zst`。
- 在没有 `checkupdates` 的 Arch 衍生版上确认更新检查仍通过 `pacman -Qu` 工作。
- 检查 APT 包上不出现 pacman 专属操作，反之亦然。
