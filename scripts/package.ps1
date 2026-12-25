# Build one folder distribution of the StoryForge host.
#
# The package is:
#   app/        self-contained .NET host (no .NET install needed), including the
#               Playwright driver and pinned Chromium headless shell under
#               app/playwright-browsers
#   ui/         built React UI
#   workflows/  default workflow packages (archive/ is intentionally excluded)
#   python/     Python runtime supplied by the caller
#   supply-chain/ generated SBOM and licence evidence, when dist/supply-chain exists
#   VERSION
#   install.sh, install.ps1
#
# Usage:
#   powershell -File scripts/package.ps1 -Runtime win-x64 `
#     -PythonRuntime C:\Python311 [-Version 1.0.0] [-Output dist] [-DryRun]
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('win-x64', 'linux-x64')]
    [string]$Runtime,

    [Parameter(Mandatory = $true)]
    [string]$PythonRuntime,

    [string]$Output = 'dist',
    [string]$Version,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

function Stop-Package {
    param([string]$Message)
    Write-Host "package: $Message" -ForegroundColor Red
    exit 2
}

$signingKey = $env:STORYFORGE_RELEASE_SIGNING_KEY_FILE
$signPfx = $env:STORYFORGE_SIGN_CERT_PFX
$signPfxPassword = $env:STORYFORGE_SIGN_CERT_PASSWORD
if ($signingKey -and -not (Test-Path -LiteralPath $signingKey -PathType Leaf)) {
    Stop-Package 'STORYFORGE_RELEASE_SIGNING_KEY_FILE does not point to a private key file.'
}
if ($signPfx) {
    if (-not (Test-Path -LiteralPath $signPfx -PathType Leaf)) {
        Stop-Package 'STORYFORGE_SIGN_CERT_PFX does not point to a PFX file.'
    }
    if (-not $signPfxPassword) {
        Stop-Package 'STORYFORGE_SIGN_CERT_PASSWORD is required when STORYFORGE_SIGN_CERT_PFX is set.'
    }
}

if (-not (Test-Path -LiteralPath $PythonRuntime -PathType Container)) {
    Stop-Package "the Python runtime '$PythonRuntime' is not a directory."
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$uiIndex = Join-Path $repoRoot 'ui/dist/index.html'
$workflows = Join-Path $repoRoot 'workflows'
$project = Join-Path $repoRoot 'dotnet/src/StoryForge.App/StoryForge.App.csproj'

if (-not (Test-Path -LiteralPath $uiIndex -PathType Leaf)) {
    Stop-Package "the UI build is missing. Run 'cd ui; npm ci; npm run build' first."
}
if (-not (Test-Path -LiteralPath $workflows -PathType Container)) {
    Stop-Package 'the workflows directory is missing.'
}
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    Stop-Package 'the host project is missing.'
}

if (-not $Version) {
    $text = Get-Content -LiteralPath $project -Raw
    if ($text -match '<Version>\s*([^<\s]+)\s*</Version>') {
        $Version = $Matches[1]
    }
    else {
        $Version = '1.0.0'
    }
}

if ($Version -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$') {
    Stop-Package "invalid version '$Version'. Use letters, digits, dot, dash or underscore."
}

$stage = Join-Path $repoRoot "$Output/storyforge-$Version-$Runtime"
$archive = Join-Path $repoRoot "$Output/storyforge-$Version-$Runtime.zip"

if ($DryRun) {
    Write-Host "package: $stage"
    Write-Host "archive: $archive"
    Write-Host "runtime: $Runtime"
    Write-Host "version: $Version"
    Write-Host "python:  $PythonRuntime"
    exit 0
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Stop-Package 'dotnet is not on PATH.'
}
if ($Runtime -ne 'win-x64') {
    Stop-Package 'package.ps1 builds win-x64 packages. Run package.sh on Linux for linux-x64.'
}

if (Test-Path -LiteralPath $stage) {
    Remove-Item -LiteralPath $stage -Recurse -Force
}
New-Item -ItemType Directory -Path (Join-Path $stage 'app') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage 'ui') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage 'workflows') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage 'python') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $repoRoot $Output) -Force | Out-Null

# A runtime-specific publish needs RID packages the repository lock file does
# not carry, and writing them back would break a plain locked build. The
# UsePublishLockFile property points each project at a lock under obj/, so the
# checked-in locks stay untouched and CI can still build with locked mode on.
# Run from dotnet/ so MSBuild resolves the SDK pinned in global.json, not the
# newest SDK on the machine.
Push-Location (Join-Path $repoRoot 'dotnet')
try {
    Write-Host "sdk: $(& dotnet --version)"
    & dotnet publish 'src/StoryForge.App' `
        --configuration Release `
        --runtime $Runtime `
        --self-contained true `
        --output (Join-Path $stage 'app') `
        -p:UsePublishLockFile=true `
        -p:RestoreLockedMode=false
    $publishCode = $LASTEXITCODE
}
finally {
    Pop-Location
}
if ($publishCode -ne 0) {
    Stop-Package "dotnet publish failed with exit code $publishCode."
}

