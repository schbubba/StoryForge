# Prove a real package can create and restore an encrypted full-instance backup.
#
# Usage:
#   pwsh -File scripts/full-backup-acceptance.ps1 -PythonRuntime C:\Python311 [-Port 5299] [-Keep]
#
# The script builds a real package, starts its host, seeds a project,
# organization, project file and audit events, creates an encrypted
# full-instance backup, restores it into a clean data directory, starts the
# restored host and checks the data. It also proves tampered and live-directory
# restores are refused. Temporary state and the built package are removed
# unless -Keep is given.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PythonRuntime,

    [int]$Port = 5299,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'

function Stop-Acceptance {
    param([string]$Message)
    Write-Host "full-backup-acceptance: $Message" -ForegroundColor Red
    exit 2
}

if (-not (Test-Path -LiteralPath $PythonRuntime -PathType Container)) {
    Stop-Acceptance "the Python runtime '$PythonRuntime' is not a directory."
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$version = '0.0.0-backup'
$stage = Join-Path $repoRoot "dist/storyforge-$version-win-x64"
$archive = Join-Path $repoRoot "dist/storyforge-$version-win-x64.zip"
$temp = Join-Path $env:TEMP ("storyforge-backup-acceptance-" + [guid]::NewGuid().ToString('N'))
$hostProcess = $null
$restoredProcess = $null

function Say {
    param([string]$Message)
    Write-Host "full-backup-acceptance: $Message"
}

function Start-HostProcess {
    param([string]$Exe, [string]$Data, [int]$Port, [string]$Temp, [string]$LogName)
    $log = Join-Path $Temp $LogName
    $process = Start-Process -FilePath $Exe `
        -ArgumentList @(
            'web',
            '--data', $Data,
            '--ui', (Join-Path $Temp 'pkg/ui'),
            '--workflows', (Join-Path $Temp 'pkg/workflows'),
            '--host', '127.0.0.1',
            '--port', "$Port"
        ) `
        -PassThru `
        -NoNewWindow `
        -RedirectStandardOutput $log `
        -RedirectStandardError (Join-Path $Temp "$LogName.err")
    return @{ Process = $process; Log = $log }
}

function Wait-HostReady {
    param([System.Diagnostics.Process]$Process, [string]$Log, [int]$Port)
    for ($i = 0; $i -lt 60; $i++) {
        try {
            Invoke-RestMethod -Method Get -Uri "http://127.0.0.1:$Port/api/info" -TimeoutSec 3 | Out-Null
            return
        }
        catch {
            if ($Process.HasExited) {
                if (Test-Path -LiteralPath $Log) { Get-Content -LiteralPath $Log | Write-Host }
                Stop-Acceptance "the host exited before it served http://127.0.0.1:$Port."
            }
            Start-Sleep -Seconds 1
        }
    }
    if (Test-Path -LiteralPath $Log) { Get-Content -LiteralPath $Log | Write-Host }
    Stop-Acceptance "the host did not serve http://127.0.0.1:$Port."
}

try {
    New-Item -ItemType Directory -Path $temp -Force | Out-Null

    Say 'building the package'
    & (Join-Path $PSScriptRoot 'package.ps1') `
        -Runtime win-x64 `
        -PythonRuntime $PythonRuntime `
        -Version $version `
        -Output dist
    if ($LASTEXITCODE -ne 0) {
        Stop-Acceptance "package.ps1 exited with code $LASTEXITCODE."
    }
    if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
        Stop-Acceptance "the package script did not write '$archive'."
    }

    Say 'unpacking'
    $pkg = Join-Path $temp 'pkg'
    Expand-Archive -LiteralPath $archive -DestinationPath $pkg -Force
    $exe = Join-Path $pkg 'app/StoryForge.App.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        Stop-Acceptance 'the package has no app\StoryForge.App.exe.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $pkg 'ui/index.html') -PathType Leaf)) {
        Stop-Acceptance 'the package has no ui\index.html.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $pkg 'VERSION') -PathType Leaf)) {
        Stop-Acceptance 'the package has no VERSION file.'
    }
    $py = Join-Path $pkg 'python/python.exe'
    if (-not (Test-Path -LiteralPath $py -PathType Leaf)) {
        Stop-Acceptance 'the package has no python\python.exe runtime.'
    }

    $data = Join-Path $temp 'data'
    Say "starting the package host on port $Port"
    $started = Start-HostProcess -Exe $exe -Data $data -Port $Port -Temp $temp -LogName 'host.log'
    $hostProcess = $started.Process
    Wait-HostReady -Process $hostProcess -Log $started.Log -Port $Port

    Say 'seeding project, organization, file and audit data'
    $organizationBody = @{ name = 'Acceptance organization'; description = 'Full-instance backup drill' } | ConvertTo-Json
    $organization = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$Port/api/organizations" `
        -ContentType 'application/json' -Body $organizationBody -TimeoutSec 20
    $organizationId = [string]$organization.organizationId
    if ([string]::IsNullOrWhiteSpace($organizationId)) {
        Stop-Acceptance 'organization creation returned no organizationId.'
    }
    $activeBody = @{ organizationId = $organizationId } | ConvertTo-Json
    Invoke-RestMethod -Method Put -Uri "http://127.0.0.1:$Port/api/organizations/active" `
        -ContentType 'application/json' -Body $activeBody -TimeoutSec 20 | Out-Null
    $projectBody = @{ name = 'Acceptance project'; description = 'Full-instance backup drill'; organizationId = $organizationId } | ConvertTo-Json
    Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$Port/api/projects" `
        -ContentType 'application/json' -Body $projectBody -TimeoutSec 20 | Out-Null
    $projectsDir = Join-Path $data 'projects'
    New-Item -ItemType Directory -Path $projectsDir -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $projectsDir 'acceptance-marker.txt') `
        -Value 'full-backup-acceptance-marker' -Encoding Ascii -NoNewline
    & $exe audit verify --data $data | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Stop-Acceptance 'audit verify failed before the backup.'
    }
    $originalProjects = Invoke-RestMethod -Method Get -Uri "http://127.0.0.1:$Port/api/projects" -TimeoutSec 20
    $originalNames = @($originalProjects | ForEach-Object { $_.name })
    if ($originalNames -notcontains 'Acceptance project') {
        Stop-Acceptance 'the original host did not return the seeded project.'
    }

    Stop-Process -Id $hostProcess.Id -Force -ErrorAction SilentlyContinue
    $hostProcess.WaitForExit(10000) | Out-Null
    $hostProcess = $null

    $passphraseFile = Join-Path $temp 'passphrase.txt'
    $passphrase = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    [System.IO.File]::WriteAllText($passphraseFile, $passphrase, [System.Text.Encoding]::ASCII)

    Say 'creating an encrypted full-instance backup'
    $backupDir = Join-Path $temp 'backups'
    $createdText = & $exe backup create `
        --data $data `
        --output $backupDir `
        --passphrase-file $passphraseFile `
        --json
    if ($LASTEXITCODE -ne 0) {
        Stop-Acceptance "backup create exited with code $LASTEXITCODE."
    }
    $created = $createdText | ConvertFrom-Json
    $backupId = [string]$created.backupId
    if ([string]::IsNullOrWhiteSpace($backupId)) {
        Stop-Acceptance 'the backup command returned no backupId.'
    }
    $backupArchive = Join-Path $backupDir "$backupId.sfbackup"
    if (-not (Test-Path -LiteralPath $backupArchive -PathType Leaf)) {
        Stop-Acceptance 'the backup archive was not written.'
    }
    $archiveText = [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($backupArchive))
    if ($archiveText.Contains('SQLite format 3') -or
        $archiveText.Contains('full-backup-acceptance-marker') -or
        $archiveText.Contains('Acceptance project')) {
        Stop-Acceptance 'the backup archive exposed plaintext data.'
    }

    Say 'restoring into a clean data directory'
    $restoredData = Join-Path $temp 'restored'
    $restoreText = & $exe backup restore $backupArchive `
        --data $restoredData `
        --passphrase-file $passphraseFile `
        --json
    if ($LASTEXITCODE -ne 0) {
        Stop-Acceptance "backup restore exited with code $LASTEXITCODE."
    }
    $restoredResult = $restoreText | ConvertFrom-Json
    if (-not $restoredResult.auditChainValid -or $restoredResult.filesRestored -le 0) {
        Stop-Acceptance 'the restore result was not valid.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $restoredData 'projects/acceptance-marker.txt') -PathType Leaf)) {
        Stop-Acceptance 'restored data is missing the marker file.'
    }
    & $exe audit verify --data $restoredData | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Stop-Acceptance 'audit verify failed after restore.'
    }

    $restoredPort = $Port + 3
    Say "starting the restored host on port $restoredPort"
    $restarted = Start-HostProcess -Exe $exe -Data $restoredData -Port $restoredPort -Temp $temp -LogName 'restored-host.log'
    $restoredProcess = $restarted.Process
    Wait-HostReady -Process $restoredProcess -Log $restarted.Log -Port $restoredPort
    $projects = Invoke-RestMethod -Method Get -Uri "http://127.0.0.1:$restoredPort/api/projects" -TimeoutSec 20
    $names = @($projects | ForEach-Object { $_.name })
    if ($names -notcontains 'Acceptance project') {
        Stop-Acceptance 'the restored host did not return the seeded project.'
    }
    Stop-Process -Id $restoredProcess.Id -Force -ErrorAction SilentlyContinue
    $restoredProcess.WaitForExit(10000) | Out-Null
    $restoredProcess = $null

    Say 'checking tampered and live-directory restores are refused'
    $tampered = Join-Path $temp 'tampered.sfbackup'
    $tamperedBytes = [System.IO.File]::ReadAllBytes($backupArchive)
    $tamperedBytes[$tamperedBytes.Length - 1] = $tamperedBytes[$tamperedBytes.Length - 1] -bxor 255
    [System.IO.File]::WriteAllBytes($tampered, $tamperedBytes)
    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & $exe backup restore $tampered --data (Join-Path $temp 'bad-restore') --passphrase-file $passphraseFile 2>$null | Out-Null
    $tamperExit = $LASTEXITCODE
    $ErrorActionPreference = $previousErrorAction
    if ($tamperExit -eq 0) {
        Stop-Acceptance 'a tampered full-instance backup was accepted.'
    }
    $badRestore = Join-Path $temp 'bad-restore'
    if ((Test-Path -LiteralPath $badRestore) -and @(Get-ChildItem -LiteralPath $badRestore -Force).Count -gt 0) {
        Stop-Acceptance 'a failed restore left partial data.'
    }
    $ErrorActionPreference = 'Continue'
    & $exe backup restore $backupArchive --data $restoredData --passphrase-file $passphraseFile 2>$null | Out-Null
    $liveExit = $LASTEXITCODE
    $ErrorActionPreference = $previousErrorAction
    if ($liveExit -eq 0) {
        Stop-Acceptance 'a restore over a live data directory was accepted.'
    }

    Say "ok (package backup/restore/start drill; http://127.0.0.1:$restoredPort)"
    # The expected failed restores above leave a non-zero $LASTEXITCODE; clear it
    # so CI wrapper shells do not report a failed step after a successful drill.
    exit 0
}
finally {
    if ($null -ne $hostProcess -and -not $hostProcess.HasExited) {
        Stop-Process -Id $hostProcess.Id -Force -ErrorAction SilentlyContinue
    }
    if ($null -ne $restoredProcess -and -not $restoredProcess.HasExited) {
        Stop-Process -Id $restoredProcess.Id -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
    if (-not $Keep) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
    }
}
