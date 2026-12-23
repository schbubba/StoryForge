# Prove real-package install, upgrade, rollback and contract mismatch behavior.
#
# Usage:
#   powershell -File scripts/upgrade-rollback.ps1 -PythonRuntime C:\Python311
#     [-Port 5209] [-Keep]
#
# Builds two real package versions (A and B), installs A with the packaged
# installer, seeds representative organization, role, project, run, draft,
# operations data and connection metadata through the real host API, upgrades
# to B, checks data, readiness and legacy-workflow preservation, tests failed
# upgrades, rolls back
# to A, checks data and startup again, and checks the host reports a runtime
# step-contract mismatch as a clear degraded state. Uses loopback ports,
# isolated temporary roots and a tiny loopback runtime stub. No model
# provider, inference runtime, secret or credential is needed.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PythonRuntime,

    [int]$Port = 5209,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'

function Fail {
    param([string]$Message)
    throw [System.InvalidOperationException]::new("upgrade-rollback: $Message")
}

if (-not (Test-Path -LiteralPath $PythonRuntime -PathType Container)) {
    Write-Host "upgrade-rollback: the Python runtime '$PythonRuntime' is not a directory." -ForegroundColor Red
    exit 2
}
if ($Port -lt 1024 -or $Port -gt 65000) {
    Write-Host 'upgrade-rollback: -Port must be between 1024 and 65000.' -ForegroundColor Red
    exit 2
}

$pythonRuntimeRoot = (Resolve-Path -LiteralPath $PythonRuntime).Path
$pythonBin = Join-Path $pythonRuntimeRoot 'python.exe'
if (-not (Test-Path -LiteralPath $pythonBin -PathType Leaf)) {
    Write-Host "upgrade-rollback: the Python runtime has no python.exe." -ForegroundColor Red
    exit 2
}

$stubPort = $Port + 1
$repoRoot = Split-Path -Parent $PSScriptRoot
$helper = Join-Path $PSScriptRoot 'seed_upgrade_data.py'
$versionA = '0.0.0-upgrade-a'
$versionB = '0.0.0-upgrade-b'
$runtime = 'win-x64'
$archiveA = Join-Path $repoRoot "dist/storyforge-$versionA-$runtime.zip"
$archiveB = Join-Path $repoRoot "dist/storyforge-$versionB-$runtime.zip"
$stageA = Join-Path $repoRoot "dist/storyforge-$versionA-$runtime"
$stageB = Join-Path $repoRoot "dist/storyforge-$versionB-$runtime"
$legacyName = "legacy-builder-v$versionA"
$legacyMarker = "legacy upgrade marker $versionA"
$temp = Join-Path ([System.IO.Path]::GetTempPath()) ("storyforge-upgrade-" + [guid]::NewGuid().ToString('N'))
$installRoot = Join-Path $temp 'install'
$stateFile = Join-Path $temp 'state.json'
$sentinelFile = Join-Path $installRoot 'data/upgrade-sentinel.txt'
$runtimeUrl = "http://127.0.0.1:$stubPort"
$hostUrl = "http://127.0.0.1:$Port"
$script:hostProcess = $null
$script:stubProcess = $null
$script:hostLog = ''

function Show-Log {
    param([string]$Path)
    if ($Path -and (Test-Path -LiteralPath $Path -PathType Leaf)) {
        Get-Content -LiteralPath $Path -Tail 40 | Write-Host
    }
}

function Stop-Host {
    if ($null -ne $script:hostProcess -and -not $script:hostProcess.HasExited) {
        Stop-Process -Id $script:hostProcess.Id -Force -ErrorAction SilentlyContinue
        $script:hostProcess.WaitForExit(10000) | Out-Null
    }
    $script:hostProcess = $null
}

function Stop-Stub {
    if ($null -ne $script:stubProcess -and -not $script:stubProcess.HasExited) {
        Stop-Process -Id $script:stubProcess.Id -Force -ErrorAction SilentlyContinue
        $script:stubProcess.WaitForExit(5000) | Out-Null
    }
    $script:stubProcess = $null
}

function Invoke-ChildPowerShell {
    param(
        [string]$ScriptPath,
        [string[]]$Arguments
    )
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $ScriptPath @Arguments 2>&1
    return [pscustomobject]@{
        ExitCode = $LASTEXITCODE
        Output = (($output | ForEach-Object { "$_" }) -join "`n")
    }
}

