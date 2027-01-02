# Focus Todo Desktop

面向 Orca 用户的独立桌面待办应用与原生命令行工具（`focus-todo.exe`）。桌面端、原生 CLI、Orca 插件与旧版 Node CLI 共用本地待办库。基于 .NET 10、Avalonia 11、`Semi.Avalonia`、内置精简 Lucide 矢量图标表（原样复用 `Lucide.Avalonia` 从官方 SVG 转换的 Avalonia 几何路径，共 47 个，完整上游声明见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)）和 `CommunityToolkit.Mvvm` 构建，核心库与 CLI 均保持无 UI 依赖。

## 安装与更新

Windows x64 用户请先安装 [微软 .NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)，再从 [GitHub Releases](https://github.com/lejoycoder/focus-todo-desktop/releases/latest) 下载并运行 `FocusTodoSetup.exe`。安装、升级和卸载都保留 `~/.orca/focus-todo/` 下的待办与个人设置。安装包尚未签名，可用 `Get-FileHash .\FocusTodoSetup.exe -Algorithm SHA256` 与同一发布页的 `SHA256SUMS.txt` 比对。校验可以发现下载损坏，发布者身份仍依赖 GitHub 仓库和发布权限的安全。

- 桌面端默认在常规启动 30 秒后静默检查正式版，此后每 10 分钟一次。可在「应用设置 → 更新」关闭并保存，也可从设置或托盘手动检查。隔离数据目录、预览和离屏截图不联网检查。
- 窗口可见时，底部提醒可查看说明、立即更新、稍后处理或跳过此版本。「稍后」只在本次运行生效，跳过记录可在设置中恢复。后台检查失败不打扰使用。
- 安装版下载时可取消。大小与 SHA-256 校验通过后，应用退出并静默覆盖安装，完成后自动重启。开发或便携运行时只能打开发布页下载。手动静默安装默认不会启动界面。

## 构建与测试

准备 .NET 10 SDK、PowerShell 7 和可直接运行参考仓库 TypeScript 源码的 Node.js（本机验证使用 Node 24）。互操作测试需要只读的 [orca-focus-todo](https://github.com/lejoycoder/orca-focus-todo) 工作副本，默认入口为 `D:\Codes\githubProject\orca-focus-todo\bin\focus-todo.mjs`。其他位置请先设置 `$env:FOCUS_TODO_CLI` 为入口文件的绝对路径。

```powershell
dotnet build FocusTodo.sln
pwsh -NoProfile -File .\scripts\check.ps1
```

一键检查隔离数据目录、还原依赖、构建并运行全部测试，执行 10 图离屏检查，并在独占临时目录运行一次双入口 Release 发布与发布态 `focus-todo.exe` 冒烟校验。参考 Node CLI 缺失时检查失败。定向验证可用 `dotnet test --filter "CliTests|CliProcessTests|NodeInteropTests"`。每个文件测试都创建并清理自己的临时目录。

检查还会用真实桌面程序和 Avalonia Headless 渲染十张临时 PNG，并在退出时清理。Windows 上构建解决方案后，可单独运行下列命令保留截图。

```powershell
pwsh -NoProfile -File .\scripts\capture.ps1
# 导出完成居中斜切动画关键帧（深/浅双主题、单条斜切撤销与设置开关，输出至 $env:LOCALAPPDATA\Temp\focus-todo-slice-keyframes）
pwsh -NoProfile -File .\scripts\capture.ps1 -SliceKeyframes
# 导出右侧抽屉轻快柔和滑出关键帧（深/浅双主题起滑、半展开与停稳，输出至 $env:LOCALAPPDATA\Temp\focus-todo-drawer-keyframes）
pwsh -NoProfile -File .\scripts\capture.ps1 -DrawerKeyframes
# 导出新增待办「方案 A · 柔和落墨」入场动效关键帧（深色入场中段、深色落位微光+超屏滚入视口、浅色分组模式入场，输出至 $env:LOCALAPPDATA\Temp\focus-todo-pr4-shots）
pwsh -NoProfile -File .\scripts\capture.ps1 -EnterKeyframes
```

脚本新建独占临时目录，写入多分类模拟库，运行 `--capture-dir`，退出后删除模拟库。截图留在 `$env:LOCALAPPDATA\Temp\focus-todo-desktop-variant-a-shots`，请勿提交到仓库。只使用已有隔离数据时，可直接运行以下命令。

```powershell
dotnet run --no-build --project src/FocusTodo.Desktop -- --data-dir $isolatedDir --no-tray --no-hotkey --disable-orca --capture-dir $outputDir
```

## 桌面启动

入口为 `dotnet run --project src/FocusTodo.Desktop --`。无参数会使用共享待办库并启动交互桌面，仅供用户正常使用。自动化验证始终传入独占数据目录和截图目录。

| 参数 | 行为 |
| --- | --- |
| `--data-dir <目录>` | 优先于环境变量，决定共享库和桌面设置的位置。 |
| `--window-mode desktop\|wide\|drawer\|expanded` | 省略时遵循 `desktop-settings.json` 中的默认启动形态（新装与旧版迁移后均为标准桌面窗口 `desktop`）。另可指定直接进入右侧抽屉或展开态。 |
| `--theme dark\|light` | 设置启动主题。侧栏底部或抽屉顶栏的太阳/月亮按钮可切换并保存。 |
| `--disable-orca` | 不启动 Orca CLI，不同步、发送或聚焦。离屏模式始终禁用联动。 |
| `--no-tray` | 禁用提醒和托盘，关闭主窗口时直接退出进程。 |
| `--no-hotkey` | 跳过 Windows 全局热键注册。 |
| `--capture-dir <目录>` | 必须同时提供独立的 `--data-dir`。使用 Skia 离屏输出深/浅色标准窗口、深/浅色右侧抽屉、展开长正文/子任务与已完成时间筛选、发送到 Orca、应用设置、绑定 Item 选择器、卡片 `...` 菜单及 `Needs you` 悬浮卡共 10 张对照图（对缺失场景的隔离库仅在内存态补充演示条目、绝不改写磁盘文件，结束前强校验全部 10 张契约图均已真实渲染且非空，缺图或场景失败直接返回非 0），完成后退出。配合 `--capture-slice-keyframes` 可额外导出 9 张确定性斜切动画与设置开关关键帧；配合 `--capture-drawer-keyframes` 可额外导出 6 张确定性右侧抽屉滑出关键帧（深/浅双主题起滑、半展开与停稳）；配合 `--capture-enter-keyframes` 可额外导出 3 张确定性新增待办柔和落墨入场与自动滚入视口关键帧。 |

### 常用操作

- **默认标准桌面窗口（方案 A · 静墨清单）**：任务栏常驻、46px 单行一体化顶栏（品牌、侧栏收折、搜索框、筛选/排序、切右侧抽屉、深浅主题与窗口控制）、204px 左侧导航（「视图」含全部待办 / 需我决策 / 今天完成 / 已归档，「按 Bot 聚焦」直滤活跃 Bot，单分类收敛 / 多分类展示「我的分类」，底部单行 Orca 状态与设置）；居中 760px 无框细线清单，支持双击复制完整原文（含 Markdown 子任务）、右键短按或三点菜单复制与编辑、8 DIP 位移阈值拖拽与抽屉一键互切。
- **安静快速录入与柔和落墨入场**：清单顶部常驻底细线快速录入行（支持选择默认绑定 Bot 并回车直接保存，右侧提供完整表单新建入口，切换视图/形态或失焦保留草稿）；交互式新建待办落地时默认播放「方案 A · 柔和落墨」入场动效（`280ms` 平滑展开与轻滑淡入 + `680ms` 钴蓝微光高亮渐隐，自动遵循系统减少动画偏好，分组模式下自动展开所属折叠分类，超屏自动滚入可视区且不抢占输入框焦点，立刻勾选或右键横划完成时自动还原满高度再执行斜切）；`Ctrl+K` 聚焦搜索；`Ctrl+Alt+.` 切换显隐；`Ctrl+Alt+Shift+.` 快速聚焦录入行（若编辑弹窗已打开则保留草稿并重聚焦正文）；编辑弹窗支持 `Ctrl+Enter` 保存、`Esc` 取消。
- **系统托盘与关闭行为**：标准窗口点击关闭按钮默认最小化到托盘，可在「应用设置」中改为直接退出；托盘单击/双击或单实例二次启动均可可靠恢复主窗口，右键菜单支持打开主窗口、切换右侧抽屉、快速新建、深浅主题、检查更新与退出。
- **拖拽、分类徽章与分组折叠**：多分类跨分类视图默认启用「按分类分组」（置顶「需我决策」并按分类顺序分节，支持点击分组头折叠/展开、一键切换平铺模式并将 `groupByCategory` 持久化至 `desktop-settings.json`）；平铺态与「需我决策」组内为全部含默认分类的待办展示无冲突 `6px` 轻描边图标徽章。同组内拖动待办到另一张卡片切换手动排序，分组态拖到另一分类分组头或异类卡片、或拖到侧栏分类均可直接移分类；移动、归档与删除均支持撤销 Toast。侧栏「我的分类」右侧 `...` 打开管理分类弹窗，支持重命名、删除及 JSON/Markdown 导入导出。
- **Orca 联动**：卡片三点菜单可绑定、换绑或解绑本机 Bot 事项与对话；点击事项条或对话回链直接打开 Orca，悬停事项条可查看完整问题与选项详情。点击纸飞机图标打开「发送到 Orca」确认框，已绑本机对话默认续发，远程 Bot 仅可新建。
- **完成与撤销**　勾选未完成项或在列表中按住右键划动可完成待办。右划一次只完成沿途首条达到阈值的待办，可在 5 秒内点击底部「撤销」。右键位移达到 8 DIP 后即使回到原点也不会打开菜单。
- **应用设置**：侧栏左下角或抽屉顶栏进入「应用设置」，可配置默认启动形态、关闭窗口行为、默认主题、抽屉收起延迟、开机自启、完成待办斜切动画与切割音效开关（默认均开启，动画自动遵循系统减少动画偏好）、提醒、事项完成自动勾选、自动归档天数（默认 14 天，0 关闭）及全局热键开关与注册状态。

## 原生命令行（`focus-todo.exe`）

`src/FocusTodo.Cli` 是极薄 .NET 10 Console 入口，仅引用 `FocusTodo.Core`（零 Avalonia / 零 Orca / 零第三方包依赖），与桌面端共用同一份 `FocusTodo.Core.dll` 与 `store.lock` 原子写回协议。数据目录优先级为 `--data-dir <目录>` > 环境变量 `ORCA_FOCUS_TODO_DIR` > `~/.orca/focus-todo`。

```powershell
$cli = Join-Path "$env:LOCALAPPDATA\FocusTodoDesktop" 'focus-todo.exe'
$isolatedDir = Join-Path $env:TEMP 'focus-todo-cli-demo'

# 查看顶层或子命令帮助（退出码 0，含 --bot 与 --data-dir，故意不含 --project）
& $cli --help
& $cli list --help

# 常用命令（全部 6 条大小写敏感子命令：categories / list / add / done / move / update，统一共享隔离目录）
& $cli categories --data-dir $isolatedDir --json
& $cli add "完成激光标定方案" --category default --priority high --due 2026-12-31 --bot 小星 --item CEO#42 --data-dir $isolatedDir --json
& $cli list --bot 小星 --open --data-dir $isolatedDir --json
& $cli move TODO-1 --category default --data-dir $isolatedDir
& $cli update TODO-1 --text "更新后待办" --due none --clear-tags --data-dir $isolatedDir
& $cli done TODO-1 --data-dir $isolatedDir
& $cli done TODO-1 --undo --data-dir $isolatedDir
```

- **契约与编码**：Windows 控制台统一无 BOM UTF-8 与 LF（`\n`）输出，JSON 不转义中文；所有写操作在 `store.lock` 内经 `StoreJson.Normalize` 规范化，默认分类磁盘省略 `list` 而 `--json` 输出始终包含 `"list": "default"`；`list` 严格保留存储原序（不置顶 `needs_you`）且 `--bot` 仅匹配 `todo.bot.name`（大小写不敏感，`none`/空串仅匹配 `todo.bot == null`）。错误统一退出码 `1`、`stdout` 为空、`stderr` 输出 `Error: <msg>\n` 或紧凑单行 `{"error":"<msg>"}\n`（含 `--json` 时）。
- **兼容过渡**：原生 `focus-todo.exe` 与旧版 Node CLI（`orca-focus-todo/bin/focus-todo.mjs`）可对同一隔离目录交替读写并保持完全互操作；原生 CLI 额外支持全层未知扩展字段无损透传、拒绝覆盖 `schemaVersion > 1`、`--data-dir` 参数及子命令 `--help`/`-h`（独立 `--` 之后仍严格按位置参数处理）。仓库暂不修改本机 `PATH`，请按发布目录路径直接调用。

## GitHub 发布流程

版本统一写在 [Directory.Build.props](Directory.Build.props)。面向 `main` 的 PR 在 Windows 上运行完整检查。发布工作流只接受与版本一致的现有正式标签（如 `v1.0.0`），手动触发时也须选择对应标签。通过检查和 Inno Setup 6 打包后，工作流只创建草稿，附上安装包、`SHA256SUMS.txt` 与 `latest.json`，由维护者审核后发布。草稿与预发布不会进入自动更新。

## Windows 本地发布

### 当前用户安装包

安装 Inno Setup 6（支持 `x64compatible` 的版本）后，在仓库根运行以下命令。

```powershell
pwsh -NoProfile -File .\scripts\build-installer.ps1
```

脚本在独占临时目录调用原有双入口发布，再从当前用户、Program Files (x86)、Program Files 或 PATH 查找 ISCC。可传 `-IsccPath` 指定编译器，传 `-OutputDir` 覆盖默认输出目录。默认生成 `artifacts/FocusTodoSetup.exe`，仅构建，不运行安装程序。

安装前需要 [微软 .NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)。安装程序默认写入 `%LOCALAPPDATA%\FocusTodoDesktop`，注册「Focus Todo」开始菜单快捷方式和卸载项。通过 Windows 搜索打开可唤醒同数据目录的现有实例。覆盖安装会通知默认数据目录的驻留实例保存并退出。旧版不支持或等待 8 秒仍未退出时，请从托盘选择「退出」后重试。卸载会清理自启项，并保留 `~/.orca/focus-todo/` 数据。

### 直接发布文件

```powershell
pwsh -NoProfile -File .\scripts\publish.ps1
# 或指定独立输出目录
pwsh -NoProfile -File .\scripts\publish.ps1 -OutputDir "$env:LOCALAPPDATA\FocusTodoPreview"
```

默认发布至 `$env:LOCALAPPDATA\FocusTodoDesktop`。脚本先对 `FocusTodo.sln` 执行一次 Release 构建，再将 `FocusTodo.Desktop.exe`（WinExe）与 `focus-todo.exe`（Console Exe）以 `win-x64` 框架依赖模式（`--no-self-contained -r win-x64`）发布至同一输出目录，共用唯一一份 `FocusTodo.Core.dll`，随目录附带 `THIRD-PARTY-NOTICES.txt`，并清理非 `win-x64` 跨平台原生运行库及历史已移除的 UI 依赖（总目录体积约 25–30 MB，CLI 增量不足 300 KB），需要 .NET 10 运行时。迁址后以默认数据目录常规启动，会更新已有的本程序自启路径并保留参数。显式指定 `--data-dir`、通过环境变量切换到其他数据目录或离屏运行时不读写自启项。脚本仅发布文件，**绝不修改系统/用户 `PATH`、注册表或启动应用**。

## 接入核心库

`StorePaths.Resolve(dataDir)` 优先用显式目录，其次用去除首尾空白后的 `ORCA_FOCUS_TODO_DIR`，最后回退到 `~/.orca/focus-todo`。测试始终传入临时路径。

```csharp
var repo = new FocusTodoStoreRepository(new StorePaths(tempDirectory));
var before = await repo.ReadAsync();
var todo = new Todo(Guid.NewGuid().ToString("N"), "整理会议记录",
    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
var saved = await repo.SaveAsync(before, before with { Todos = [.. before.Todos, todo] });
```

保留读取时的原始快照，使用新集合表达编辑，下一轮从保存返回的快照开始。仓库在共享锁内重读并按 ID 合并差异。缺文件只返回内存空库，损坏 JSON 或更高版本会中止保存。详见[文档索引](docs/index.md)。

**兼容边界**　C#（桌面端与原生 `focus-todo.exe`）会透传各层未知字段并拒绝覆盖 `schemaVersion > 1`。旧版参考 Node CLI（`7b2c001`）写入时仅重建已知 v1 字段，过渡期混用时跨端持久信息仍应限于 v1 契约。桌面偏好只保存在 `desktop-settings.json`。
