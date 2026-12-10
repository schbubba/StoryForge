"""Where the integration definitions live.

A wheel installs the definitions inside the package. A source checkout keeps
them at the repository root, which is the authoring location the README/YAML
check and the documentation use. Call :func:`shipped_catalog` instead of
building either path by hand. It raises rather than returning a directory that
does not exist: an installed package with no catalog is broken, not empty.

An operator may add or replace definitions in one directory the service reads
after the shipped catalog. :func:`default_override_catalog` returns the
documented location for this machine. Nothing is created: a missing directory
means this installation has no overrides.
"""

from __future__ import annotations

import os
from collections.abc import Mapping
from pathlib import Path


class ShippedCatalogMissing(RuntimeError):
    """The package has no catalog and there is no source tree to fall back to."""


#: Directory the wheel build writes them to (see ``pyproject.toml``).
_PACKAGE_CATALOG = Path(__file__).resolve().parent / "catalog"

#: Authoring location in a source checkout.
_SOURCE_CATALOG = Path(__file__).resolve().parents[3] / "integrations"


def shipped_catalog() -> Path:
    """Return the directory that holds the shipped definitions."""
    for candidate in (_PACKAGE_CATALOG, _SOURCE_CATALOG):
        if candidate.is_dir():
            return candidate
    raise ShippedCatalogMissing(
        "no shipped integration catalog at "
        f"{_PACKAGE_CATALOG} or {_SOURCE_CATALOG}; "
        "the package was built without its definitions"
    )


def override_catalog_for(name: str, environ: Mapping[str, str], home: Path) -> Path:
    """The documented override directory for one platform.

    Windows keeps per-user data under ``%APPDATA%``; every other platform uses
    the XDG-style ``~/.config``. The platform name is a parameter so the rule
    is testable without patching :data:`os.name`.
    """
    if name == "nt":
        appdata = environ.get("APPDATA")
        base = Path(appdata) if appdata else home / "AppData" / "Roaming"
        return base / "StoryForge" / "integrations"
    return home / ".config" / "storyforge" / "integrations"


def default_override_catalog() -> Path:
    """The override directory this machine reads when no path is configured."""
    return override_catalog_for(os.name, os.environ, Path.home())


__all__ = [
    "ShippedCatalogMissing",
    "default_override_catalog",
    "override_catalog_for",
    "shipped_catalog",
]
