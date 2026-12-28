param(
    [ValidateNotNullOrEmpty()]
    [string]$OutputDir = (Join-Path $env:LOCALAPPDATA 'FocusTodoDesktop')
)
$ErrorActionPreference = 'Stop'

function Test-IsReparsePoint {
    param([Parameter(Mandatory)] [IO.FileSystemInfo]$Item)
    return (($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Resolve-PublishFullPath {
    param([Parameter(Mandatory)] [string]$Path)
    return [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path))
}

function Get-NormalizedDirectoryPrefix {
    param([Parameter(Mandatory)] [string]$Path)
    $full = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::EndsInDirectorySeparator($full)) { return $full }
    return $full + [IO.Path]::DirectorySeparatorChar
}

function Assert-PathStrictlyUnderRoot {
    param(
        [Parameter(Mandatory)] [string]$RootPath,
        [Parameter(Mandatory)] [string]$CandidatePath,
        [Parameter(Mandatory)] [string]$Label
    )
    $rootPrefix = Get-NormalizedDirectoryPrefix -Path $RootPath
    $fullCandidate = [IO.Path]::GetFullPath($CandidatePath)
    if (-not $fullCandidate.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean ${Label} '$CandidatePath' because resolved path '$fullCandidate' is outside output directory '$RootPath'."
    }
}

function Assert-SafeNoReparseTree {
    param(
        [Parameter(Mandatory)] [string]$RootPath,
        [Parameter(Mandatory)] [string]$TargetPath,
        [Parameter(Mandatory)] [string]$Label
    )
    if (-not (Test-Path -LiteralPath $TargetPath)) { return }
    $rootItem = Get-Item -LiteralPath $TargetPath -Force
    if (Test-IsReparsePoint -Item $rootItem) {
        throw "Refusing to clean ${Label} '$TargetPath' because it is a reparse point (junction/symlink)."
    }
    $resolvedTarget = $rootItem.ResolveLinkTarget($true)
    $effectivePath = if ($null -ne $resolvedTarget) { $resolvedTarget.FullName } else { $rootItem.FullName }
    Assert-PathStrictlyUnderRoot -RootPath $RootPath -CandidatePath $effectivePath -Label $Label

    if ($rootItem -isnot [IO.DirectoryInfo]) { return }

    $stack = [System.Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $stack.Push($rootItem)
    while ($stack.Count -gt 0) {
        $dir = $stack.Pop()
        foreach ($entry in $dir.EnumerateFileSystemInfos()) {
            if (Test-IsReparsePoint -Item $entry) {
                throw "Refusing to delete ${Label} '$TargetPath' because nested entry '$($entry.FullName)' is a reparse point (junction/symlink)."
            }
            $entryResolved = $entry.ResolveLinkTarget($true)
            $entryEffective = if ($null -ne $entryResolved) { $entryResolved.FullName } else { $entry.FullName }
            Assert-PathStrictlyUnderRoot -RootPath $RootPath -CandidatePath $entryEffective -Label $Label
            if ($entry -is [IO.DirectoryInfo]) {
                $stack.Push($entry)
            }
        }
    }
}

function Assert-NoReparsePointAncestors {
    param([Parameter(Mandatory)] [string]$FullPath)
    $trimmed = $FullPath.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    if ([string]::IsNullOrEmpty($trimmed)) { return }
    $pathRoot = [IO.Path]::GetPathRoot($FullPath)
    $normalizedRoot = if ([string]::IsNullOrEmpty($pathRoot)) { '' } else { $pathRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) }

    $segments = [System.Collections.Generic.List[string]]::new()
    $cursor = $trimmed
    while (-not [string]::IsNullOrEmpty($cursor)) {
        $segments.Add($cursor)
        $parent = [IO.Path]::GetDirectoryName($cursor)
        if ([string]::IsNullOrEmpty($parent) -or [string]::Equals($parent, $cursor, [StringComparison]::OrdinalIgnoreCase)) {
            break
        }
        $cursor = $parent
    }
    $segments.Reverse()

    foreach ($segment in $segments) {
        $normalizedSegment = $segment.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
        if (-not [string]::IsNullOrEmpty($normalizedRoot) -and
            [string]::Equals($normalizedSegment, $normalizedRoot, [StringComparison]::OrdinalIgnoreCase)) {
            continue
        }
        $item = Get-Item -LiteralPath $segment -Force -ErrorAction SilentlyContinue
        if ($null -eq $item) { continue }
        if (Test-IsReparsePoint -Item $item) {
            throw "Refusing to publish into '$FullPath' because path component '$($item.FullName)' is a reparse point (junction/symlink)."
        }
        if ($item -isnot [IO.DirectoryInfo]) {
            throw "Refusing to publish into '$FullPath' because path component '$($item.FullName)' is not a directory."
        }
    }
}

function Assert-SafePublishOutput {
    param([Parameter(Mandatory)] [string]$Destination)
    $fullDest = Resolve-PublishFullPath -Path $Destination
    Assert-NoReparsePointAncestors -FullPath $fullDest

    $runtimesDir = Join-Path $fullDest 'runtimes'
    if (-not (Test-Path -LiteralPath $runtimesDir)) { return }

    $runtimesItem = Get-Item -LiteralPath $runtimesDir -Force
    if (Test-IsReparsePoint -Item $runtimesItem) {
        throw "Refusing to clean runtimes directory '$runtimesDir' because it is a reparse point (junction/symlink)."
    }
    $runtimesResolved = $runtimesItem.ResolveLinkTarget($true)
    $runtimesEffective = if ($null -ne $runtimesResolved) { $runtimesResolved.FullName } else { $runtimesItem.FullName }
    Assert-PathStrictlyUnderRoot -RootPath $fullDest -CandidatePath $runtimesEffective -Label 'runtimes directory'

    if ($runtimesItem -isnot [IO.DirectoryInfo]) { return }

    foreach ($child in $runtimesItem.EnumerateFileSystemInfos()) {
        if (Test-IsReparsePoint -Item $child) {
            throw "Refusing to clean runtimes entry '$($child.FullName)' because it is a reparse point (junction/symlink)."
        }
        $childResolved = $child.ResolveLinkTarget($true)
        $childEffective = if ($null -ne $childResolved) { $childResolved.FullName } else { $child.FullName }
        Assert-PathStrictlyUnderRoot -RootPath $fullDest -CandidatePath $childEffective -Label "runtimes entry '$($child.Name)'"
        if ($child -is [IO.DirectoryInfo] -and $child.Name -ne 'win-x64') {
            Assert-SafeNoReparseTree -RootPath $fullDest -TargetPath $child.FullName -Label "runtime directory '$($child.Name)'"
        }
    }
}

function Remove-StalePublishRuntimes {
    param([Parameter(Mandatory)] [string]$Destination)
    $fullDest = Resolve-PublishFullPath -Path $Destination
    Assert-SafePublishOutput -Destination $fullDest

    $runtimesDir = Join-Path $fullDest 'runtimes'
    if (-not (Test-Path -LiteralPath $runtimesDir)) { return }
    $runtimesItem = Get-Item -LiteralPath $runtimesDir -Force
    if ($runtimesItem -isnot [IO.DirectoryInfo]) { return }

    $staleDirs = @($runtimesItem.EnumerateDirectories() | Where-Object { $_.Name -ne 'win-x64' })
    foreach ($dir in $staleDirs) {
        Assert-SafeNoReparseTree -RootPath $fullDest -TargetPath $dir.FullName -Label "runtime directory '$($dir.Name)'"
        Remove-Item -LiteralPath $dir.FullName -Recurse -Force
    }

    if (@(Get-ChildItem -LiteralPath $runtimesDir -Force).Count -eq 0) {
        $runtimesRecheck = Get-Item -LiteralPath $runtimesDir -Force
        if (Test-IsReparsePoint -Item $runtimesRecheck) {
            throw "Refusing to remove runtimes directory '$runtimesDir' because it is a reparse point (junction/symlink)."
        }
        Assert-PathStrictlyUnderRoot -RootPath $fullDest -CandidatePath $runtimesRecheck.FullName -Label 'runtimes directory'
        Remove-Item -LiteralPath $runtimesDir -Force
    }
}

function Remove-StalePublishArtifacts {
    param([Parameter(Mandatory)] [string]$Destination)
    $fullDest = Resolve-PublishFullPath -Path $Destination
    Assert-SafePublishOutput -Destination $fullDest

    foreach ($staleFile in 'Lucide.Avalonia.dll', 'Ursa.dll', 'Ursa.Themes.Semi.dll', 'Irihi.Avalonia.Shared.Contracts.dll') {
        $candidate = Join-Path $fullDest $staleFile
        if (-not (Test-Path -LiteralPath $candidate)) { continue }
        Assert-SafeNoReparseTree -RootPath $fullDest -TargetPath $candidate -Label "stale dependency '$staleFile'"
        Remove-Item -LiteralPath $candidate -Force
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    $solution = Join-Path $PSScriptRoot '../FocusTodo.sln'
    $desktopProject = Join-Path $PSScriptRoot '../src/FocusTodo.Desktop/FocusTodo.Desktop.csproj'
    $cliProject = Join-Path $PSScriptRoot '../src/FocusTodo.Cli/FocusTodo.Cli.csproj'
    $destination = Resolve-PublishFullPath -Path $OutputDir

    Assert-SafePublishOutput -Destination $destination

    dotnet build $solution -c Release
    if ($LASTEXITCODE -ne 0) { throw "Release build failed ($LASTEXITCODE)." }

    dotnet publish $desktopProject -c Release -r win-x64 --no-self-contained -o $destination
    if ($LASTEXITCODE -ne 0) { throw "Desktop Release publish failed ($LASTEXITCODE)." }

    dotnet publish $cliProject -c Release -r win-x64 --no-self-contained -o $destination
    if ($LASTEXITCODE -ne 0) { throw "CLI Release publish failed ($LASTEXITCODE)." }

    # Remove stale cross-platform runtimes and removed UI dependencies left by older publishes into the same folder.
    Remove-StalePublishRuntimes -Destination $destination
    Remove-StalePublishArtifacts -Destination $destination

    $desktopExe = Get-Item -LiteralPath (Join-Path $destination 'FocusTodo.Desktop.exe')
    $cliExe = Get-Item -LiteralPath (Join-Path $destination 'focus-todo.exe')
    $coreDll = Get-Item -LiteralPath (Join-Path $destination 'FocusTodo.Core.dll')
    $noticesFile = Get-Item -LiteralPath (Join-Path $destination 'THIRD-PARTY-NOTICES.txt')
    Write-Host "Published $($desktopExe.FullName)"
    Write-Host "Published $($cliExe.FullName)"
    Write-Host "Shared core $($coreDll.FullName)"
    Write-Host "Notices $($noticesFile.FullName)"
}
