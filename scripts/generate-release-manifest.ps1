param(
    [Parameter(Mandatory)][string]$Tag,
    [string]$OutputDir = (Join-Path $PSScriptRoot '../artifacts'),
    [string]$Notes = '本次更新的详细改动请查看 GitHub 发布说明。',
    [switch]$ValidateOnly
)
$ErrorActionPreference = 'Stop'
$version = ([xml](Get-Content (Join-Path $PSScriptRoot '../Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if ($Tag -cnotmatch '\Av(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}\z' -or $Tag -cne "v$version") {
    throw "Expected stable tag v$version, got $Tag"
}
if ($ValidateOnly) { return }

$setup = Get-Item -LiteralPath (Join-Path $OutputDir 'FocusTodoSetup.exe')
if ($setup.Length -le 0 -or $setup.Length -ge 15000000) { throw 'Invalid installer size' }
$hash = (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$releases = 'https://github.com/lejoycoder/focus-todo-desktop/releases'
"$hash  $($setup.Name)" | Set-Content (Join-Path $OutputDir 'SHA256SUMS.txt') -Encoding utf8NoBOM
[ordered]@{
    version = $version
    tag = $Tag
    assetName = $setup.Name
    downloadUrl = "$releases/download/$Tag/$($setup.Name)"
    sha256 = $hash
    size = $setup.Length
    releaseUrl = "$releases/tag/$Tag"
    publishedAtUtc = [DateTime]::UtcNow.ToString('o')
    notes = $Notes
} | ConvertTo-Json | Set-Content (Join-Path $OutputDir 'latest.json') -Encoding utf8NoBOM
