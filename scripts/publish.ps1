param(
    [ValidateNotNullOrEmpty()]
    [string]$OutputDir = (Join-Path $env:LOCALAPPDATA 'FocusTodoDesktop')
)
$ErrorActionPreference = 'Stop'
$solution = Join-Path $PSScriptRoot '../FocusTodo.sln'
$desktopProject = Join-Path $PSScriptRoot '../src/FocusTodo.Desktop/FocusTodo.Desktop.csproj'
$cliProject = Join-Path $PSScriptRoot '../src/FocusTodo.Cli/FocusTodo.Cli.csproj'
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)

dotnet build $solution -c Release
if ($LASTEXITCODE -ne 0) { throw "Release build failed ($LASTEXITCODE)." }

dotnet publish $desktopProject -c Release -r win-x64 --no-self-contained -o $destination
if ($LASTEXITCODE -ne 0) { throw "Desktop Release publish failed ($LASTEXITCODE)." }

dotnet publish $cliProject -c Release -r win-x64 --no-self-contained -o $destination
if ($LASTEXITCODE -ne 0) { throw "CLI Release publish failed ($LASTEXITCODE)." }

# Remove stale cross-platform runtimes left by older RID-agnostic publishes into the same folder.
$runtimesDir = Join-Path $destination 'runtimes'
if (Test-Path -LiteralPath $runtimesDir) {
    Get-ChildItem -LiteralPath $runtimesDir -Directory | Where-Object { $_.Name -ne 'win-x64' } | Remove-Item -Recurse -Force
    if ((Get-ChildItem -LiteralPath $runtimesDir -Force).Count -eq 0) {
        Remove-Item -LiteralPath $runtimesDir -Force
    }
}

$desktopExe = Get-Item -LiteralPath (Join-Path $destination 'FocusTodo.Desktop.exe')
$cliExe = Get-Item -LiteralPath (Join-Path $destination 'focus-todo.exe')
$coreDll = Get-Item -LiteralPath (Join-Path $destination 'FocusTodo.Core.dll')
Write-Host "Published $($desktopExe.FullName)"
Write-Host "Published $($cliExe.FullName)"
Write-Host "Shared core $($coreDll.FullName)"
