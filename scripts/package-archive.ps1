# Bounded retry for the Windows package archive step. A copied Python runtime
# file can be locked briefly (for example by a scanner); clean the partial
# archive and retry instead of failing the whole package build.

function Compress-PackageArchive {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$Source,

        [Parameter(Mandatory = $true)]
        [string]$Destination,

        [int]$MaxAttempts = 3,

        [int]$RetryDelaySeconds = 2
    )

    if ($MaxAttempts -lt 1) {
        throw 'MaxAttempts must be at least 1.'
    }
    if ($RetryDelaySeconds -lt 0) {
        throw 'RetryDelaySeconds cannot be negative.'
    }

    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        try {
            if (Test-Path -LiteralPath $Destination) {
                Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
            }
            Compress-Archive -Path (Join-Path $Source '*') `
                -DestinationPath $Destination `
                -CompressionLevel Optimal
            return
        }
        catch {
            Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
            if ($attempt -ge $MaxAttempts) {
                throw
            }
            Write-Warning "package archive attempt $attempt/$MaxAttempts failed; retrying in $RetryDelaySeconds second(s): $($_.Exception.Message)"
            if ($RetryDelaySeconds -gt 0) {
                Start-Sleep -Seconds $RetryDelaySeconds
            }
        }
    }
}
