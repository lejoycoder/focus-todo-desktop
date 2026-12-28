$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
$originalDir = $env:ORCA_FOCUS_TODO_DIR
$originalCli = $env:FOCUS_TODO_CLI
$originalOutEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
    $temp = [IO.Directory]::CreateTempSubdirectory('focus-check-')
    $env:ORCA_FOCUS_TODO_DIR = $temp.FullName
    if ([string]::IsNullOrWhiteSpace($env:FOCUS_TODO_CLI)) {
        $env:FOCUS_TODO_CLI = 'D:\Codes\githubProject\orca-focus-todo\bin\focus-todo.mjs'
    }
    $env:FOCUS_TODO_CLI = (Resolve-Path -LiteralPath $env:FOCUS_TODO_CLI).Path
    node --version
    if ($LASTEXITCODE -ne 0) { throw 'Node is required for CLI interoperability tests.' }
    dotnet restore FocusTodo.sln
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    dotnet build FocusTodo.sln --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    dotnet test FocusTodo.sln --no-build -- RunConfiguration.TreatNoTestsAsError=true
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

    $shots = Join-Path $temp.FullName 'capture'
    & (Join-Path $PSScriptRoot 'capture.ps1') -CaptureDir $shots
    foreach ($name in '01-desktop-dark.png','02-desktop-light.png','03-drawer-dark.png','04-drawer-light.png',
        '05-expanded-and-completed.png','06-send-dialog-dark.png','07-settings-dialog-dark.png',
        '08-bind-picker-dark.png','09-card-menu-dark.png','10-needs-tooltip-dark.png') {
        $file = Get-Item -LiteralPath (Join-Path $shots $name)
        if ($file.Length -eq 0) { throw "Empty capture $name" }
    }
    Write-Host 'Headless desktop smoke test passed (10 PNGs).'

    $publishDir = Join-Path $temp.FullName 'publish'
    $staleLinuxDir = Join-Path $publishDir 'runtimes\linux-x64\native'
    New-Item -ItemType Directory -Path $staleLinuxDir -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $staleLinuxDir 'stale.so') -Value 'stale'
    foreach ($staleDll in 'Lucide.Avalonia.dll', 'Ursa.dll', 'Ursa.Themes.Semi.dll', 'Irihi.Avalonia.Shared.Contracts.dll') {
        Set-Content -LiteralPath (Join-Path $publishDir $staleDll) -Value 'stale'
    }
    & (Join-Path $PSScriptRoot 'publish.ps1') -OutputDir $publishDir
    if (Test-Path -LiteralPath (Join-Path $publishDir 'runtimes\linux-x64')) {
        throw 'Expected stale non-win-x64 runtime directory to be removed during publish.'
    }

    $junctionPublishDir = Join-Path $temp.FullName 'publish-junction'
    $junctionTargetDir = Join-Path $temp.FullName 'junction-target'
    New-Item -ItemType Directory -Path $junctionPublishDir -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $junctionTargetDir 'linux-x64') -Force | Out-Null
    $outsideMarker = Join-Path $junctionTargetDir 'linux-x64\outside-publish-marker.txt'
    Set-Content -LiteralPath $outsideMarker -Value 'preserve'
    $runtimesJunction = Join-Path $junctionPublishDir 'runtimes'
    New-Item -ItemType Junction -Path $runtimesJunction -Target $junctionTargetDir | Out-Null
    try {
        $prevEap = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'publish.ps1') -OutputDir $junctionPublishDir *> $null
            $junctionExit = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $prevEap
        }
        if ($junctionExit -eq 0) {
            throw 'Expected publish.ps1 to reject a runtimes junction pointing outside output directory.'
        }
        if (-not (Test-Path -LiteralPath $outsideMarker)) {
            throw 'Expected external marker outside publish directory to remain intact.'
        }
    }
    finally {
        if (Test-Path -LiteralPath $runtimesJunction) {
            [IO.Directory]::Delete($runtimesJunction, $false)
        }
    }
    foreach ($artifact in 'FocusTodo.Desktop.exe','focus-todo.exe','FocusTodo.Core.dll','FocusTodo.Desktop.runtimeconfig.json','THIRD-PARTY-NOTICES.txt') {
        $item = Get-Item -LiteralPath (Join-Path $publishDir $artifact)
        if ($item.Length -eq 0) { throw "Empty published artifact $artifact" }
    }
    $noticesText = Get-Content -LiteralPath (Join-Path $publishDir 'THIRD-PARTY-NOTICES.txt') -Raw
    foreach ($requiredNotice in 'Lucide Icons and Contributors', 'Cole Bemis', 'Copyright (c) 2024 Compunet', 'ISC License', 'MIT License') {
        if ($noticesText.IndexOf($requiredNotice, [StringComparison]::Ordinal) -lt 0) {
            throw "Published THIRD-PARTY-NOTICES.txt missing expected notice text: $requiredNotice"
        }
    }
    $coreCopies = @(Get-ChildItem -LiteralPath $publishDir -Recurse -Filter 'FocusTodo.Core.dll')
    if ($coreCopies.Count -ne 1) { throw "Expected single shared FocusTodo.Core.dll, found $($coreCopies.Count)." }
    $nonWinNative = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File | Where-Object { $_.Extension -in '.so', '.dylib' })
    if ($nonWinNative.Count -ne 0) { throw "Unexpected non-Windows native libraries in publish output: $($nonWinNative.Name -join ', ')" }
    $removedUiDeps = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File | Where-Object {
        $_.Name -like 'Lucide.Avalonia*.dll' -or
        $_.Name -like '*Ursa*.dll' -or
        $_.Name -eq 'Irihi.Avalonia.Shared.Contracts.dll'
    })
    if ($removedUiDeps.Count -ne 0) { throw "Unexpected removed UI dependencies in publish output: $($removedUiDeps.Name -join ', ')" }
    $publishRuntimes = Join-Path $publishDir 'runtimes'
    if (Test-Path -LiteralPath $publishRuntimes) {
        $otherRids = @(Get-ChildItem -LiteralPath $publishRuntimes -Directory | Where-Object { $_.Name -ne 'win-x64' })
        if ($otherRids.Count -ne 0) { throw "Unexpected non-win-x64 runtimes in publish output: $($otherRids.Name -join ', ')" }
    }
    $runtimeCfg = Get-Content -LiteralPath (Join-Path $publishDir 'FocusTodo.Desktop.runtimeconfig.json') -Raw | ConvertFrom-Json
    $gcProps = $runtimeCfg.runtimeOptions.configProperties
    if ($gcProps.'System.GC.DynamicAdaptationMode' -ne 1 -or $gcProps.'System.GC.ConserveMemory' -ne 9) {
        throw 'Published FocusTodo.Desktop.runtimeconfig.json missing expected GC memory conservation properties.'
    }

    $cliSmokeDir = Join-Path $temp.FullName 'cli-smoke'
    $publishedCli = Join-Path $publishDir 'focus-todo.exe'
    $helpOut = (& $publishedCli --help | Out-String)
    if ($LASTEXITCODE -ne 0 -or $helpOut -notmatch '--data-dir') { throw 'Published CLI --help smoke check failed.' }
    $addOut = (& $publishedCli add '发布冒烟待办' --bot '小星' --data-dir $cliSmokeDir --json | Out-String)
    if ($LASTEXITCODE -ne 0) { throw 'Published CLI add smoke check failed.' }
    $added = $addOut | ConvertFrom-Json
    if ($added.todo.ref -ne 'TODO-1' -or $added.todo.list -ne 'default') { throw 'Published CLI add payload mismatch.' }
    $listOut = (& $publishedCli list --data-dir $cliSmokeDir --json | Out-String)
    if ($LASTEXITCODE -ne 0) { throw 'Published CLI list smoke check failed.' }
    $listed = $listOut | ConvertFrom-Json
    if ($listed.count -ne 1 -or $listed.todos[0].text -ne '发布冒烟待办') { throw 'Published CLI list payload mismatch.' }
    & $publishedCli done TODO-1 --data-dir $cliSmokeDir --json | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Published CLI done smoke check failed.' }
    Write-Host 'Dual-entry Release publish and CLI smoke test passed.'
}
finally {
    [Console]::OutputEncoding = $originalOutEncoding
    $env:ORCA_FOCUS_TODO_DIR = $originalDir
    $env:FOCUS_TODO_CLI = $originalCli
    Pop-Location
    if ($null -ne $temp) { $temp.Delete($true) }
}
