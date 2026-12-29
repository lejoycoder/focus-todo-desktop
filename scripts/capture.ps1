param(
    [string]$CaptureDir = '',
    [switch]$Showcase,
    [switch]$SliceKeyframes,
    [switch]$DrawerKeyframes,
    [switch]$EnterKeyframes
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($CaptureDir)) {
    $CaptureDir = if ($EnterKeyframes) {
        Join-Path $env:LOCALAPPDATA 'Temp\focus-todo-pr4-shots'
    } elseif ($DrawerKeyframes) {
        Join-Path $env:LOCALAPPDATA 'Temp\focus-todo-drawer-keyframes'
    } elseif ($SliceKeyframes) {
        Join-Path $env:LOCALAPPDATA 'Temp\focus-todo-slice-keyframes'
    } else {
        Join-Path $env:LOCALAPPDATA 'Temp\focus-todo-desktop-variant-a-shots'
    }
}
$dir = [IO.Directory]::CreateTempSubdirectory('focus-variant-a-demo-')
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $now = [DateTimeOffset]::Now.ToUnixTimeMilliseconds()
    $today = (Get-Date).ToString('yyyy-MM-dd')
    $tomorrow = (Get-Date).AddDays(1).ToString('yyyy-MM-dd')
    $threeDaysAgo = $now - 3 * 86400000
    $twentyDaysAgo = $now - 20 * 86400000
    $store = @{
        schemaVersion = 1
        lists = @(
            @{ id = 'default'; title = '收件箱' }
            @{ id = 'dev'; title = '产品研发' }
            @{ id = 'team'; title = '团队协作' }
        )
        todos = @(
            @{
                id = 'handoff'
                text = "拍板 Focus Todo 桌面版 UI 细节精修方向`n对比三套结构原型，确认主窗口排版、卡片边界、深浅色质感与抽屉切换手感，定稿后直接落入 Avalonia XAML 样式。"
                createdAt = $now - 540000; list = 'dev'; priority = 'high'; due = $today
                bot = @{ name = 'Shirley' }
                botChat = @{ botName = 'Shirley'; chatId = 'design-408'; sentAt = $now; title = 'Focus Todo 桌面版 UI 重构' }
                botItem = @{
                    botName = 'Shirley'; itemNumber = 408; status = 'needs_you'; chatId = 'design-408'
                    title = '确认 Focus Todo 桌面端精修方向'
                    summary = '三套 UI 原型（静墨清单 / 双栏工作台 / 态势分流）你更倾向哪一套作为最终骨架？'
                    detail = "三套 UI 原型（静墨清单 / 双栏工作台 / 态势分流）你更倾向哪一套作为最终骨架，还是想混搭其中几块细节？`n`nA 采用方案 A（静墨清单 · 无框细线阅读流）（推荐）`nB 采用方案 B（双栏工作台 · 极窄图标栏 + 右侧直编）`nC 采用方案 C（态势分流 · 去侧边栏 + 需决策置顶）"
                }
            }
            @{
                id = 'urgent-test'
                text = "补充完善鞋面打粗测试集方案`n覆盖不同尺码与边缘反光异常工况，补齐离线回归基准数据，发给小星跑一轮全量验证。"
                createdAt = $now - 480000; list = 'dev'; priority = 'urgent'; due = $today
                bot = @{ name = '小星' }
            }
            @{
                id = 'checklist'
                text = @"
激光标定界面与整体风格对齐模板管理页
把视觉密度和交互手势统一收口，减少现场调机误操作：
- [x] 标题字号与卡片外间距对齐模板管理页
- [x] 允许用户戳点直接落在 Z=0 位置
- [ ] 按住 Alt 时的十字光标改为高对比不透明色
- [ ] 移除图片编辑区多余的「草稿/已应用」角标
"@
                createdAt = $now - 3600000; list = 'dev'; priority = 'medium'; due = $tomorrow
                bot = @{ name = '小星' }
                botChat = @{ botName = '小星'; chatId = 'laser-304'; sentAt = $now; title = '激光标定交互优化' }
                botItem = @{
                    botName = '小星'; itemNumber = 304; status = 'in_progress'; chatId = 'laser-304'
                    title = '激光标定交互对齐'
                    summary = '正在核对 Alt 戳点高对比十字光标渲染与 Z=0 边界用例'
                    detail = '核对激光标定窗口的高对比光标渲染和边界测试用例。'
                }
            }
            @{
                id = 'retro'
                text = "评估审查者质检反馈并收口鞋面机运动准入入口`n把任何动轴前的急停锁存与控制权检查收口到单一运动准入入口，用结构消除竞态。"
                createdAt = $now - 10000; list = 'team'; priority = 'high'; color = 'aqua'
                bot = @{ name = 'Turtle' }
                botChat = @{ botName = 'Turtle'; chatId = 'retro-week'; sentAt = $now; title = '鞋面机运动准入架构收口讨论' }
            }
            @{
                id = 'ceo-note'
                text = "讨论长文本输出优先使用 Orca 内嵌可视化展示`n对比长段文字回复与结构化图表/原型卡在日常评审时的阅读效率。"
                createdAt = $now - 5000; list = 'team'; priority = 'low'
                bot = @{ name = 'CEO' }
            }
            @{
                id = 'demo'
                text = '沟通优化伺服控制器独立调试安装包方案'
                createdAt = $now
            }
            @{
                id = 'done1'
                text = '修复打开对话触发 Orca 新窗口的问题（统一同窗切页）'
                done = $true; doneAt = $now - 120000; createdAt = $now - 200000
                bot = @{ name = 'Shirley' }
            }
            @{
                id = 'done2'
                text = '鞋面片材模板 Alt 戳点绘制与打标区边界显示'
                done = $true; doneAt = $now - 90000; createdAt = $now - 190000; list = 'dev'
                bot = @{ name = 'Turtle' }
            }
            @{
                id = 'done3'
                text = '优化项目中 ADR 写入门槛，避免轻量决策污染上下文'
                done = $true; doneAt = $threeDaysAgo; createdAt = $threeDaysAgo - 100000; list = 'team'
                bot = @{ name = 'CEO' }
            }
            @{
                id = 'done4'
                text = '整理历史发版清单备份'
                done = $true; doneAt = $twentyDaysAgo; createdAt = $twentyDaysAgo - 100000
            }
            @{
                id = 'arch1'
                text = '卸载旧版 Orca Focus Todo 插件并保留共享 store.json'
                done = $true; doneAt = $now - 900000000; archivedAt = $now - 100000; createdAt = $now - 950000000
                bot = @{ name = 'Shirley' }
            }
        )
    }
    $store | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $dir.FullName 'store.json') -Encoding utf8
    $runArgs = @('run', '--no-build', '--project', 'src/FocusTodo.Desktop', '--',
        '--capture-dir', $CaptureDir, '--data-dir', $dir.FullName, '--no-tray', '--no-hotkey', '--disable-orca')
    if ($EnterKeyframes) { $runArgs += '--capture-enter-keyframes' }
    elseif ($DrawerKeyframes) { $runArgs += '--capture-drawer-keyframes' }
    elseif ($SliceKeyframes) { $runArgs += '--capture-slice-keyframes' }
    elseif ($Showcase) { $runArgs += '--capture-showcase' }
    & dotnet @runArgs
    if ($LASTEXITCODE -ne 0) { throw "Capture failed ($LASTEXITCODE)." }
    Get-ChildItem -LiteralPath $CaptureDir -Filter '*.png' | Sort-Object Name | ForEach-Object FullName
}
finally {
    Pop-Location
    $dir.Delete($true)
}