Copy-Item -Path (Join-Path $repoRoot 'ui/dist/*') -Destination (Join-Path $stage 'ui') -Recurse -Force
# Copy only default packages. Archived packages under archive/workflows/ are
# excluded from the default distribution (issue #989).
Copy-Item -Path (Join-Path $workflows '*') -Destination (Join-Path $stage 'workflows') -Recurse -Force
# Bundle the pinned Chromium headless shell next to the Playwright driver so the
# packaged host does not depend on the UI test browser cache or a machine-wide
# Playwright install. The browser revision comes from the locked Playwright
# package; --only-shell avoids the full Chromium distribution.
$browsers = Join-Path $stage 'app/playwright-browsers'
$driverNode = Join-Path $stage 'app/.playwright/node/win32_x64/node.exe'
$driverCli = Join-Path $stage 'app/.playwright/package/cli.js'
if (-not (Test-Path -LiteralPath $driverNode -PathType Leaf)) {
    Stop-Package 'the published app is missing .playwright/node/win32_x64/node.exe.'
}
if (-not (Test-Path -LiteralPath $driverCli -PathType Leaf)) {
    Stop-Package 'the published app is missing .playwright/package/cli.js.'
}
$savedBrowsers = $env:PLAYWRIGHT_BROWSERS_PATH
$env:PLAYWRIGHT_BROWSERS_PATH = $browsers
$browserCode = 1
try {
    & $driverNode $driverCli install --only-shell chromium
    $browserCode = $LASTEXITCODE
}
finally {
    if ($null -eq $savedBrowsers) {
        Remove-Item Env:\PLAYWRIGHT_BROWSERS_PATH -ErrorAction SilentlyContinue
    }
    else {
        $env:PLAYWRIGHT_BROWSERS_PATH = $savedBrowsers
    }
}
if ($browserCode -ne 0) {
    Stop-Package "Playwright Chromium headless shell install failed with exit code $browserCode."
}
$browserDir = Join-Path $browsers 'chromium_headless_shell-1260'
$browserExe = Join-Path $browserDir 'chrome-headless-shell-win64/chrome-headless-shell.exe'
$chromiumLicence = Join-Path $browserDir 'chrome-headless-shell-win64/LICENSE.headless_shell'
if (-not (Test-Path -LiteralPath $browserExe -PathType Leaf)) {
    Stop-Package 'the packaged Playwright browser is missing chrome-headless-shell.exe.'
}
foreach ($requiredNotice in @(
    $chromiumLicence,
    (Join-Path $stage 'app/.playwright/package/LICENSE'),
    (Join-Path $stage 'app/.playwright/package/NOTICE'),
    (Join-Path $stage 'app/.playwright/package/ThirdPartyNotices.txt'),
    (Join-Path $stage 'app/.playwright/node/LICENSE')
)) {
    if (-not (Test-Path -LiteralPath $requiredNotice -PathType Leaf)) {
        Stop-Package "the packaged Playwright browser is missing notice '$requiredNotice'."
    }
}
$browserHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $browserExe).Hash.ToLowerInvariant()
$evidenceTemplate = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'pdf-browser-evidence.template.json') -Raw
$browserEvidence = $evidenceTemplate.Replace(
    '__BROWSER_EXECUTABLE__',
    'chromium_headless_shell-1260/chrome-headless-shell-win64/chrome-headless-shell.exe').Replace(
    '__BROWSER_SHA256__',
    $browserHash).Replace(
    '__CHROMIUM_LICENCE__',
    'chromium_headless_shell-1260/chrome-headless-shell-win64/LICENSE.headless_shell')
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $browsers 'pdf-browser-evidence.json'), $browserEvidence, $utf8NoBom)

Copy-Item -Path (Join-Path $PythonRuntime '*') -Destination (Join-Path $stage 'python') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install.ps1') -Destination $stage
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install.sh') -Destination $stage
Set-Content -LiteralPath (Join-Path $stage 'VERSION') -Value $Version -NoNewline
Add-Content -LiteralPath (Join-Path $stage 'VERSION') -Value "`n"

