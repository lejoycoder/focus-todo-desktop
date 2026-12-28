# Focus Todo Desktop

面向 Orca 用户的独立桌面待办应用。桌面端、Orca 插件与 Node CLI 共用本地待办库。基于 .NET 10、Avalonia 11、`Semi.Avalonia`、`Irihi.Ursa`、`Lucide.Avalonia` 和 `CommunityToolkit.Mvvm` 构建，核心库保持无 UI 依赖。

## 构建与测试

准备 .NET 10 SDK、PowerShell 7 和可直接运行参考仓库 TypeScript 源码的 Node.js（本机验证使用 Node 24）。互操作测试需要只读的 [orca-focus-todo](https://github.com/lejoycoder/orca-focus-todo) 工作副本，默认入口为 `D:\Codes\githubProject\orca-focus-todo\bin\focus-todo.mjs`。其他位置请先设置 `$env:FOCUS_TODO_CLI` 为入口文件的绝对路径。

```powershell
dotnet build FocusTodo.sln
pwsh -NoProfile -File .\scripts\check.ps1
```

一键检查隔离数据目录、还原依赖、构建并运行全部测试。CLI 缺失时检查失败。定向验证可用 `dotnet test --filter NodeInteropTests`。每个文件测试都创建并清理自己的临时目录。

检查还会用真实桌面程序和 Avalonia Headless 渲染十张临时 PNG，并在退出时清理。Windows 上构建解决方案后，可单独运行下列命令保留截图。

```powershell
pwsh -NoProfile -File .\scripts\capture.ps1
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
| `--capture-dir <目录>` | 必须同时提供独立的 `--data-dir`。使用 Skia 离屏输出深/浅色标准窗口、深/浅色右侧抽屉、展开长正文/子任务与已完成时间筛选、发送到 Orca、应用设置、绑定 Item 选择器、卡片 `...` 菜单及 `Needs you` 悬浮卡共 10 张对照图（对缺失场景的隔离库仅在内存态补充演示条目、绝不改写磁盘文件，结束前强校验全部 10 张契约图均已真实渲染且非空，缺图或场景失败直接返回非 0），完成后退出。 |

### 常用操作

- **默认标准桌面窗口（方案 A · 静墨清单）**：任务栏常驻、46px 单行一体化顶栏（品牌、侧栏收折、搜索框、筛选/排序、切右侧抽屉、深浅主题与窗口控制）、204px 左侧导航（「视图」含全部待办 / 需我决策 / 今天完成 / 已归档，「按 Bot 聚焦」直滤活跃 Bot，单分类收敛 / 多分类展示「我的分类」，底部单行 Orca 状态与设置）；居中 760px 无框细线清单，支持双击编辑、8px 位移阈值拖拽与抽屉一键互切。
- **安静快速录入与快捷键**：清单顶部常驻底细线快速录入行（支持选择默认绑定 Bot 并回车直接保存，右侧提供完整表单新建入口，切换视图/形态或失焦保留草稿）；`Ctrl+K` 聚焦搜索；`Ctrl+Alt+.` 切换显隐；`Ctrl+Alt+Shift+.` 快速聚焦录入行（若编辑弹窗已打开则保留草稿并重聚焦正文）；编辑弹窗支持 `Ctrl+Enter` 保存、`Esc` 取消。
- **系统托盘与关闭行为**：标准窗口点击关闭按钮默认最小化到托盘，可在「应用设置」中改为直接退出；托盘单击/双击或单实例二次启动均可可靠恢复主窗口，右键菜单支持打开主窗口、切换右侧抽屉、快速新建、深浅主题与退出。
- **拖拽与管理**：拖动待办到另一张卡片切换手动排序，拖到侧栏分类移类；移动、归档与删除均支持撤销 Toast。侧栏「我的分类」右侧 `...` 打开管理分类弹窗，支持重命名、删除及 JSON/Markdown 导入导出。
- **Orca 联动**：卡片三点菜单可绑定、换绑或解绑本机 Bot 事项与对话；点击事项条或对话回链直接打开 Orca，悬停事项条可查看完整问题与选项详情。点击纸飞机图标打开「发送到 Orca」确认框，已绑本机对话默认续发，远程 Bot 仅可新建。
- **应用设置**：侧栏左下角或抽屉顶栏进入「应用设置」，可配置默认启动形态、关闭窗口行为、默认主题、抽屉收起延迟、开机自启、提醒、事项完成自动勾选、自动归档天数（默认 14 天，0 关闭）及全局热键开关与注册状态。

## Windows 本地发布

```powershell
pwsh -NoProfile -File .\scripts\publish.ps1
# 或指定独立输出目录
pwsh -NoProfile -File .\scripts\publish.ps1 -OutputDir "$env:LOCALAPPDATA\FocusTodoPreview"
```

默认发布至 `$env:LOCALAPPDATA\FocusTodoDesktop`。保留整个 Release 目录并运行 `FocusTodo.Desktop.exe`，需要 .NET 10 运行时。建议在最终目录运行后再开启自启，移动目录后关闭并重新打开自启以更新路径。脚本仅发布文件，不启动应用或修改注册表。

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

**兼容边界**　C# 会透传各层未知字段。参考 Node CLI（`7b2c001`）写入时仅重建已知 v1 字段，无法保证外部写入后仍保留扩展。桌面偏好只保存在 `desktop-settings.json`。
