"""Keep ``requirements-ci.txt`` honest against ``pyproject.toml``.

CI installs the lock and never resolves ``pyproject.toml``, so a dependency bump
that is not followed by a regeneration would leave every gate testing the old
version while still passing. This check catches that offline: it reads only the
two files, so it is deterministic and needs no network resolution.

Requirements behind an environment marker that is false on the running platform
are not installed here and are therefore not expected to be pinned.
"""

from __future__ import annotations

import tomllib
from pathlib import Path

from packaging.requirements import Requirement
from packaging.utils import canonicalize_name
from packaging.version import Version

ROOT = Path(__file__).resolve().parents[2]
LOCK = ROOT / "requirements-ci.txt"
PROJECT = ROOT / "pyproject.toml"

# Extras CI installs alongside the runtime requirements (``.[dev]``).
CI_EXTRAS = ("dev",)


def _pins() -> dict[str, Version]:
    pins: dict[str, Version] = {}
    duplicates: list[str] = []
    for raw in LOCK.read_text(encoding="utf-8").splitlines():
        line = raw.split("#", 1)[0].strip()
        if not line:
            continue
        name, separator, version = line.partition("==")
        assert separator and version and "," not in version, (
            f"every lock entry must pin exactly one version: {line!r}"
        )
        canonical = canonicalize_name(name)
        if canonical in pins:
            duplicates.append(canonical)
        pins[canonical] = Version(version)
    assert not duplicates, f"duplicate lock entries: {sorted(duplicates)}"
    return pins


def _declared() -> list[Requirement]:
    project = tomllib.loads(PROJECT.read_text(encoding="utf-8"))["project"]
    declared = [Requirement(spec) for spec in project["dependencies"]]
    extras = project.get("optional-dependencies", {})
    for extra in CI_EXTRAS:
        declared.extend(Requirement(spec) for spec in extras.get(extra, ()))
    return declared


def test_lock_satisfies_every_declared_requirement():
    pins = _pins()
    problems = []

    for requirement in _declared():
        if requirement.marker is not None and not requirement.marker.evaluate():
            continue
        pinned = pins.get(canonicalize_name(requirement.name))
        if pinned is None:
            problems.append(f"{requirement} is not pinned")
        elif pinned not in requirement.specifier:
            problems.append(f"{requirement} is pinned to {pinned}")

    assert problems == [], (
        "requirements-ci.txt is stale against pyproject.toml; regenerate it with "
        "`python scripts/lock_requirements.py` and commit the result: "
        + "; ".join(problems)
    )


def test_lock_pins_exactly_one_version_per_package():
    pins = _pins()
    assert pins, "requirements-ci.txt has no pins"
    assert "python-inference" not in pins, (
        "the service itself is imported from src by pytest's pythonpath setting "
        "and must not be pinned in the CI lock"
    )
