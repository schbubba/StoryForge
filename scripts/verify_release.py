#!/usr/bin/env python3
"""Verify signed release metadata and release artifact signatures and hashes.

Metadata is JSON with ``version``, ``channel``, ``publishedAt`` and
``artifacts`` (entries with ``runtime``, ``name`` and ``sha256``). The detached
metadata signature is a base64 DER ECDSA P-256/SHA-256 signature over the exact
metadata bytes, using the same format as ``sign_release.py``. Verification
fails with a clear error and exit code 2 when a signature or hash is invalid.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
from pathlib import Path

from sign_release import _load_public, _verify_bytes

_SHA256 = re.compile(r"^[0-9a-f]{64}$")


def _fail(message: str) -> None:
    print(f"release-verify: {message}", file=sys.stderr)
    raise SystemExit(2)


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def verify_signature(public_key_path: Path, data_path: Path, sig_path: Path) -> None:
    key = _load_public(public_key_path)
    if not data_path.is_file():
        _fail("the file to verify was not found.")
    if not sig_path.is_file():
        _fail("the signature file was not found.")
    try:
        signature_text = sig_path.read_text(encoding="ascii")
    except (OSError, UnicodeDecodeError) as exc:
        _fail(f"the signature file could not be read: {type(exc).__name__}.")
    if not _verify_bytes(key, data_path.read_bytes(), signature_text):
        _fail(
            "signature verification failed: the file or signature was changed."
        )


def verify_metadata(
    public_key_path: Path,
    metadata_path: Path,
    signature_path: Path,
) -> dict:
    verify_signature(public_key_path, metadata_path, signature_path)
    if not metadata_path.is_file():
        _fail("the release metadata was not found.")
    try:
        document = json.loads(metadata_path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        _fail(f"the release metadata is not valid JSON: {type(exc).__name__}.")
    if not isinstance(document, dict):
        _fail("the release metadata must be a JSON object.")
    version = document.get("version")
    channel = document.get("channel")
    artifacts = document.get("artifacts")
    if not isinstance(version, str) or not version.strip():
        _fail("the release metadata has no version.")
    if not isinstance(channel, str) or not channel.strip():
        _fail("the release metadata has no channel.")
    if not isinstance(artifacts, list):
        _fail("the release metadata has no artifact list.")
    for entry in artifacts:
        if not isinstance(entry, dict):
            _fail("a release artifact entry is malformed.")
        name = entry.get("name")
        digest = entry.get("sha256")
        if not isinstance(name, str) or not name.strip():
            _fail("a release artifact entry has no name.")
        if not isinstance(digest, str) or not _SHA256.fullmatch(digest.lower()):
            _fail("a release artifact entry has no valid sha256.")
    return document


def verify_artifact(
    public_key_path: Path,
    artifact_path: Path,
    signature_path: Path,
    metadata: dict | None = None,
) -> None:
    verify_signature(public_key_path, artifact_path, signature_path)
    if not artifact_path.is_file():
        _fail("the release artifact was not found.")
    digest = sha256_file(artifact_path)
    if metadata is not None:
        entries = metadata.get("artifacts", [])
        matching = [
            entry
            for entry in entries
            if isinstance(entry, dict)
            and isinstance(entry.get("sha256"), str)
            and entry["sha256"].lower() == digest
        ]
        if not matching:
            _fail(
                "artifact hash verification failed: the artifact is not in the "
                "signed release metadata."
            )
        if not any(
            entry.get("name") == artifact_path.name
            for entry in matching
            if isinstance(entry.get("name"), str)
        ):
            _fail(
                "artifact name verification failed: the signed metadata entry "
                "does not match the artifact file name."
            )
    print(f"release-verify: artifact signature valid ({artifact_path.name}, sha256 {digest}).")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--public-key", required=True)
    parser.add_argument("--artifact")
    parser.add_argument("--signature")
    parser.add_argument("--metadata")
    parser.add_argument("--metadata-signature")
    args = parser.parse_args(argv)

    public_key = Path(args.public_key)
    if not args.artifact and not args.metadata:
        _fail("pass --artifact (with --signature) and/or --metadata (with --metadata-signature).")
    metadata = None
    if args.metadata:
        if not args.metadata_signature:
            _fail("--metadata requires --metadata-signature.")
        metadata = verify_metadata(
            public_key, Path(args.metadata), Path(args.metadata_signature)
        )
        print(
            f"release-verify: metadata signature valid "
            f"(version {metadata.get('version')}, channel {metadata.get('channel')})."
        )
    if args.artifact:
        if not args.signature:
            _fail("--artifact requires --signature.")
        verify_artifact(
            public_key, Path(args.artifact), Path(args.signature), metadata
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