function Invoke-Helper {
    param([string[]]$Arguments)
    $output = & $pythonBin $helper @Arguments 2>&1
    $code = $LASTEXITCODE
    foreach ($line in $output) {
        Write-Host "$line"
    }
    if ($code -ne 0) {
        Fail "the acceptance helper failed: $($Arguments[0])."
    }
}

function Start-Stub {
    param([string]$Contract)
    Stop-Stub
    $ready = Join-Path $temp 'stub.ready'
    Remove-Item -LiteralPath $ready -Force -ErrorAction SilentlyContinue
    $script:stubProcess = Start-Process -FilePath $pythonBin `
        -ArgumentList @(
            $helper,
            'serve-runtime-stub',
            '--port', "$stubPort",
            '--step-contract', $Contract,
            '--ready-file', $ready
        ) `
        -PassThru `
        -NoNewWindow `
        -RedirectStandardOutput (Join-Path $temp 'stub.log') `
        -RedirectStandardError (Join-Path $temp 'stub.err.log')
    for ($i = 0; $i -lt 60; $i++) {
        if (Test-Path -LiteralPath $ready -PathType Leaf) {
            return
        }
        if ($script:stubProcess.HasExited) {
            Show-Log (Join-Path $temp 'stub.log')
            Show-Log (Join-Path $temp 'stub.err.log')
            Fail 'the runtime stub exited before it became ready.'
        }
        Start-Sleep -Milliseconds 250
    }
    Fail "the runtime stub did not become ready on port $stubPort."
}

function Start-Host {
    param([string]$Label)
    $log = Join-Path $temp "host-$Label.log"
    $errorLog = Join-Path $temp "host-$Label.err.log"
    $exe = Join-Path $installRoot 'current/app/StoryForge.App.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        Fail 'the package has no app\StoryForge.App.exe.'
    }
    $script:hostLog = $log
    $env:STORYFORGE__INFERENCE__BASEADDRESS = $runtimeUrl
    try {
        $script:hostProcess = Start-Process -FilePath $exe `
            -ArgumentList @(
                'web',
                '--data', (Join-Path $installRoot 'data'),
                '--ui', (Join-Path $installRoot 'current/ui'),
                '--workflows', (Join-Path $installRoot 'current/workflows'),
                '--host', '127.0.0.1',
                '--port', "$Port"
            ) `
            -PassThru `
            -NoNewWindow `
            -RedirectStandardOutput $log `
            -RedirectStandardError $errorLog
    }
    finally {
        Remove-Item Env:\STORYFORGE__INFERENCE__BASEADDRESS -ErrorAction SilentlyContinue
    }
    try {
        Invoke-Helper @('wait-host', '--base-url', $hostUrl, '--timeout', '45')
    }
    catch {
        Show-Log $log
        Show-Log $errorLog
        throw
    }
}

function Assert-CurrentVersion {
    param([string]$Expected)
    $currentFile = Join-Path (Join-Path $installRoot 'current') 'VERSION'
    if (-not (Test-Path -LiteralPath $currentFile -PathType Leaf)) {
        Fail 'current has no VERSION file.'
    }
    $actual = (Get-Content -LiteralPath $currentFile -Raw).Trim()
    if ($actual -ne $Expected) {
        Fail "current points at $actual, expected $Expected."
    }
}

function Assert-Sentinel {
    if (-not (Test-Path -LiteralPath $sentinelFile -PathType Leaf)) {
        Fail 'the data sentinel file was lost.'
    }
    $text = Get-Content -LiteralPath $sentinelFile -Raw
    if ($text -notmatch 'upgrade sentinel') {
        Fail 'the data sentinel file changed.'
    }
}

function Assert-State {
    try {
        Invoke-Helper @('verify', '--base-url', $hostUrl, '--state-file', $stateFile)
    }
    catch {
        Show-Log $script:hostLog
        throw
    }
}

