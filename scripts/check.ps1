$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
$originalDir = $env:ORCA_FOCUS_TODO_DIR
$originalCli = $env:FOCUS_TODO_CLI
try {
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
}
finally {
    $env:ORCA_FOCUS_TODO_DIR = $originalDir
    $env:FOCUS_TODO_CLI = $originalCli
    Pop-Location
    if ($null -ne $temp) { $temp.Delete($true) }
}
