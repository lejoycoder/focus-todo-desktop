param([string]$CaptureDir = (Join-Path $env:LOCALAPPDATA 'Temp\focus-todo-m3-shots'))
$ErrorActionPreference = 'Stop'
$dir = [IO.Directory]::CreateTempSubdirectory('focus-m3-demo-')
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $now = [DateTimeOffset]::Now.ToUnixTimeMilliseconds()
    $store = @{
        schemaVersion = 1
        lists = @(
            @{ id = 'default'; title = '收件箱' }
            @{ id = 'design'; title = '设计' }
            @{ id = 'dev'; title = '研发' }
        )
        todos = @(
            @{
                id = 'handoff'; text = "确认新版本的发布范围`n桌面端已完成回归，等待最终验收。"
                createdAt = $now - 540000; list = 'dev'; priority = 'high'; color = 'orange'
                bot = @{ name = 'Atlas' }; tags = @('发布')
                botChat = @{ botName = 'Atlas'; chatId = 'review'; sentAt = $now; title = '版本确认' }
                botItem = @{ botName = 'Atlas'; itemNumber = 28; status = 'needs_you'; chatId = 'review'
                    title = '桌面端候选版本发布评审'; summary = '是否将新的快捷键方案一同发布？'
                    detail = '已完成安装包回归。确认后即可整理变更清单。' }
            }
            @{
                id = 'plan'; text = @"
## 整理用户访谈与设计走查
围绕 **快速记录** 和 **任务切换** 两条路径，整理首轮访谈中出现的高频问题。
- [x] 汇总访谈记录
- [ ] 标注关键交互与例外状态
- [ ] 补充深浅主题对照
- [ ] 邀请研发同学一起评审
评审前把结论同步到设计稿，并附上原型链接。
"@
                createdAt = $now - 3600000; list = 'design'; priority = 'high'; color = 'violet'
                tags = @('访谈', '体验'); due = (Get-Date).AddDays(2).ToString('yyyy-MM-dd')
            }
            @{
                id = 'build'; text = "检查安装包签名与升级流程`n- [x] 全新安装`n- [ ] 从上一版本升级"
                createdAt = $now - 600000; list = 'dev'; priority = 'medium'; color = 'aqua'
                bot = @{ name = 'Nova' }
                botItem = @{ botName = 'Nova'; itemNumber = 16; status = 'in_progress'; summary = '正在验证 Windows 安装包'; title = '安装包回归检查' }
            }
            @{
                id = 'doc'; text = "更新协作手册`n补充跨分类拖拽与归档恢复的示例。"
                createdAt = $now - 10000; color = 'blue'; tags = @('文档')
                botChat = @{ botName = 'Iris'; chatId = 'manual'; sentAt = $now; title = '手册讨论' }
            }
            @{ id = 'coffee'; text = '预约周五的设计评审'; createdAt = $now; list = 'design'; color = 'green' }
            @{ id = 'done1'; text = '整理本周版本说明'; done = $true; doneAt = $now; createdAt = $now - 200000 }
            @{ id = 'done2'; text = '同步图标与间距规范'; done = $true; doneAt = $now; createdAt = $now - 190000 }
        )
    }
    $store | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $dir.FullName 'store.json') -Encoding utf8
    dotnet run --no-build --project src/FocusTodo.Desktop -- --capture-dir $CaptureDir --data-dir $dir.FullName --no-tray --no-hotkey --disable-orca
    if ($LASTEXITCODE -ne 0) { throw "Capture failed ($LASTEXITCODE)." }
    Get-ChildItem -LiteralPath $CaptureDir -Filter '*.png' | ForEach-Object FullName
}
finally {
    Pop-Location
    $dir.Delete($true)
}
