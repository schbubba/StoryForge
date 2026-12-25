# Signed release artifacts and update-check acceptance (2026-12-23)

Issue #979: signed release artifacts and a verified, opt-in update check.
Issue #979 is tracked in the external-dependency backlog; production signing
credentials remain external and this report remains the acceptance record. See
the [external-dependency backlog](../backlog/README.md).
Base commit: `45dd830` plus this branch's uncommitted changes. Host tests and
helpers ran on Windows 11 with .NET SDK 8 and Python 3.11 from the project
virtual environment. No production signing key or trusted code-signing
certificate exists in this repository.

## What was implemented

### Release signing hooks

- `scripts/sign_release.py` generates ECDSA P-256 key pairs and writes
  detached signatures. Signatures use ECDSA P-256 with SHA-256; the private key
  is PKCS#8 PEM, the public key is SPKI PEM, and the detached `.sig` file is
  base64 DER. Key generation writes the private key owner-only (0600 on Unix).
  Private key material is never printed.
- `scripts/verify_release.py` verifies detached artifact signatures, SHA-256
  hashes against signed release metadata, and the metadata signature. A changed
  metadata document, artifact file, artifact signature, or a validly signed
  artifact that is not listed in the signed metadata fails with exit code 2 and
  a clear error.
- `scripts/package.sh` signs the release archive to `<archive>.sig` when
  `STORYFORGE_RELEASE_SIGNING_KEY_FILE` points at a private key. It writes
  `SIGNING.txt` into the package with `status: signed` and
  `signature: detached-ecdsa-p256`. Without a signing key it writes
  `status: unsigned-local-build`, emits an unsigned-build status line, and does
  not write a `.sig` file.
- `scripts/package.ps1` optionally Authenticode-signs
  `app/StoryForge.App.exe` with a PFX supplied through
  `STORYFORGE_SIGN_CERT_PFX` and `STORYFORGE_SIGN_CERT_PASSWORD` environment
  variables (never command-line arguments), optionally using
  `STORYFORGE_SIGN_TIMESTAMP_URL`. It can also produce the detached archive
  signature through the same ECDSA key variable as `package.sh`. It writes
  `SIGNING.txt` with signed/unsigned status and `authenticode:
  windows-authenticode` when applicable. Certificate passwords and key material
  never enter output files or logs.
- `scripts/release-signing-smoke.sh` and `scripts/release-signing-smoke.ps1`
  build a real package with ephemeral test credentials, verify the signed
  package markers, verify the detached archive and signed metadata, reject
  tampered artifacts/metadata, and verify an unsigned build is marked unsigned
  without a signature. The Windows script also checks the Authenticode signer
  certificate and signature status on the packaged executable. It does not add
  the ephemeral test certificate to a trusted root store; a self-signed test
  certificate is expected to show an untrusted chain while the signer and hash
  checks still pass.

### Verified update check

- `dotnet/src/StoryForge.App/UpdateCheck/` holds the options, SemVer ordering,
  safe update-check exception, and `UpdateCheckService`. Configuration lives
  under `StoryForge:Update` (`MetadataUrl`, `PublicKeyPath` or `PublicKey`,
  `Channel` default `stable`, `TimeoutSeconds` default 5; environment form
  `STORYFORGE__UPDATE__METADATAURL`, `STORYFORGE__UPDATE__PUBLICKEYPATH`,
  `STORYFORGE__UPDATE__PUBLICKEY`, `STORYFORGE__UPDATE__CHANNEL`,
  `STORYFORGE__UPDATE__TIMEOUTSECONDS`).
- The service fetches the signed metadata document and its detached
  `<metadataUrl>.sig`, verifies the ECDSA P-256/SHA-256 signature over the exact
  metadata bytes before parsing, checks version and channel, and optionally
  verifies a local artifact file's SHA-256 against the signed metadata. It
  requires HTTPS except for loopback, rejects credentials/query/fragment in the
  metadata URL, disables redirects, caps response sizes, uses a bounded timeout,
  and reports offline/timeout/bad-signature/signature/configuration errors
  without key material, credentials or stack traces.
- `dotnet/src/StoryForge.App/UpdateCommand.cs` adds
  `StoryForge.App update check [--artifact <file>] [--json]`. It is opt-in and
  explicit: the host never calls the update endpoint at startup, sends no
  telemetry, and does not install anything. Exit code 0 means the check
  succeeded (whether or not an update is available); 2 is a usage error; 3 is a
  failed or unconfigured check.
- `Application.cs` dispatches `update check` and documents it in usage. The
  documented `StoryForge:Update:PublicKey` / `STORYFORGE__UPDATE__PUBLICKEY`
  setting is wired and covered by a test (with `PublicKeyPem` accepted as an
  alias).

## Verification recorded

