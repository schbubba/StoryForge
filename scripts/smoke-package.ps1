# Prove a real package runs: build, unpack, diagnose, start, load the UI.
#
# Usage:
#   powershell -File scripts/smoke-package.ps1 -PythonRuntime C:\Python311 [-Port 5199] [-Keep]
#
# The package is built with scripts/package.ps1, unpacked into a temporary
# directory, and started with no repository files on the path. The test fails
# if diagnostics exits non-zero, the host exits, or the UI index or its main
# script does not load. The temporary directory and the built package are
# removed unless -Keep is given.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PythonRuntime,

    [int]$Port = 5199,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'

function Stop-Smoke {
    param([string]$Message)
    Write-Host "smoke: $Message" -ForegroundColor Red
    exit 2
}

if (-not (Test-Path -LiteralPath $PythonRuntime -PathType Container)) {
    Stop-Smoke "the Python runtime '$PythonRuntime' is not a directory."
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$version = '0.0.0-smoke'
$stage = Join-Path $repoRoot "dist/storyforge-$version-win-x64"
$archive = Join-Path $repoRoot "dist/storyforge-$version-win-x64.zip"
$temp = Join-Path $env:TEMP ("storyforge-smoke-" + [guid]::NewGuid().ToString('N'))
$hostProcess = $null

try {
    New-Item -ItemType Directory -Path $temp -Force | Out-Null

    Write-Host 'smoke: building the package'
    & (Join-Path $PSScriptRoot 'package.ps1') `
        -Runtime win-x64 `
        -PythonRuntime $PythonRuntime `
        -Version $version `
        -Output dist
    if ($LASTEXITCODE -ne 0) {
        Stop-Smoke "package.ps1 exited with code $LASTEXITCODE."
    }
    if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
        Stop-Smoke "the package script did not write '$archive'."
    }

    Write-Host 'smoke: unpacking'
    Expand-Archive -LiteralPath $archive -DestinationPath $temp -Force
    $exe = Join-Path $temp 'app/StoryForge.App.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        Stop-Smoke 'the package has no app\StoryForge.App.exe.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $temp 'ui/index.html') -PathType Leaf)) {
        Stop-Smoke 'the package has no ui\index.html.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $temp 'VERSION') -PathType Leaf)) {
        Stop-Smoke 'the package has no VERSION file.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $temp 'python/python.exe') -PathType Leaf)) {
        Stop-Smoke 'the package has no python\python.exe runtime.'
    }

    Write-Host 'smoke: diagnostics'
    # Point diagnostics at the bundled runtime so the check proves the copied
    # Python runs, not one that happens to be on PATH.
    $env:STORYFORGE__PYTHON = Join-Path $temp 'python/python.exe'
    $diagnostics = & $exe diagnostics `
        --data (Join-Path $temp 'data') `
        --workflows (Join-Path $temp 'workflows')
    if ($LASTEXITCODE -ne 0) {
        Stop-Smoke "diagnostics exited with code $LASTEXITCODE."
    }
    $diagnostics | Write-Host
    if (-not ($diagnostics -match 'app:')) {
        Stop-Smoke 'diagnostics did not report the app.'
    }
    if (-not ($diagnostics -match [regex]::Escape($env:STORYFORGE__PYTHON))) {
        Stop-Smoke 'diagnostics did not use the bundled Python runtime.'
    }
    Remove-Item Env:\STORYFORGE__PYTHON -ErrorAction SilentlyContinue

    Write-Host "smoke: starting the host on port $Port"
    $log = Join-Path $temp 'host.log'
    $hostProcess = Start-Process -FilePath $exe `
        -ArgumentList @(
            'web',
            '--data', (Join-Path $temp 'data'),
            '--ui', (Join-Path $temp 'ui'),
            '--workflows', (Join-Path $temp 'workflows'),
            '--host', '127.0.0.1',
            '--port', "$Port"
        ) `
        -PassThru `
        -NoNewWindow `
        -RedirectStandardOutput $log `
        -RedirectStandardError (Join-Path $temp 'host.err.log')

    $index = $null
    for ($i = 0; $i -lt 60; $i++) {
        try {
            $index = Invoke-WebRequest -Uri "http://127.0.0.1:$Port/" -UseBasicParsing -TimeoutSec 3
            break
        }
        catch {
            if ($hostProcess.HasExited) {
                if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log | Write-Host }
                Stop-Smoke 'the host exited before it served the UI.'
            }
            Start-Sleep -Seconds 1
        }
    }
    if ($null -eq $index) {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log | Write-Host }
        Stop-Smoke "the host did not serve the UI on port $Port."
    }

    $html = [string]$index.Content
    if ($html -notmatch '<div id="root">') {
        Stop-Smoke 'the served page is not the UI index.'
    }

    $match = [regex]::Match($html, 'src="(/assets/[^"]+\.js)"')
    if (-not $match.Success) {
        Stop-Smoke 'the UI index has no script tag.'
    }
    $asset = $match.Groups[1].Value
    $script = Invoke-WebRequest -Uri "http://127.0.0.1:$Port$asset" -UseBasicParsing -TimeoutSec 10
    if ($script.StatusCode -ne 200 -or $script.Content.Length -eq 0) {
        Stop-Smoke "the UI script '$asset' did not load."
    }
    if ($hostProcess.HasExited) {
        Stop-Smoke 'the host exited during the UI check.'
    }

    Write-Host "smoke: ok (diagnostics, host, UI; http://127.0.0.1:$Port)"
}
finally {
    if ($null -ne $hostProcess -and -not $hostProcess.HasExited) {
        Stop-Process -Id $hostProcess.Id -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
    if (-not $Keep) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
    }
}