$authenticodeSigned = $false
if ($signPfx) {
    try {
        $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet
        $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
            $signPfx,
            $signPfxPassword,
            $flags
        )
        if (-not $cert.HasPrivateKey) {
            throw 'the PFX does not contain a private key.'
        }
        $exe = Join-Path $stage 'app/StoryForge.App.exe'
        $signParameters = @{ FilePath = $exe; Certificate = $cert }
        if ($env:STORYFORGE_SIGN_TIMESTAMP_URL) {
            $signParameters.TimestampServer = $env:STORYFORGE_SIGN_TIMESTAMP_URL
        }
        $signature = Set-AuthenticodeSignature @signParameters
        if ($signature.Status -eq 'NotSigned' -or $null -eq $signature.SignerCertificate) {
            throw 'Authenticode signing did not produce a signer certificate.'
        }
        $authenticodeSigned = $true
    }
    catch {
        Stop-Package "Windows Authenticode signing failed: $($_.Exception.Message)"
    }
}

$signingLines = @()
if ($signingKey -or $authenticodeSigned) {
    $signingLines += 'status: signed'
}
else {
    $signingLines += 'status: unsigned-local-build'
    $signingLines += 'note: local build without a release signing key or signing certificate'
}
if ($authenticodeSigned) {
    $signingLines += 'authenticode: windows-authenticode'
}
if ($signingKey) {
    $signingLines += 'signature: detached-ecdsa-p256'
}
Set-Content -LiteralPath (Join-Path $stage 'SIGNING.txt') -Value ($signingLines -join "`n")

$evidence = Join-Path $repoRoot 'dist/supply-chain'
if (Test-Path -LiteralPath $evidence -PathType Container) {
    $evidenceStage = Join-Path $stage 'supply-chain'
    New-Item -ItemType Directory -Path $evidenceStage -Force | Out-Null
    foreach ($name in @('sbom.cdx.json', 'licence-inventory.json', 'licence-inventory.md')) {
        $source = Join-Path $evidence $name
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
            Stop-Package "supply-chain evidence is incomplete: missing $name"
        }
        Copy-Item -LiteralPath $source -Destination (Join-Path $evidenceStage $name) -Force
    }
}

. (Join-Path $PSScriptRoot 'package-archive.ps1')
try {
    Compress-PackageArchive -Source $stage -Destination $archive -MaxAttempts 3 -RetryDelaySeconds 2
}
catch {
    Stop-Package "failed to create the package archive after 3 attempts: $($_.Exception.Message)"
}
if (Test-Path -LiteralPath $evidence -PathType Container) {
    $stageName = "storyforge-$Version-$Runtime"
    $checksumFile = Join-Path $repoRoot "$Output/$stageName.zip.sha256"
    $files = @(
        @{ Path = $archive; Name = "$stageName.zip" }
        @{ Path = (Join-Path $stage 'supply-chain/sbom.cdx.json'); Name = "$stageName/supply-chain/sbom.cdx.json" }
        @{ Path = (Join-Path $stage 'supply-chain/licence-inventory.json'); Name = "$stageName/supply-chain/licence-inventory.json" }
        @{ Path = (Join-Path $stage 'supply-chain/licence-inventory.md'); Name = "$stageName/supply-chain/licence-inventory.md" }
    )
    $lines = foreach ($item in $files) {
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $item.Path).Hash.ToLowerInvariant()
        "$hash  $($item.Name)"
    }
    Set-Content -LiteralPath $checksumFile -Value $lines
}
if ($signingKey) {
    $python = $env:STORYFORGE_SIGN_PYTHON
    if (-not $python) {
        foreach ($name in @('python3', 'python')) {
            $found = Get-Command $name -ErrorAction SilentlyContinue
            if ($found) {
                $python = $found.Source
                break
            }
        }
    }
    if (-not $python) {
        Remove-Item -LiteralPath $archive, "$archive.sig" -Force -ErrorAction SilentlyContinue
        Stop-Package 'signing was requested but no Python interpreter was found; set STORYFORGE_SIGN_PYTHON.'
    }
    & $python (Join-Path $PSScriptRoot 'sign_release.py') sign `
        --key $signingKey `
        --file $archive `
        --signature "$archive.sig"
    if ($LASTEXITCODE -ne 0) {
        Remove-Item -LiteralPath $archive, "$archive.sig" -Force -ErrorAction SilentlyContinue
        Stop-Package 'release archive signing failed.'
    }
    Write-Host "signing: signed $archive (detached ECDSA P-256 signature: $archive.sig)"
}
else {
    Write-Host 'signing: unsigned local build (no release signing key supplied)'
}
Write-Host "package: $archive"
Write-Host "folder:  $stage"
