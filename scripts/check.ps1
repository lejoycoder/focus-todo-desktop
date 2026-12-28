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
    & (Join-Path $PSScriptRoot 'publish.ps1') -OutputDir $publishDir
    foreach ($artifact in 'FocusTodo.Desktop.exe','focus-todo.exe','FocusTodo.Core.dll') {
        $item = Get-Item -LiteralPath (Join-Path $publishDir $artifact)
        if ($item.Length -eq 0) { throw "Empty published artifact $artifact" }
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
