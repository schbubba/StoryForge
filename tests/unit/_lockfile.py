"""Parse the hashed requirement locks that CI and the runtime install from.

A lock entry is a requirement line, optionally continued across lines with a
trailing backslash; each continuation carries one ``--hash=`` value. Sharing the
parser keeps the tests reading the format the generator writes.
"""

from __future__ import annotations

from pathlib import Path


def lock_entries(path: Path) -> list[list[str]]:
    """Return each requirement as its whitespace-separated tokens."""
    entries: list[list[str]] = []
    pending: list[str] = []
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.split("#", 1)[0].rstrip()
        if not line.strip():
            continue
        continued = line.endswith("\\")
        # A trailing backslash is continuation syntax, never part of a value.
        pending.extend(line.removesuffix("\\").split())
        if not continued:
            entries.append(pending)
            pending = []
    assert not pending, f"{path.name} ends with a dangling continuation"
    return entries