- `../../.venv/Scripts/python.exe -m pytest -q tests/unit/test_release_signing.py`
  passed: 4 tests (signing round trip, tamper rejection, metadata/artifact hash
  rejection, package-script hooks/unsigned marker, key overwrite guard).
- `../../.venv/Scripts/python.exe -m ruff check scripts/sign_release.py
  scripts/verify_release.py tests/unit/test_release_signing.py` passed.
- `bash -n scripts/package.sh scripts/release-signing-smoke.sh` passed; both
  PowerShell scripts parse with the Windows PowerShell parser.
- `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj -c Release
  --filter FullyQualifiedName~UpdateCheckTests` passed: 10 tests (signed update
  available, up-to-date, SemVer/prerelease ordering, tampered/wrong-key/bad
  base64 signatures, channel/malformed metadata, artifact hash mismatch/missing
  file/empty artifacts, offline/timeout/URL/key configuration errors, the
  documented environment key path, CLI text/JSON output and safe errors, and
  host startup not calling or blocking on update configuration).
- Ad hoc Windows check: an ephemeral self-signed code-signing certificate signed
  a copy of the built `StoryForge.App.exe` with `Set-AuthenticodeSignature`
  using a PFX loaded with `EphemeralKeySet`; `Get-AuthenticodeSignature`
  reported the expected signer certificate fingerprint. The chain status was
  `UnknownError` only because the ephemeral test certificate was not placed in
  a trusted root store.
- `scripts/release-signing-smoke.ps1` ran locally on Windows with PowerShell
  5.1 and the project virtual environment Python: it built a real signed
  package with an ephemeral Authenticode certificate and ECDSA key, verified
  the executable's Authenticode signer/status, verified the detached archive
  signature and signed metadata, rejected tampered archive and metadata, and
  verified an unsigned package has `status: unsigned-local-build`, no `.sig`
  file and an unsigned executable. Result: passed (`signing-smoke: ok`).
- `scripts/release-signing-smoke.sh` ran locally in Git Bash (cross-publishing
  the Linux package) with the project virtual environment Python: it built a
  signed Linux package, verified the detached archive and metadata signatures,
  rejected tampered archive and metadata, and verified the unsigned build
  marker and absence of `.sig`. Result: passed (`signing-smoke: ok`).

## Not yet run here / limits

- The local signing smoke runs used a minimal placeholder Python runtime
  directory because the scripts do not start the host. The `Release signing
  smoke` CI job in `.github/workflows/ci.yml` builds the UI, installs the pinned
  Python set and runs the same scripts on Linux and Windows runners with
  ephemeral test keys/certificates.
- No production Windows Authenticode certificate, timestamp authority or
  publisher trust chain is configured. Real release signing needs those
  secrets supplied by the release owner outside the repository.
- The update check is a manual CLI command only. There is no settings UI
  status card, no background check, and no automatic or silent update/install.
  The host accepts one configured public key, so key rotation follows a
  documented configuration change rather than a key-bundle file.
- The metadata signature covers the metadata document; it does not itself
  contain a certificate chain or transparency-log proof. Operators distribute
  the public key out of band and verify the artifact hash after download.

## How to use

Generate a release key pair outside the repository (owner-only private key):

```bash
python scripts/sign_release.py keygen \
  --private-key /secure/path/storyforge-release.pem \
  --public-key /secure/path/storyforge-release.pub.pem
```

Create signed metadata after building and signing a package:

```bash
STORYFORGE_RELEASE_SIGNING_KEY_FILE=/secure/path/storyforge-release.pem \
  scripts/package.sh --runtime linux-x64 --python-runtime /opt/python-3.11

python scripts/sign_release.py sign \
  --key /secure/path/storyforge-release.pem \
  --file release-metadata.json --signature release-metadata.json.sig

python scripts/verify_release.py \
  --public-key /secure/path/storyforge-release.pub.pem \
  --metadata release-metadata.json --metadata-signature release-metadata.json.sig \
  --artifact dist/storyforge-1.0.0-linux-x64.tar.gz \
  --signature dist/storyforge-1.0.0-linux-x64.tar.gz.sig
```

Configure the host and run the explicit check:

```bash
STORYFORGE__UPDATE__METADATAURL=https://releases.example/storyforge/release-metadata.json \
STORYFORGE__UPDATE__PUBLICKEYPATH=/etc/storyforge/update-public-key.pem \
STORYFORGE__UPDATE__CHANNEL=stable \
  <root>/current/app/StoryForge.App update check \
    --artifact storyforge-1.0.0-linux-x64.tar.gz
```

Rotate keys by generating a new pair, serving metadata signed with the new key,
updating the host's configured public key, and then stopping use of the old key.
Never commit private keys or certificate passwords. Existing package smoke
tests remain unchanged and unsigned local packages stay marked
`status: unsigned-local-build` in `SIGNING.txt`.
