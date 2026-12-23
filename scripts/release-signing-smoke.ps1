# Prove release signing hooks work with ephemeral test keys on Windows: create
# a temporary code-signing certificate, build one signed package, verify the
# Authenticode executable and detached ECDSA archive signatures, reject a
# tampered copy, and check an unsigned build is clearly marked. Secrets stay in
# environment variables and temporary files and are never printed.
#
# Usage:
#   pwsh -File scripts/release-signing-smoke.ps1 -PythonRuntime C:\Python311 [-Output dist-signing-smoke] [-Keep]
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PythonRuntime,

    [string]$Output = 'dist-signing-smoke',
    [string]$Version = '0.0.0-sign-smoke',
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'

function Stop-Smoke {
    param([string]$Message)
    Write-Host "signing-smoke: $Message" -ForegroundColor Red
    exit 2
}

if (-not (Test-Path -LiteralPath $PythonRuntime -PathType Container)) {
    Stop-Smoke "the Python runtime '$PythonRuntime' is not a directory."
}

$repoRoot = Split-Path -Parent $PSScriptRoot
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
    Stop-Smoke 'no Python interpreter was found; set STORYFORGE_SIGN_PYTHON.'
}

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ("storyforge-signing-" + [guid]::NewGuid().ToString('N'))
$unsignedVersion = '0.0.0-unsigned-smoke'
$rootCertThumbprint = $null
$envNames = @(
    'STORYFORGE_RELEASE_SIGNING_KEY_FILE',
    'STORYFORGE_SIGN_CERT_PFX',
    'STORYFORGE_SIGN_CERT_PASSWORD',
    'STORYFORGE_SIGN_PYTHON',
    'STORYFORGE_SIGN_TIMESTAMP_URL'
)
$previousEnv = @{}
foreach ($name in $envNames) {
    $previousEnv[$name] = [Environment]::GetEnvironmentVariable($name)
}

