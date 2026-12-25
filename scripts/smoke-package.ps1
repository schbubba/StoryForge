# Prove a real package runs: build, unpack, diagnose, start, load the UI,
# and run the packaged MCP gateway acceptance scenario.
#
# Usage:
#   powershell -File scripts/smoke-package.ps1 -PythonRuntime C:\Python311 [-Port 5199] [-Keep]
#
# The package is built with scripts/package.ps1, unpacked into a temporary
# directory, and started with no repository files on the path. The test fails
# if diagnostics exits non-zero, the host or inference runtime exits, the UI
# index or its main script does not load, or the MCP gateway acceptance scenario
# fails. The temporary directory and the built package are removed unless -Keep
# is given. The Python runtime must have requirements-mcp.txt and the wheel.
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
$inferenceProcess = $null
$stubProcess = $null

function Show-SmokeLog {
    param([string]$Temp)
    foreach ($name in @('inference.log', 'inference.err.log', 'stub.log', 'stub.err.log')) {
        $path = Join-Path $Temp $name
        if (Test-Path -LiteralPath $path) {
            Get-Content -LiteralPath $path | Write-Host
        }
    }
}

function Start-SmokeInference {
    param([string]$Python, [string]$Temp, [int]$InferencePort)
    $env:INFERENCE_DATABASE_PATH = Join-Path $Temp 'data/inference.db'
    $env:INFERENCE_ARTIFACT_ROOT = Join-Path $Temp 'data/inference-artifacts'
    $env:INFERENCE_LOG_LEVEL = 'WARNING'
    $process = Start-Process -FilePath $Python `
        -ArgumentList @(
            '-m',
            'uvicorn',
            'inference.main:create_app',
            '--factory',
            '--host',
            '127.0.0.1',
            '--port',
            "$InferencePort"
        ) `
        -PassThru `
        -NoNewWindow `
        -RedirectStandardOutput (Join-Path $Temp 'inference.log') `
        -RedirectStandardError (Join-Path $Temp 'inference.err.log')
    Remove-Item Env:\INFERENCE_DATABASE_PATH, Env:\INFERENCE_ARTIFACT_ROOT, Env:\INFERENCE_LOG_LEVEL -ErrorAction SilentlyContinue
    return $process
}

function Wait-SmokeInference {
    param(
        [System.Diagnostics.Process]$Process,
        [string]$Temp,
        [int]$InferencePort,
        [switch]$RequireHealthy
    )
    for ($i = 0; $i -lt 60; $i++) {
        if ($RequireHealthy) {
            & curl.exe -fsS --max-time 5 -o NUL "http://127.0.0.1:$InferencePort/v1/health" 2>$null
        }
        else {
            & curl.exe -sS --max-time 5 -o NUL "http://127.0.0.1:$InferencePort/v1/health" 2>$null
        }
        if ($LASTEXITCODE -eq 0) {
            return
        }
        if ($Process.HasExited) {
            Show-SmokeLog -Temp $Temp
            Stop-Smoke 'the inference runtime exited before it became ready.'
        }
        Start-Sleep -Seconds 1
    }
    Show-SmokeLog -Temp $Temp
    Stop-Smoke "the inference runtime did not become ready on port $InferencePort."
}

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
    foreach ($archived in @('short-drama-episode', 'short-drama-production')) {
        if (Test-Path -LiteralPath (Join-Path $temp "workflows/$archived")) {
            Stop-Smoke "the default package must not include archived story package '$archived'."
        }
    }

    Write-Host 'smoke: diagnostics'
    # Point diagnostics at the bundled runtime so the check proves the copied
    # Python runs, not one that happens to be on PATH.
    $bundledPython = Join-Path $temp 'python/python.exe'
    $env:STORYFORGE__PYTHON = $bundledPython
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

    Write-Host 'smoke: PDF renderer self-test'
    $browserDir = Join-Path $temp 'app/playwright-browsers/chromium_headless_shell-1260'
    if (-not (Test-Path -LiteralPath $browserDir -PathType Container)) {
        Stop-Smoke 'the package has no bundled Chromium headless shell.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $temp 'app/playwright-browsers/pdf-browser-evidence.json') -PathType Leaf)) {
        Stop-Smoke 'the package has no PDF browser evidence manifest.'
    }
    $pdfPath = Join-Path $temp 'pdf-selftest.pdf'
    $pdfOutput = & $exe reporting-pdf-self-test `
        --data (Join-Path $temp 'data') `
        --out $pdfPath 2>&1
    if ($LASTEXITCODE -ne 0) {
        $pdfOutput | Write-Host
        Stop-Smoke "PDF renderer self-test exited with code $LASTEXITCODE."
    }
    $pdfOutput | Write-Host
    if (-not ($pdfOutput -match 'PDF self-test passed')) {
        Stop-Smoke 'PDF renderer self-test did not report success.'
    }
    if (-not (Test-Path -LiteralPath $pdfPath -PathType Leaf) -or (Get-Item -LiteralPath $pdfPath).Length -lt 1000) {
        Stop-Smoke 'PDF renderer self-test did not write a PDF.'
    }
    $pdfHeader = [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($pdfPath), 0, 5)
    if ($pdfHeader -ne '%PDF-') {
        Stop-Smoke 'PDF renderer self-test output does not have a PDF header.'
    }

    Write-Host 'smoke: checking the MCP gateway runtime'
    & $bundledPython -c 'import inference, mcp'
    if ($LASTEXITCODE -ne 0) {
        Stop-Smoke 'the bundled Python runtime needs requirements-mcp.txt and the python-inference wheel.'
    }

    New-Item -ItemType Directory -Path (Join-Path $temp 'data') -Force | Out-Null
    $inferencePort = $Port + 1
    $stubPort = $Port + 2
    $stubDir = Join-Path $temp 'stub'
    New-Item -ItemType Directory -Path (Join-Path $stubDir 'v1') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $stubDir 'v1/models') -Value '{"object":"list","data":[]}' -Encoding Ascii -NoNewline
    Write-Host "smoke: starting the loopback provider health stub on port $stubPort"
    $stubProcess = Start-Process -FilePath $bundledPython `
        -ArgumentList @(
            '-m',
            'http.server',
            "$stubPort",
            '--bind',
            '127.0.0.1'
        ) `
        -WorkingDirectory $stubDir `
        -PassThru `
        -NoNewWindow `
        -RedirectStandardOutput (Join-Path $temp 'stub.log') `
        -RedirectStandardError (Join-Path $temp 'stub.err.log')
    $stubReady = $false
    for ($i = 0; $i -lt 30; $i++) {
        & curl.exe -fsS --max-time 3 -o NUL "http://127.0.0.1:$stubPort/v1/models" 2>$null
        if ($LASTEXITCODE -eq 0) {
            $stubReady = $true
            break
        }
        if ($stubProcess.HasExited) {
            Show-SmokeLog -Temp $temp
            Stop-Smoke 'the loopback provider health stub exited before it became ready.'
        }
        Start-Sleep -Seconds 1
    }
    if (-not $stubReady) {
        Show-SmokeLog -Temp $temp
        Stop-Smoke "the loopback provider health stub did not become ready on port $stubPort."
    }

    Write-Host "smoke: starting the inference runtime on port $inferencePort"
    $inferenceProcess = Start-SmokeInference -Python $bundledPython -Temp $temp -InferencePort $inferencePort
    Wait-SmokeInference -Process $inferenceProcess -Temp $temp -InferencePort $inferencePort

    Write-Host 'smoke: enabling the loopback provider health stub in the runtime'
    try {
        $verifyBody = @{ base_url = "http://127.0.0.1:$stubPort/v1" } | ConvertTo-Json
        Invoke-RestMethod -Method Post `
            -Uri "http://127.0.0.1:$inferencePort/v1/admin/integrations/lmstudio/verify" `
            -ContentType 'application/json' `
            -Body $verifyBody | Out-Null
        $configBody = @{
            providers = @{ lmstudio = $true }
            integration_endpoints = @{ lmstudio = "http://127.0.0.1:$stubPort/v1" }
        } | ConvertTo-Json -Depth 4
        Invoke-RestMethod -Method Put `
            -Uri "http://127.0.0.1:$inferencePort/v1/admin/config" `
            -ContentType 'application/json' `
            -Body $configBody | Out-Null
    }
    catch {
        Show-SmokeLog -Temp $temp
        Stop-Smoke 'the inference runtime could not verify or enable the loopback provider health stub.'
    }
    if (-not $inferenceProcess.HasExited) {
        Stop-Process -Id $inferenceProcess.Id -Force -ErrorAction SilentlyContinue
    }
    $inferenceProcess.WaitForExit(10000) | Out-Null
    Write-Host "smoke: restarting the inference runtime on port $inferencePort"
    $inferenceProcess = Start-SmokeInference -Python $bundledPython -Temp $temp -InferencePort $inferencePort
    Wait-SmokeInference -Process $inferenceProcess -Temp $temp -InferencePort $inferencePort -RequireHealthy

    Write-Host "smoke: starting the host on port $Port"
    $log = Join-Path $temp 'host.log'
    $env:STORYFORGE__INFERENCE__BASEADDRESS = "http://127.0.0.1:$inferencePort"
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
    Remove-Item Env:\STORYFORGE__INFERENCE__BASEADDRESS -ErrorAction SilentlyContinue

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

    Write-Host 'smoke: MCP gateway acceptance'
    & $bundledPython (Join-Path $PSScriptRoot 'mcp_smoke.py') --host-url "http://127.0.0.1:$Port"
    if ($LASTEXITCODE -ne 0) {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log | Write-Host }
        if (Test-Path -LiteralPath (Join-Path $temp 'inference.err.log')) { Get-Content -LiteralPath (Join-Path $temp 'inference.err.log') | Write-Host }
        Stop-Smoke 'the packaged MCP gateway acceptance scenario failed.'
    }
    if ($hostProcess.HasExited) {
        Stop-Smoke 'the host exited during the MCP gateway check.'
    }
    if ($inferenceProcess.HasExited) {
        Stop-Smoke 'the inference runtime exited during the MCP gateway check.'
    }

    Write-Host "smoke: ok (diagnostics, host, UI, MCP gateway; http://127.0.0.1:$Port)"
}
finally {
    if ($null -ne $hostProcess -and -not $hostProcess.HasExited) {
        Stop-Process -Id $hostProcess.Id -Force -ErrorAction SilentlyContinue
    }
    if ($null -ne $inferenceProcess -and -not $inferenceProcess.HasExited) {
        Stop-Process -Id $inferenceProcess.Id -Force -ErrorAction SilentlyContinue
    }
    if ($null -ne $stubProcess -and -not $stubProcess.HasExited) {
        Stop-Process -Id $stubProcess.Id -Force -ErrorAction SilentlyContinue
    }
    Remove-Item Env:\STORYFORGE__PYTHON, Env:\INFERENCE_DATABASE_PATH, Env:\INFERENCE_ARTIFACT_ROOT, Env:\INFERENCE_LOG_LEVEL, Env:\STORYFORGE__INFERENCE__BASEADDRESS -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
    if (-not $Keep) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
    }
}
