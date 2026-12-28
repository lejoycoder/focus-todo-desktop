# Focus Todo Desktop

独立的 .NET 10 + Avalonia 11 桌面待办应用与原生 CLI（`focus-todo.exe`）。`FocusTodo.Core` 与 `FocusTodo.Cli` 保持无 UI 依赖。

- 修改数据契约、CLI 契约、桌面设置或里程碑前，先看 [产品需求](docs/prd/focus-todo-desktop.md) 和 [术语表](GLOSSARY.md)。行为变化随代码更新文档。
- 先写公开接口的失败测试。所有文件测试用独占临时目录，CLI / Node 子进程必须显式设置 `ORCA_FOCUS_TODO_DIR` 或 `--data-dir`。禁止读写生产 `~/.orca/focus-todo/store.json`、禁止修改系统/用户 `PATH`、禁止改动参考仓库或刷新生产发布目录。
- 提交前在仓库根运行 `pwsh -NoProfile -File .\scripts\check.ps1`，确认构建、全部测试、10 图离屏检查与临时目录双入口发布冒烟全部通过。依赖与 CLI 路径见 [README](README.md)。
- GitHub 仓库 `lejoycoder/focus-todo-desktop` 用特性分支和 `gh pr create --base main`。列出自动化、实跑及未验证项。禁止直推主干或自行合并。
