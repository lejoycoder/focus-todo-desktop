# Focus Todo Desktop

面向 Orca 用户的独立桌面待办抽屉。桌面端、Orca 插件与 Node CLI 共用本地待办库。M2 使用 .NET 10、Avalonia 11 和 CommunityToolkit.Mvvm，核心库保持无 UI 依赖。

## 构建与测试

准备 .NET 10 SDK、PowerShell 7 和可直接运行参考仓库 TypeScript 源码的 Node.js（本机验证使用 Node 24）。互操作测试需要只读的 [orca-focus-todo](https://github.com/lejoycoder/orca-focus-todo) 工作副本，默认入口为 `D:\Codes\githubProject\orca-focus-todo\bin\focus-todo.mjs`。其他位置请先设置 `$env:FOCUS_TODO_CLI` 为入口文件的绝对路径。

```powershell
dotnet build FocusTodo.sln
pwsh -NoProfile -File .\scripts\check.ps1
```

一键检查隔离数据目录、还原依赖、构建并运行全部测试。CLI 缺失时检查失败。定向验证可用 `dotnet test --filter NodeInteropTests`。每个文件测试都创建并清理自己的临时目录。

检查还会用真实桌面程序和 Avalonia Headless 渲染四张临时 PNG，并在退出时清理。Windows 上构建解决方案后，可单独运行下列命令保留截图。

```powershell
pwsh -NoProfile -File .\scripts\capture.ps1
```

脚本新建独占临时目录，写入多分类模拟库，运行 `--capture-dir`，退出后删除模拟库。截图留在 `$env:LOCALAPPDATA\Temp\focus-todo-m2-shots`，请勿提交到仓库。只使用已有隔离数据时，可直接运行以下命令。

```powershell
dotnet run --no-build --project src/FocusTodo.Desktop -- --data-dir $isolatedDir --no-tray --no-hotkey --capture-dir $outputDir
```

## 桌面启动

入口为 `dotnet run --project src/FocusTodo.Desktop --`。无参数会使用共享待办库并启动交互桌面，仅供用户正常使用。自动化验证始终传入独占数据目录和截图目录。

| 参数 | 行为 |
| --- | --- |
| `--data-dir <目录>` | 优先于环境变量，决定共享库和桌面设置的位置。 |
| `--window-mode drawer\|expanded\|wide` | 默认靠右侧边缘待命，已锁定时保持展开。另可指定直接展开或打开宽窗。 |
| `--theme dark\|light` | 设置启动主题。顶栏太阳或月亮按钮可切换并保存。 |
| `--no-tray` | 禁用托盘，关闭主窗口时退出进程。 |
| `--no-hotkey` | 跳过 Windows 全局热键注册。 |
| `--capture-dir <目录>` | 必须同时提供独立的 `--data-dir`。使用 Skia 离屏输出深色抽屉、深色宽窗、浅色抽屉和展开态，完成后退出。固定对照图覆盖启动形态与主题，禁用原生桌面集成。 |

### 常用操作

- 触碰右侧把手或按 `Ctrl+Alt+.` 展开。拖动抽屉左边缘调宽度。图钉保持展开，宽窗按钮切换为可自由移动的窗口。
- `Ctrl+Alt+Shift+.` 快速新建。编辑时用 `Ctrl+Enter` 保存，`Esc` 取消。开启托盘后，关闭主窗仍可从托盘唤回，右键菜单可退出。
- 点计数胶囊回到全部待办顶部。搜索栏可输入完整短编号。分类栏可用滚轮横向滚动，拖到分类移类，拖到另一张卡片切换手动排序。
- 分类栏右侧菜单管理当前分类和导入导出。选中“全部”时，分类级操作指向默认分类。JSON 备份覆盖所有分类，Markdown 仅导出当前分类。
- 纸飞机打开确认框，关联聊天时默认续发。M2 的 Orca 接口只提示尚未接入，不会实际发送消息或激活 Orca。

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
