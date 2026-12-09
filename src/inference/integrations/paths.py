"""Where the shipped integration definitions live.

A wheel installs the definitions inside the package. A source checkout keeps
them at the repository root, which is the authoring location the README/YAML
check and the documentation use. Call :func:`shipped_catalog` instead of
building either path by hand. It raises rather than returning a directory that
does not exist: an installed package with no catalog is broken, not empty.
"""

from __future__ import annotations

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


__all__ = ["ShippedCatalogMissing", "shipped_catalog"]