function Remove-SmokeOutput {
    param([string]$VersionName)
    foreach ($suffix in @('', '.zip', '.zip.sig')) {
        $path = if ($suffix -eq '') {
            Join-Path $repoRoot "$Output/storyforge-$VersionName-win-x64"
        }
        else {
            Join-Path $repoRoot "$Output/storyforge-$VersionName-win-x64$suffix"
        }
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

try {
    New-Item -ItemType Directory -Path $temp -Force | Out-Null
    $privateKey = Join-Path $temp 'signing-key.pem'
    $publicKey = Join-Path $temp 'signing-key.pub.pem'
    & $python (Join-Path $PSScriptRoot 'sign_release.py') keygen `
        --private-key $privateKey --public-key $publicKey | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Stop-Smoke 'could not generate the ephemeral signing key pair.'
    }

    $rsa = [System.Security.Cryptography.RSA]::Create(2048)
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=StoryForge Test Signing',
        $rsa,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1
    )
    $request.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true)
    )
    $request.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature,
            $true
        )
    )
    $oids = [System.Security.Cryptography.OidCollection]::new()
    $oids.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3')) | Out-Null
    $request.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($oids, $true)
    )
    $now = [DateTimeOffset]::UtcNow
    $certificate = $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddDays(2))
    $rootCertThumbprint = $certificate.Thumbprint
    $password = 'Sf-' + [Guid]::NewGuid().ToString('N') + '-a1!'
    $pfxPath = Join-Path $temp 'code-signing.pfx'
    [System.IO.File]::WriteAllBytes(
        $pfxPath,
        $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $password)
    )

    $env:STORYFORGE_RELEASE_SIGNING_KEY_FILE = $privateKey
    $env:STORYFORGE_SIGN_CERT_PFX = $pfxPath
    $env:STORYFORGE_SIGN_CERT_PASSWORD = $password
    $env:STORYFORGE_SIGN_PYTHON = $python
    Remove-Item Env:\STORYFORGE_SIGN_TIMESTAMP_URL -ErrorAction SilentlyContinue

    Write-Host 'signing-smoke: building a signed package with ephemeral test credentials'
    & (Join-Path $PSScriptRoot 'package.ps1') `
        -Runtime win-x64 `
        -PythonRuntime $PythonRuntime `
        -Version $Version `
        -Output $Output
    if ($LASTEXITCODE -ne 0) {
        Stop-Smoke "package.ps1 exited with code $LASTEXITCODE."
    }

    $archive = Join-Path $repoRoot "$Output/storyforge-$Version-win-x64.zip"
    if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
        Stop-Smoke "the package script did not write '$archive'."
    }
    if (-not (Test-Path -LiteralPath "$archive.sig" -PathType Leaf)) {
        Stop-Smoke "the package script did not write '$archive.sig'."
    }

    $extract = Join-Path $temp 'extracted'
    Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
    $signingText = Get-Content -LiteralPath (Join-Path $extract 'SIGNING.txt') -Raw
    if ($signingText -notmatch '(?m)^status: signed$') {
        Stop-Smoke 'the signed package SIGNING.txt does not report signed.'
    }
    if ($signingText -notmatch '(?m)^authenticode: windows-authenticode$') {
        Stop-Smoke 'the signed package SIGNING.txt does not report Authenticode.'
    }
    $exe = Join-Path $extract 'app/StoryForge.App.exe'
    $authenticode = Get-AuthenticodeSignature -FilePath $exe
    # The ephemeral test certificate is self-signed and is not added to a
    # trusted root store, so Windows reports an untrusted chain for a sound
    # signature. A missing or mismatched hash is still reported as NotSigned or
    # HashMismatch and fails here; the signer must be the expected test cert.
    if ($null -eq $authenticode.SignerCertificate) {
        Stop-Smoke "the packaged host executable has no Authenticode signature ($($authenticode.Status))."
    }
    if ($authenticode.SignerCertificate.Thumbprint -ne $rootCertThumbprint) {
        Stop-Smoke 'the packaged host executable was signed by an unexpected certificate.'
    }
    if ($authenticode.Status -eq 'NotSigned' -or $authenticode.Status -eq 'HashMismatch') {
        Stop-Smoke "the packaged host executable Authenticode signature is invalid ($($authenticode.Status))."
    }
    if ($authenticode.Status -ne 'Valid' -and $authenticode.Status -ne 'UnknownError') {
        Stop-Smoke "the packaged host executable Authenticode signature is not verifiable ($($authenticode.Status))."
    }

    Write-Host 'signing-smoke: verifying the detached archive signature and metadata'
    & $python (Join-Path $PSScriptRoot 'sign_release.py') verify `
        --public-key $publicKey --file $archive --signature "$archive.sig" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Stop-Smoke 'the detached archive signature did not verify.'
    }
    $digest = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant()
    $metadata = Join-Path $temp 'release-metadata.json'
    $metadataDocument = @{
        version = $Version
        channel = 'stable'
        publishedAt = '2026-12-23T00:00:00Z'
        artifacts = @(
            @{ runtime = 'win-x64'; name = (Split-Path -Leaf $archive); sha256 = $digest }
        )
    } | ConvertTo-Json -Depth 5 -Compress
    Set-Content -LiteralPath $metadata -Value $metadataDocument -Encoding Ascii -NoNewline
    & $python (Join-Path $PSScriptRoot 'sign_release.py') sign `
        --key $privateKey --file $metadata --signature "$metadata.sig" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Stop-Smoke 'could not sign the test metadata.'
    }
    & $python (Join-Path $PSScriptRoot 'verify_release.py') `
        --public-key $publicKey `
        --metadata $metadata --metadata-signature "$metadata.sig" `
        --artifact $archive --signature "$archive.sig" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Stop-Smoke 'release metadata or artifact verification failed.'
    }

    Write-Host 'signing-smoke: checking tampered artifacts and metadata are rejected'
    $tampered = Join-Path $temp 'tampered.zip'
    Copy-Item -LiteralPath $archive -Destination $tampered
    Add-Content -LiteralPath $tampered -Value 'tampered' -Encoding Ascii
    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $python (Join-Path $PSScriptRoot 'sign_release.py') verify `
            --public-key $publicKey --file $tampered --signature "$archive.sig" 2>$null | Out-Null
        $archiveTamperExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorAction
    }
    if ($archiveTamperExit -eq 0) {
        Stop-Smoke 'a tampered archive was accepted.'
    }
    $tamperedMetadata = Join-Path $temp 'tampered-metadata.json'
    (Get-Content -LiteralPath $metadata -Raw).Replace($Version, '9.9.9') |
        Set-Content -LiteralPath $tamperedMetadata -Encoding Ascii -NoNewline
    $ErrorActionPreference = 'Continue'
    try {
        & $python (Join-Path $PSScriptRoot 'verify_release.py') `
            --public-key $publicKey `
            --metadata $tamperedMetadata --metadata-signature "$metadata.sig" 2>$null | Out-Null
        $metadataTamperExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorAction
    }
    if ($metadataTamperExit -eq 0) {
        Stop-Smoke 'tampered release metadata was accepted.'
    }

    Write-Host 'signing-smoke: building an unsigned package and checking it is marked'
    Remove-Item Env:\STORYFORGE_RELEASE_SIGNING_KEY_FILE -ErrorAction SilentlyContinue
    Remove-Item Env:\STORYFORGE_SIGN_CERT_PFX -ErrorAction SilentlyContinue
    Remove-Item Env:\STORYFORGE_SIGN_CERT_PASSWORD -ErrorAction SilentlyContinue
    Remove-Item Env:\STORYFORGE_SIGN_PYTHON -ErrorAction SilentlyContinue
    & (Join-Path $PSScriptRoot 'package.ps1') `
        -Runtime win-x64 `
        -PythonRuntime $PythonRuntime `
        -Version $unsignedVersion `
        -Output $Output | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Stop-Smoke "the unsigned package build exited with code $LASTEXITCODE."
    }
    $unsignedArchive = Join-Path $repoRoot "$Output/storyforge-$unsignedVersion-win-x64.zip"
    if (-not (Test-Path -LiteralPath $unsignedArchive -PathType Leaf)) {
        Stop-Smoke 'the unsigned package was not built.'
    }
    if (Test-Path -LiteralPath "$unsignedArchive.sig") {
        Stop-Smoke 'an unsigned package must not have a detached signature.'
    }
    $unsignedExtract = Join-Path $temp 'unsigned'
    Expand-Archive -LiteralPath $unsignedArchive -DestinationPath $unsignedExtract -Force
    $unsignedText = Get-Content -LiteralPath (Join-Path $unsignedExtract 'SIGNING.txt') -Raw
    if ($unsignedText -notmatch '(?m)^status: unsigned-local-build$') {
        Stop-Smoke 'the unsigned package is not clearly marked in SIGNING.txt.'
    }
    $unsignedSignature = Get-AuthenticodeSignature -FilePath (Join-Path $unsignedExtract 'app/StoryForge.App.exe')
    if ($unsignedSignature.Status -ne 'NotSigned') {
        Stop-Smoke 'the unsigned package host executable unexpectedly has a signature.'
    }

    Write-Host 'signing-smoke: ok (Authenticode, detached archive signature, metadata and tamper checks)'
}
finally {
    foreach ($name in $envNames) {
        [Environment]::SetEnvironmentVariable($name, $previousEnv[$name])
    }
    if (-not $Keep) {
        Remove-SmokeOutput -VersionName $Version
        Remove-SmokeOutput -VersionName $unsignedVersion
    }
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}
