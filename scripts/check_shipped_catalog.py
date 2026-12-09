"""Fail when the installed package ships a wrong integration catalog.

    python scripts/check_shipped_catalog.py

Run this with the installed wheel on ``sys.path``; the ``Package build`` job
does. It compares the installed catalog with the repository ``integrations/``
directory and loads every definition, so a wheel built without the definitions,
with a stale copy or with an unreadable file cannot pass.
"""

from __future__ import annotations

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SOURCE_CATALOG = ROOT / "integrations"

from inference.integrations import (  # noqa: E402
    KNOWN_ADAPTERS,
    ShippedCatalogMissing,
    load_catalog,
    shipped_catalog,
)


def _files(root: Path) -> set[str]:
    return {
        path.relative_to(root).as_posix()
        for path in root.rglob("*")
        if path.is_file()
    }


def main() -> int:
    try:
        installed = shipped_catalog()
    except ShippedCatalogMissing as error:
        print(error, file=sys.stderr)
        return 1
    if not SOURCE_CATALOG.is_dir():
        print(f"no source catalog at {SOURCE_CATALOG}", file=sys.stderr)
        return 1

    expected = _files(SOURCE_CATALOG)
    actual = _files(installed)
    if expected != actual:
        missing = sorted(expected - actual)
        extra = sorted(actual - expected)
        print(
            f"{installed} does not match {SOURCE_CATALOG}: "
            f"missing={missing} extra={extra}",
            file=sys.stderr,
        )
        return 1

    catalog = load_catalog(installed, adapters=KNOWN_ADAPTERS)
    if not catalog.entries:
        print(f"{installed} has no definitions", file=sys.stderr)
        return 1

    print(f"{len(catalog.entries)} definitions from {len(actual)} files in {installed}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
