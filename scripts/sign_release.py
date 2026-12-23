#!/usr/bin/env python3
"""Create release signing keys and detached ECDSA P-256 signatures.

The signature algorithm is ECDSA over the P-256 curve with SHA-256. The private
key is a PKCS#8 PEM file kept out of the repository; the public key is an SPKI
PEM file. A detached signature is the base64 encoding of the DER signature
written to ``<file>.sig``. Private keys and secret values are never printed.
"""

from __future__ import annotations

import argparse
import base64
import os
import stat
import sys
from pathlib import Path

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec


def _fail(message: str) -> None:
    print(f"release-signing: {message}", file=sys.stderr)
    raise SystemExit(2)


def _write_private(path: Path, data: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    flags = os.O_WRONLY | os.O_CREAT | os.O_TRUNC
    if hasattr(os, "O_NOFOLLOW"):
        flags |= os.O_NOFOLLOW
    descriptor = os.open(path, flags, 0o600)
    try:
        os.write(descriptor, data)
    finally:
        os.close(descriptor)
    if os.name != "nt":
        path.chmod(stat.S_IRUSR | stat.S_IWUSR)


def _write_public(path: Path, data: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)
    if os.name != "nt":
        path.chmod(0o644)


def _load_private(path: Path) -> ec.EllipticCurvePrivateKey:
    if not path.is_file():
        _fail("the private key file was not found.")
    try:
        key = serialization.load_pem_private_key(path.read_bytes(), password=None)
    except (OSError, ValueError, TypeError) as exc:
        _fail(f"the private key could not be read: {type(exc).__name__}.")
    if not isinstance(key, ec.EllipticCurvePrivateKey) or not isinstance(
        key.curve, ec.SECP256R1
    ):
        _fail("the private key must be an ECDSA P-256 key.")
    return key


def _load_public(path: Path) -> ec.EllipticCurvePublicKey:
    if not path.is_file():
        _fail("the public key file was not found.")
    try:
        key = serialization.load_pem_public_key(path.read_bytes())
    except (OSError, ValueError, TypeError) as exc:
        _fail(f"the public key could not be read: {type(exc).__name__}.")
    if not isinstance(key, ec.EllipticCurvePublicKey) or not isinstance(
        key.curve, ec.SECP256R1
    ):
        _fail("the public key must be an ECDSA P-256 key.")
    return key


def _sign_bytes(private_key: ec.EllipticCurvePrivateKey, data: bytes) -> str:
    signature = private_key.sign(data, ec.ECDSA(hashes.SHA256()))
    return base64.b64encode(signature).decode("ascii") + "\n"


def _verify_bytes(
    public_key: ec.EllipticCurvePublicKey, data: bytes, signature_text: str
) -> bool:
    try:
        signature = base64.b64decode(signature_text.strip(), validate=True)
    except (ValueError, TypeError):
        return False
    try:
        public_key.verify(signature, data, ec.ECDSA(hashes.SHA256()))
        return True
    except (InvalidSignature, ValueError):
        return False


def keygen(args: argparse.Namespace) -> int:
    private_path = Path(args.private_key)
    public_path = Path(args.public_key)
    if not args.force and (private_path.exists() or public_path.exists()):
        _fail("a key file already exists; pass --force to replace it.")
    private_key = ec.generate_private_key(ec.SECP256R1())
    private_pem = private_key.private_bytes(
        serialization.Encoding.PEM,
        serialization.PrivateFormat.PKCS8,
        serialization.NoEncryption(),
    )
    public_pem = private_key.public_key().public_bytes(
        serialization.Encoding.PEM,
        serialization.PublicFormat.SubjectPublicKeyInfo,
    )
    _write_private(private_path, private_pem)
    _write_public(public_path, public_pem)
    print(f"release-signing: wrote private key and public key ({public_path.name}).")
    return 0


def sign(args: argparse.Namespace) -> int:
    key = _load_private(Path(args.key))
    source = Path(args.file)
    if not source.is_file():
        _fail("the file to sign was not found.")
    signature_path = Path(args.signature)
    signature_path.parent.mkdir(parents=True, exist_ok=True)
    signature_path.write_text(_sign_bytes(key, source.read_bytes()), encoding="ascii")
    if os.name != "nt":
        signature_path.chmod(0o644)
    print(f"release-signing: signed {source.name} -> {signature_path.name}.")
    return 0


def verify(args: argparse.Namespace) -> int:
    key = _load_public(Path(args.public_key))
    source = Path(args.file)
    signature_path = Path(args.signature)
    if not source.is_file():
        _fail("the signed file was not found.")
    if not signature_path.is_file():
        _fail("the signature file was not found.")
    if not _verify_bytes(
        key, source.read_bytes(), signature_path.read_text(encoding="ascii")
    ):
        _fail("signature verification failed: the file or signature was changed.")
    print(f"release-signing: signature valid for {source.name}.")
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)

    generate = commands.add_parser("keygen", help="create a P-256 signing key pair")
    generate.add_argument("--private-key", required=True)
    generate.add_argument("--public-key", required=True)
    generate.add_argument("--force", action="store_true")
    generate.set_defaults(handler=keygen)

    signer = commands.add_parser("sign", help="write a detached signature for a file")
    signer.add_argument("--key", required=True)
    signer.add_argument("--file", required=True)
    signer.add_argument("--signature", required=True)
    signer.set_defaults(handler=sign)

    verifier = commands.add_parser("verify", help="verify a detached signature")
    verifier.add_argument("--public-key", required=True)
    verifier.add_argument("--file", required=True)
    verifier.add_argument("--signature", required=True)
    verifier.set_defaults(handler=verify)

    args = parser.parse_args(argv)
    return int(args.handler(args))


if __name__ == "__main__":
    raise SystemExit(main())
