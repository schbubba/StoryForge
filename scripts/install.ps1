# Install, upgrade or roll back a StoryForge package.
#
# Usage:
#   powershell -File install.ps1 -Package <dir-or-zip> [-Root <dir>] [-Rollback] [-NoStart]
#
# Default root: %LOCALAPPDATA%\StorivaraOS
# User data stays in <root>\data and is never inside a version folder.
[CmdletBinding()]
param(
    [string]$Package,
    [string]$Root = (Join-Path $env:LOCALAPPDATA 'StorivaraOS'),
    [switch]$Rollback,
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'

function Stop-Install {
    param([string]$Message)
    Write-Host "install: $Message" -ForegroundColor Red
    exit 2
}

$versionsDir = Join-Path $Root 'versions'
$dataDir = Join-Path $Root 'data'
$logsDir = Join-Path $dataDir 'logs'
$historyFile = Join-Path $Root 'history'
$currentDir = Join-Path $Root 'current'

New-Item -ItemType Directory -Path $versionsDir -Force | Out-Null
New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
New-Item -ItemType Directory -Path $logsDir -Force | Out-Null

function Assert-Version {
    param([string]$Version)
    if ($Version -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$') {
        Stop-Install "invalid version '$Version'. Use letters, digits, dot, dash or underscore."
    }
}

function Switch-Current {
    param([string]$Version, [switch]$NoRecord)

    $target = Join-Path $versionsDir $Version
    if (-not (Test-Path -LiteralPath $target -PathType Container)) {
        Stop-Install "version '$Version' is not installed."
    }

    if (Test-Path -LiteralPath $currentDir) {
        # A junction must be removed as a link, never recursively, or the
        # version directory it points at would be deleted.
        & cmd.exe /c rmdir "$currentDir" | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Stop-Install "cannot replace '$currentDir'. Remove it and run again."
        }
    }

    New-Item -ItemType Junction -Path $currentDir -Target $target | Out-Null
    if (-not $NoRecord) {
        Add-Content -LiteralPath $historyFile -Value $Version
    }
    Write-Host "current: $Version"
}

function Preserve-PreviousWorkflows {
    param([string]$Previous, [string]$Destination)

    if (-not $Previous) {
        return
    }
    $previousWorkflows = Join-Path $Previous 'workflows'
    if (-not (Test-Path -LiteralPath $previousWorkflows -PathType Container)) {
        return
    }
    $destinationWorkflows = Join-Path $Destination 'workflows'
    New-Item -ItemType Directory -Path $destinationWorkflows -Force | Out-Null
    foreach ($entry in Get-ChildItem -LiteralPath $previousWorkflows -Directory) {
        $target = Join-Path $destinationWorkflows $entry.Name
        if (Test-Path -LiteralPath $target) {
            continue
        }
        Copy-Item -LiteralPath $entry.FullName -Destination $target -Recurse
        Write-Host "preserved legacy workflow: $($entry.Name)"
    }
}

function Start-Host {
    $exe = Join-Path $currentDir 'app/StoryForge.App.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        Stop-Install 'the package has no app\StoryForge.App.exe.'
    }

    $log = Join-Path $logsDir 'host.log'
    $errorLog = Join-Path $logsDir 'host.err.log'
    Start-Process -FilePath $exe `
        -ArgumentList @(
            'web',
            '--data', $dataDir,
            '--ui', (Join-Path $currentDir 'ui'),
            '--workflows', (Join-Path $currentDir 'workflows'),
            '--host', '127.0.0.1',
            '--port', '5180'
        ) `
        -WorkingDirectory $currentDir `
        -RedirectStandardOutput $log `
        -RedirectStandardError $errorLog `
        -WindowStyle Hidden
    Write-Host "host: http://127.0.0.1:5180 (log: $log)"
    Start-Process 'http://127.0.0.1:5180'
}

if ($Rollback) {
    if (-not (Test-Path -LiteralPath $historyFile -PathType Leaf)) {
        Stop-Install 'there is no install history to roll back.'
    }
    $versions = @(Get-Content -LiteralPath $historyFile | Where-Object { $_ })
    if ($versions.Count -lt 2) {
        Stop-Install 'there is only one installed version.'
    }
    $currentVersion = $null
    if (Test-Path -LiteralPath $currentDir) {
        $target = (Get-Item -LiteralPath $currentDir).Target
        if ($target) {
            $currentVersion = Split-Path -Leaf $target
        }
    }
    $index = $versions.Count - 1
    if ($currentVersion) {
        for ($i = 0; $i -lt $versions.Count; $i++) {
            if ($versions[$i] -eq $currentVersion) {
                $index = $i
            }
        }
    }
    if ($index -lt 1) {
        Stop-Install 'there is no previous version to roll back to.'
    }
    Switch-Current -Version $versions[$index - 1] -NoRecord
    if (-not $NoStart) {
        Start-Host
    }
    exit 0
}

if (-not $Package) {
    Stop-Install '-Package is required (a package folder or .zip).'
}

$temp = $null
try {
    if (Test-Path -LiteralPath $Package -PathType Container) {
        $source = (Resolve-Path -LiteralPath $Package).Path
    }
    else {
        if (-not (Test-Path -LiteralPath $Package -PathType Leaf)) {
            Stop-Install "package '$Package' was not found."
        }
        $temp = Join-Path ([System.IO.Path]::GetTempPath()) ("storyforge-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $temp -Force | Out-Null
        Expand-Archive -LiteralPath $Package -DestinationPath $temp -Force
        $source = $temp
    }

    $versionFile = Join-Path $source 'VERSION'
    if (-not (Test-Path -LiteralPath $versionFile -PathType Leaf)) {
        Stop-Install 'the package has no VERSION file.'
    }
    $version = (Get-Content -LiteralPath $versionFile -Raw).Trim()
    if (-not $version) {
        Stop-Install 'the package VERSION file is empty.'
    }
    Assert-Version $version

    $destination = Join-Path $versionsDir $version
    if (Test-Path -LiteralPath $destination) {
        Stop-Install "version '$version' is already installed. Use -Rollback to switch."
    }

    $previousDir = $null
    if (Test-Path -LiteralPath $currentDir) {
        $previousTarget = (Get-Item -LiteralPath $currentDir).Target
        if ($previousTarget) {
            if (-not [System.IO.Path]::IsPathRooted($previousTarget)) {
                $previousTarget = Join-Path $Root $previousTarget
            }
            $previousDir = $previousTarget
        }
    }

    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Copy-Item -Path (Join-Path $source '*') -Destination $destination -Recurse -Force
    Preserve-PreviousWorkflows -Previous $previousDir -Destination $destination
    Switch-Current -Version $version

    if (-not $NoStart) {
        Start-Host
    }
}
finally {
    if ($temp -and (Test-Path -LiteralPath $temp)) {
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
}
