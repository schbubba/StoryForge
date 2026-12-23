"""Release signing and verification helpers reject tampered artifacts and metadata."""

from __future__ import annotations

import hashlib
import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "scripts"


def _run(script: str, *args: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(SCRIPTS / script), *args],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=False,
    )


def _keygen(tmp_path: Path) -> tuple[Path, Path]:
    private = tmp_path / "signing-key.pem"
    public = tmp_path / "signing-key.pub.pem"
    completed = _run(
        "sign_release.py",
        "keygen",
        "--private-key",
        str(private),
        "--public-key",
        str(public),
    )
    assert completed.returncode == 0, completed.stdout + completed.stderr
    assert "PRIVATE KEY" not in completed.stdout + completed.stderr
    return private, public


def test_signing_round_trip_and_tamper_rejection(tmp_path: Path) -> None:
    private, public = _keygen(tmp_path)
    artifact = tmp_path / "storyforge-1.0.0-linux-x64.tar.gz"
    artifact.write_bytes(b"release artifact bytes")
    signature = tmp_path / (artifact.name + ".sig")

    signed = _run(
        "sign_release.py",
        "sign",
        "--key",
        str(private),
        "--file",
        str(artifact),
        "--signature",
        str(signature),
    )
    assert signed.returncode == 0, signed.stdout + signed.stderr
    assert signature.is_file()
    verified = _run(
        "sign_release.py",
        "verify",
        "--public-key",
        str(public),
        "--file",
        str(artifact),
        "--signature",
        str(signature),
    )
    assert verified.returncode == 0, verified.stdout + verified.stderr

    artifact.write_bytes(b"tampered artifact bytes")
    rejected = _run(
        "sign_release.py",
        "verify",
        "--public-key",
        str(public),
        "--file",
        str(artifact),
        "--signature",
        str(signature),
    )
    assert rejected.returncode == 2
    assert "signature verification failed" in rejected.stderr.lower()


def test_metadata_and_artifact_verification_rejects_tampering(tmp_path: Path) -> None:
    private, public = _keygen(tmp_path)
    artifact = tmp_path / "storyforge-1.0.0-win-x64.zip"
    artifact.write_bytes(b"windows package bytes")
    artifact_signature = tmp_path / (artifact.name + ".sig")
    assert (
        _run(
            "sign_release.py",
            "sign",
            "--key",
            str(private),
            "--file",
            str(artifact),
            "--signature",
            str(artifact_signature),
        ).returncode
        == 0
    )
    metadata = tmp_path / "release-metadata.json"
    metadata.write_text(
        json.dumps(
            {
                "version": "1.0.0",
                "channel": "stable",
                "publishedAt": "2026-12-23T00:00:00Z",
                "artifacts": [
                    {
                        "runtime": "win-x64",
                        "name": artifact.name,
                        "sha256": hashlib.sha256(artifact.read_bytes()).hexdigest(),
                    }
                ],
            }
        ),
        encoding="utf-8",
    )
    metadata_signature = tmp_path / (metadata.name + ".sig")
    assert (
        _run(
            "sign_release.py",
            "sign",
            "--key",
            str(private),
            "--file",
            str(metadata),
            "--signature",
            str(metadata_signature),
        ).returncode
        == 0
    )

    verified = _run(
        "verify_release.py",
        "--public-key",
        str(public),
        "--metadata",
        str(metadata),
        "--metadata-signature",
        str(metadata_signature),
        "--artifact",
        str(artifact),
        "--signature",
        str(artifact_signature),
    )
    assert verified.returncode == 0, verified.stdout + verified.stderr

    # A changed metadata document must be rejected even if its signature is valid bytes.
    tampered_metadata = tmp_path / "tampered-metadata.json"
    tampered_metadata.write_text(
        metadata.read_text(encoding="utf-8").replace("1.0.0", "9.9.9"),
        encoding="utf-8",
    )
    rejected_metadata = _run(
        "verify_release.py",
        "--public-key",
        str(public),
        "--metadata",
        str(tampered_metadata),
        "--metadata-signature",
        str(metadata_signature),
    )
    assert rejected_metadata.returncode == 2
    assert "signature verification failed" in rejected_metadata.stderr.lower()

    # A changed artifact must fail both the detached signature and hash checks.
    tampered_artifact = tmp_path / "tampered.zip"
    tampered_artifact.write_bytes(b"tampered package bytes")
    tampered_signature = tmp_path / (tampered_artifact.name + ".sig")
    assert (
        _run(
            "sign_release.py",
            "sign",
            "--key",
            str(private),
            "--file",
            str(tampered_artifact),
            "--signature",
            str(tampered_signature),
        ).returncode
        == 0
    )
    rejected_hash = _run(
        "verify_release.py",
        "--public-key",
        str(public),
        "--metadata",
        str(metadata),
        "--metadata-signature",
        str(metadata_signature),
        "--artifact",
        str(artifact),
        "--signature",
        str(tampered_signature),
    )
    assert rejected_hash.returncode == 2
    assert "signature verification failed" in rejected_hash.stderr.lower()

    # A different artifact with its own valid signature must still fail the
    # signed metadata hash check.
    extra = tmp_path / "extra-artifact.zip"
    extra.write_bytes(b"another package")
    extra_signature = tmp_path / (extra.name + ".sig")
    assert (
        _run(
            "sign_release.py",
            "sign",
            "--key",
            str(private),
            "--file",
            str(extra),
            "--signature",
            str(extra_signature),
        ).returncode
        == 0
    )
    rejected_metadata_hash = _run(
        "verify_release.py",
        "--public-key",
        str(public),
        "--metadata",
        str(metadata),
        "--metadata-signature",
        str(metadata_signature),
        "--artifact",
        str(extra),
        "--signature",
        str(extra_signature),
    )
    assert rejected_metadata_hash.returncode == 2
    assert "hash verification failed" in rejected_metadata_hash.stderr.lower()


def test_package_scripts_expose_signing_hooks_and_unsigned_marker() -> None:
    bash = (SCRIPTS / "package.sh").read_text(encoding="utf-8")
    powershell = (SCRIPTS / "package.ps1").read_text(encoding="utf-8")
    for text in (bash, powershell):
        assert "STORYFORGE_RELEASE_SIGNING_KEY_FILE" in text
        assert "status: unsigned-local-build" in text
        assert "SIGNING.txt" in text
    assert "sign_release.py" in bash and "$archive.sig" in bash
    assert "sign_release.py" in powershell and "$archive.sig" in powershell
    assert "Set-AuthenticodeSignature" in powershell
    assert "STORYFORGE_SIGN_CERT_PFX" in powershell
    assert "STORYFORGE_SIGN_CERT_PASSWORD" in powershell
    assert "STORYFORGE_SIGN_CERT_PFX" not in bash


def test_keygen_refuses_to_overwrite_without_force(tmp_path: Path) -> None:
    private, public = _keygen(tmp_path)
    again = _run(
        "sign_release.py",
        "keygen",
        "--private-key",
        str(private),
        "--public-key",
        str(public),
    )
    assert again.returncode == 2
    assert "--force" in again.stderr
