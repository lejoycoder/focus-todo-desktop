param(
    [ValidateNotNullOrEmpty()]
    [string]$OutputDir = (Join-Path $env:LOCALAPPDATA 'FocusTodoDesktop')
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../src/FocusTodo.Desktop/FocusTodo.Desktop.csproj'
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)
dotnet publish $project -c Release --no-self-contained -o $destination
if ($LASTEXITCODE -ne 0) { throw "Release publish failed ($LASTEXITCODE)." }
$executable = Get-Item -LiteralPath (Join-Path $destination 'FocusTodo.Desktop.exe')
Write-Host "Published $($executable.FullName)"
