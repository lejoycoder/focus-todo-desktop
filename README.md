# Focus Todo Desktop

面向 Orca 用户的独立桌面待办抽屉。桌面端、Orca 插件与 Node CLI 共用本地待办库。M1 提供 .NET 10 核心库和 xUnit 测试，Avalonia 11 界面从 M2 开始交付。

## 构建与测试

准备 .NET 10 SDK、PowerShell 7 和可直接运行参考仓库 TypeScript 源码的 Node.js（本机验证使用 Node 24）。互操作测试需要只读的 [orca-focus-todo](https://github.com/lejoycoder/orca-focus-todo) 工作副本，默认入口为 `D:\Codes\githubProject\orca-focus-todo\bin\focus-todo.mjs`。其他位置请先设置 `$env:FOCUS_TODO_CLI` 为入口文件的绝对路径。

```powershell
dotnet build FocusTodo.sln
pwsh -NoProfile -File .\scripts\check.ps1
```

一键检查隔离数据目录、还原依赖、构建并运行全部测试。CLI 缺失时检查失败。定向验证可用 `dotnet test --filter NodeInteropTests`。每个文件测试都创建并清理自己的临时目录。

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
