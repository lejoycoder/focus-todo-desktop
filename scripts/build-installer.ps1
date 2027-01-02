param(
    [ValidateNotNullOrEmpty()]
    [string]$OutputDir = (Join-Path $PSScriptRoot '../artifacts'),
    [string]$IsccPath
)
$ErrorActionPreference = 'Stop'

if (!$IsccPath) {
    $candidates = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
        (Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue).Source
    )
    $IsccPath = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
}
if (!$IsccPath -or !(Test-Path -LiteralPath $IsccPath -PathType Leaf)) {
    throw 'Inno Setup 6 compiler not found. Specify -IsccPath <path to ISCC.exe>.'
}

$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)
[IO.Directory]::CreateDirectory($output) | Out-Null
$stage = [IO.Directory]::CreateTempSubdirectory('focus-installer-')
try {
    & (Join-Path $PSScriptRoot 'publish.ps1') -OutputDir $stage.FullName
    $script = Join-Path $PSScriptRoot '../installer/FocusTodoDesktop.iss'
    & $IsccPath '/Qp' "/DStageDir=$($stage.FullName)" "/O$output" $script
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)." }

    $setup = Get-Item -LiteralPath (Join-Path $output 'FocusTodoSetup.exe')
    if ($setup.Length -le 0 -or $setup.Length -ge 15000000) {
        throw "Unexpected installer size: $($setup.Length) bytes (must be under 15 MB)."
    }
    Write-Host "Built $($setup.FullName) ($($setup.Length) bytes)"
}
finally {
    $stage.Delete($true)
}
