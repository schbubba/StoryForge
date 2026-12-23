# Build one folder distribution of the StoryForge host.
#
# The package is:
#   app/        self-contained .NET host (no .NET install needed)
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
Copy-Item -Path (Join-Path $PythonRuntime '*') -Destination (Join-Path $stage 'python') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install.ps1') -Destination $stage
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install.sh') -Destination $stage
Set-Content -LiteralPath (Join-Path $stage 'VERSION') -Value $Version -NoNewline
Add-Content -LiteralPath (Join-Path $stage 'VERSION') -Value "`n"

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

if (Test-Path -LiteralPath $archive) {
    Remove-Item -LiteralPath $archive -Force
}
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $archive -CompressionLevel Optimal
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
Write-Host "package: $archive"
Write-Host "folder:  $stage"
