"""Administrative CLI for the runtime secret vault.

Passphrases are read from ``STORYFORGE_VAULT_PASSPHRASE`` or an owner-only
passphrase file. They are never accepted as command-line arguments and are
never printed.
"""

from __future__ import annotations

import argparse
import os
import stat
import sys
from collections.abc import Sequence
from pathlib import Path

from .vault import SecretVault, SecretVaultError

PASSPHRASE_ENV = "STORYFORGE_VAULT_PASSPHRASE"


def _read_passphrase(path: str | None) -> str:
    if path is not None:
        candidate = Path(path).expanduser()
        try:
            info = os.lstat(candidate)
        except OSError as exc:
            raise ValueError("the passphrase file could not be read") from exc
        if stat.S_ISLNK(info.st_mode):
            raise ValueError("the passphrase file must not be a symbolic link")
        if not stat.S_ISREG(info.st_mode):
            raise ValueError("the passphrase file must be a regular file")
        if os.name != "nt" and (info.st_mode & 0o077) != 0:
            raise ValueError("the passphrase file must be owner-only (0600)")
        try:
            text = candidate.read_text(encoding="utf-8")
        except OSError as exc:
            raise ValueError("the passphrase file could not be read") from exc
        return text.rstrip("\r\n")
    value = os.environ.get(PASSPHRASE_ENV)
    if not value:
        raise ValueError(
            f"set {PASSPHRASE_ENV} or pass --passphrase-file"
        )
    return value


def _build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="vault",
        description="Export, import or rotate the runtime secret vault.",
    )
    subparsers = parser.add_subparsers(dest="command", required=True)

    export = subparsers.add_parser("export")
    export.add_argument("--database", required=True)
    export.add_argument("--to", required=True, dest="destination")
    export.add_argument("--passphrase-file", dest="passphrase_file")

    restore = subparsers.add_parser("import")
    restore.add_argument("--database", required=True)
    restore.add_argument("--from", required=True, dest="source")
    restore.add_argument("--replace", action="store_true")
    restore.add_argument("--passphrase-file", dest="passphrase_file")

    rotate = subparsers.add_parser("rotate")
    rotate.add_argument("--database", required=True)
    rotate.add_argument("--discard-previous", action="store_true")

    return parser


def main(argv: Sequence[str] | None = None) -> int:
    parser = _build_parser()
    args = parser.parse_args(argv)
    try:
        vault = SecretVault(args.database)
        if args.command == "export":
            phrase = _read_passphrase(args.passphrase_file)
            vault.export_protected(phrase, args.destination)
            print("vault export: written")
            return 0
        if args.command == "import":
            phrase = _read_passphrase(args.passphrase_file)
            revision = vault.import_protected(
                phrase, args.source, replace=args.replace
            )
            print(f"vault import: revision {revision}")
            return 0
        if args.command == "rotate":
            revision = vault.rotate_key()
            discarded = (
                vault.discard_previous_key() if args.discard_previous else False
            )
            message = f"vault rotate: revision {revision}"
            if discarded:
                message += "; previous key removed"
            print(message)
            return 0
        raise ValueError("unknown vault command")
    except (SecretVaultError, ValueError, OSError) as exc:
        print(f"vault: {exc}", file=sys.stderr)
        return 3


if __name__ == "__main__":
    raise SystemExit(main())