$failure = $null
try {
    New-Item -ItemType Directory -Path $temp -Force | Out-Null

    Write-Host 'upgrade-rollback: building package A and B'
    $packageA = Invoke-ChildPowerShell -ScriptPath (Join-Path $PSScriptRoot 'package.ps1') `
        -Arguments @('-Runtime', $runtime, '-PythonRuntime', $pythonRuntimeRoot, '-Version', $versionA, '-Output', 'dist')
    if ($packageA.ExitCode -ne 0) {
        Write-Host $packageA.Output
        Fail "package A build failed with exit code $($packageA.ExitCode)."
    }
    $packageB = Invoke-ChildPowerShell -ScriptPath (Join-Path $PSScriptRoot 'package.ps1') `
        -Arguments @('-Runtime', $runtime, '-PythonRuntime', $pythonRuntimeRoot, '-Version', $versionB, '-Output', 'dist')
    if ($packageB.ExitCode -ne 0) {
        Write-Host $packageB.Output
        Fail "package B build failed with exit code $($packageB.ExitCode)."
    }
    if (-not (Test-Path -LiteralPath $archiveA -PathType Leaf)) {
        Fail "package A was not written to '$archiveA'."
    }
    if (-not (Test-Path -LiteralPath $archiveB -PathType Leaf)) {
        Fail "package B was not written to '$archiveB'."
    }

    Write-Host 'upgrade-rollback: unpacking and installing A'
    $packageDirA = Join-Path $temp 'pkg-a'
    $packageDirB = Join-Path $temp 'pkg-b'
    Expand-Archive -LiteralPath $archiveA -DestinationPath $packageDirA -Force
    Expand-Archive -LiteralPath $archiveB -DestinationPath $packageDirB -Force
    $installerA = Join-Path $packageDirA 'install.ps1'
    $installerB = Join-Path $packageDirB 'install.ps1'
    if (-not (Test-Path -LiteralPath $installerA -PathType Leaf)) {
        Fail 'package A has no install.ps1.'
    }
    if (-not (Test-Path -LiteralPath $installerB -PathType Leaf)) {
        Fail 'package B has no install.ps1.'
    }
    $installA = Invoke-ChildPowerShell -ScriptPath $installerA `
        -Arguments @('-Package', $archiveA, '-Root', $installRoot, '-NoStart')
    if ($installA.ExitCode -ne 0) {
        Write-Host $installA.Output
        Fail "installing package A failed with exit code $($installA.ExitCode)."
    }
    Assert-CurrentVersion $versionA

    $legacyWorkflow = Join-Path $installRoot "versions/$versionA/workflows/$legacyName"
    New-Item -ItemType Directory -Path (Join-Path $legacyWorkflow 'models') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $legacyWorkflow 'workflow.yaml') -Value $legacyMarker -Encoding Ascii
    Set-Content -LiteralPath (Join-Path $legacyWorkflow 'models/brief.yaml') -Value "legacy model $versionA" -Encoding Ascii
    Set-Content -LiteralPath $sentinelFile -Value "upgrade sentinel $versionA" -Encoding Ascii

    Write-Host 'upgrade-rollback: starting A and seeding representative data'
    Start-Stub '1.1.0'
    Start-Host 'a-seed'
    Invoke-Helper @('check-readiness', '--base-url', $hostUrl, '--expect', 'ok', '--timeout', '30')
    Invoke-Helper @('seed', '--base-url', $hostUrl, '--state-file', $stateFile)
    Assert-State
    Stop-Host

    Write-Host 'upgrade-rollback: upgrading to B'
    $installB = Invoke-ChildPowerShell -ScriptPath $installerB `
        -Arguments @('-Package', $archiveB, '-Root', $installRoot, '-NoStart')
    if ($installB.ExitCode -ne 0) {
        Write-Host $installB.Output
        Fail "upgrading to package B failed with exit code $($installB.ExitCode)."
    }
    Write-Host $installB.Output
    if ($installB.Output -notmatch [regex]::Escape("preserved legacy workflow: $legacyName")) {
        Fail 'upgrade did not report preserving the legacy workflow.'
    }
    Assert-CurrentVersion $versionB
    Assert-Sentinel
    $legacyInB = Join-Path $installRoot "versions/$versionB/workflows/$legacyName"
    if (-not (Test-Path -LiteralPath (Join-Path $legacyInB 'workflow.yaml') -PathType Leaf)) {
        Fail 'the legacy workflow is missing from B.'
    }
    if ((Get-Content -LiteralPath (Join-Path $legacyInB 'workflow.yaml') -Raw).Trim() -ne $legacyMarker) {
        Fail 'the legacy workflow content changed in B.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $legacyInB 'models/brief.yaml') -PathType Leaf)) {
        Fail 'the legacy workflow models are missing from B.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $installRoot "versions/$versionA/workflows/$legacyName/workflow.yaml") -PathType Leaf)) {
        Fail 'the legacy workflow was removed from A.'
    }

    Write-Host 'upgrade-rollback: starting B and verifying data'
    Start-Host 'b-verify'
    Invoke-Helper @('check-readiness', '--base-url', $hostUrl, '--expect', 'ok', '--timeout', '30')
    Assert-State
    Stop-Host

    Write-Host 'upgrade-rollback: checking failed upgrades keep B usable'
    $badPackage = Join-Path $temp 'bad-package'
    New-Item -ItemType Directory -Path (Join-Path $badPackage 'workflows') -Force | Out-Null
    $badInstall = Invoke-ChildPowerShell -ScriptPath $installerB `
        -Arguments @('-Package', $badPackage, '-Root', $installRoot, '-NoStart')
    if ($badInstall.ExitCode -eq 0) {
        Fail 'installing a package without VERSION succeeded.'
    }
    if ($badInstall.Output -notmatch 'no VERSION file') {
        Fail 'the failed install did not report the missing VERSION file.'
    }
    Assert-CurrentVersion $versionB
    Assert-Sentinel

    $repeatInstall = Invoke-ChildPowerShell -ScriptPath $installerB `
        -Arguments @('-Package', $archiveB, '-Root', $installRoot, '-NoStart')
    if ($repeatInstall.ExitCode -eq 0) {
        Fail 'installing an existing version succeeded.'
    }
    if ($repeatInstall.Output -notmatch 'already installed') {
        Fail 'the repeated install did not report that the version is already installed.'
    }
    Assert-CurrentVersion $versionB
    Assert-Sentinel
    Start-Host 'b-after-failed-upgrade'
    Assert-State
    Stop-Host

    Write-Host 'upgrade-rollback: rolling back to A'
    $installedInstallerB = Join-Path $installRoot "versions/$versionB/install.ps1"
    $rollback = Invoke-ChildPowerShell -ScriptPath $installedInstallerB `
        -Arguments @('-Rollback', '-Root', $installRoot, '-NoStart')
    if ($rollback.ExitCode -ne 0) {
        Write-Host $rollback.Output
        Fail "rollback failed with exit code $($rollback.ExitCode)."
    }
    Assert-CurrentVersion $versionA
    Assert-Sentinel
    if (-not (Test-Path -LiteralPath (Join-Path $installRoot "versions/$versionA/workflows/$legacyName/workflow.yaml") -PathType Leaf)) {
        Fail 'the legacy workflow is missing from A after rollback.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $installRoot "versions/$versionB") -PathType Container)) {
        Fail 'the B version folder was removed by rollback.'
    }
    Start-Host 'a-rollback'
    Invoke-Helper @('check-readiness', '--base-url', $hostUrl, '--expect', 'ok', '--timeout', '30')
    Assert-State
    Stop-Host

    Write-Host 'upgrade-rollback: checking the runtime step-contract mismatch message'
    Stop-Stub
    Start-Stub '9.9.9'
    Start-Host 'a-contract-mismatch'
    Invoke-Helper @('check-readiness', '--base-url', $hostUrl, '--expect', 'mismatch', '--timeout', '30')
    Stop-Host
    Stop-Stub

    Assert-Sentinel
    Write-Host 'upgrade-rollback: ok (install A, data, upgrade B, failed upgrade, rollback A, contract mismatch)'
}
catch {
    $failure = $_.Exception.Message
}
finally {
    Stop-Host
    Stop-Stub
    Remove-Item Env:\STORYFORGE__INFERENCE__BASEADDRESS -ErrorAction SilentlyContinue
    if ($Keep) {
        Write-Host "upgrade-rollback: kept temporary root $temp"
    }
    else {
        Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $stageA -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $stageB -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $archiveA -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $archiveB -Force -ErrorAction SilentlyContinue
    }
}

if ($failure) {
    Write-Host $failure -ForegroundColor Red
    exit 2
}
exit 0
