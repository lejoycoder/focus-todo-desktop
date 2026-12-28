param([string]$CaptureDir = (Join-Path $env:LOCALAPPDATA 'Temp\focus-todo-desktop-phase2-shots'))
$ErrorActionPreference = 'Stop'
$dir = [IO.Directory]::CreateTempSubdirectory('focus-phase2-demo-')
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $now = [DateTimeOffset]::Now.ToUnixTimeMilliseconds()
    $today = (Get-Date).ToString('yyyy-MM-dd')
    $tomorrow = (Get-Date).AddDays(1).ToString('yyyy-MM-dd')
    $store = @{
        schemaVersion = 1
        lists = @(
            @{ id = 'default'; title = '收件箱' }
            @{ id = 'dev'; title = '产品研发' }
            @{ id = 'team'; title = '团队协作' }
            @{ id = 'me'; title = '个人计划' }
        )
        todos = @(
            @{
                id = 'handoff'
                text = '敲定 Focus Todo 桌面版交互方案'
                createdAt = $now - 540000; list = 'dev'; priority = 'high'; due = $today
                bot = @{ name = '桌面端 Bot' }
                botChat = @{ botName = '桌面端 Bot'; chatId = 'design-408'; sentAt = $now; title = '桌面版交互设计' }
                botItem = @{
                    botName = '桌面端 Bot'; itemNumber = 408; status = 'needs_you'; chatId = 'design-408'
                    title = '确认 Focus Todo 桌面端交互方案'
                    summary = '默认打开标准窗口，保留右侧抽屉？'
                    detail = "首次启动时，是否默认打开标准桌面窗口，并在标题栏保留一键切换右侧抽屉的入口？`n`nA 默认标准窗口，保留抽屉入口（推荐）`nB 默认右侧抽屉，按需切换窗口`nC 首次启动时询问使用偏好"
                }
            }
            @{
                id = 'checklist'
                text = @"
整理 Windows 桌面端发版前检查清单
在独立环境里走一遍全新安装和覆盖升级，重点检查跨版本设置迁移。
- [x] 对照发布说明，核对版本号与依赖
- [ ] 测试全局热键冲突时的托盘入口
- [ ] 验证抽屉回收与图钉锁定
- [ ] 检查旧版分类与对话回链
将异常截图和复现步骤补到发布记录，交给发布 Bot 复核。
"@
                createdAt = $now - 3600000; list = 'dev'; priority = 'medium'; due = $tomorrow
            }
            @{
                id = 'signing'
                text = '跟进安装包签名与自动升级回归'
                createdAt = $now - 600000; list = 'team'; priority = 'medium'
                bot = @{ name = '发布 Bot' }
                botItem = @{
                    botName = '发布 Bot'; itemNumber = 412; status = 'in_progress'
                    title = 'Windows 安装包回归'
                    summary = '正在验证签名和增量升级'
                    detail = '在干净的 Windows 环境中安装并检查升级后的设置保留情况。'
                }
            }
            @{
                id = 'retro'
                text = '同步本周迭代复盘的行动项'
                createdAt = $now - 10000; list = 'team'
                bot = @{ name = '协作 Bot' }
                botChat = @{ botName = '协作 Bot'; chatId = 'retro-week'; sentAt = $now; title = '本周迭代复盘' }
            }
            @{
                id = 'demo'
                text = '预约周五的产品体验会'
                createdAt = $now; list = 'me'
            }
            @{
                id = 'done1'
                text = '更新本地调试环境说明'
                done = $true; doneAt = $now - 120000; createdAt = $now - 200000
            }
            @{
                id = 'done2'
                text = '确认快速新建热键的冲突提示'
                done = $true; doneAt = $now - 90000; createdAt = $now - 190000; list = 'dev'
            }
            @{
                id = 'arch1'
                text = '导出上月发布记录'
                done = $true; doneAt = $now - 900000000; archivedAt = $now - 100000; createdAt = $now - 950000000
            }
        )
    }
    $store | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $dir.FullName 'store.json') -Encoding utf8
    dotnet run --no-build --project src/FocusTodo.Desktop -- --capture-dir $CaptureDir --data-dir $dir.FullName --no-tray --no-hotkey --disable-orca
    if ($LASTEXITCODE -ne 0) { throw "Capture failed ($LASTEXITCODE)." }
    Get-ChildItem -LiteralPath $CaptureDir -Filter '*.png' | Sort-Object Name | ForEach-Object FullName
}
finally {
    Pop-Location
    $dir.Delete($true)
}
