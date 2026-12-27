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
    foreach ($name in '01-drawer-dark.png','02-wide-dark.png','03-drawer-light.png','04-expanded-edit.png',
        '01-send-dialog.png','02-bind-picker.png','03-settings-dialog.png') {
        $file = Get-Item -LiteralPath (Join-Path $shots $name)
        if ($file.Length -eq 0) { throw "Empty capture $name" }
    }
    Write-Host 'Headless desktop smoke test passed (7 PNGs).'
}
finally {
    $env:ORCA_FOCUS_TODO_DIR = $originalDir
    $env:FOCUS_TODO_CLI = $originalCli
    Pop-Location
    if ($null -ne $temp) { $temp.Delete($true) }
}
