"""Keep the hashed lock files honest against ``pyproject.toml``.

CI and the runtime install the locks and never resolve ``pyproject.toml``, so a
dependency bump that is not followed by a regeneration would leave every gate
testing the old version while still passing. These checks catch that offline:
they read only the files, so they are deterministic and need no network.

Requirements behind an environment marker that is false on the running platform
are not installed here and are therefore not expected to be pinned.
"""

from __future__ import annotations

from pathlib import Path

from packaging.requirements import Requirement
from packaging.utils import canonicalize_name
from packaging.version import Version

from scripts.lock_requirements import declared_requirements
from tests.unit._lockfile import lock_entries

ROOT = Path(__file__).resolve().parents[2]
CI_LOCK = ROOT / "requirements-ci.txt"
RUNTIME_LOCK = ROOT / "requirements-runtime.txt"

# Extras the CI lock installs alongside the runtime requirements (``.[dev]``).
CI_EXTRAS = ("dev",)


def _pins(lock: Path) -> dict[str, Version]:
    pins: dict[str, Version] = {}
    duplicates: list[str] = []
    for tokens in lock_entries(lock):
        name, separator, version = tokens[0].partition("==")
        assert separator and version and "," not in version, (
            f"every lock entry must pin exactly one version: {' '.join(tokens)!r}"
        )
        canonical = canonicalize_name(name)
        if canonical in pins:
            duplicates.append(canonical)
        pins[canonical] = Version(version)
    assert not duplicates, f"duplicate lock entries in {lock.name}: {sorted(duplicates)}"
    return pins


def _declared(extras: tuple[str, ...]) -> list[Requirement]:
    return [Requirement(spec) for spec in declared_requirements(extras)]


def _problems(lock: Path, extras: tuple[str, ...]) -> list[str]:
    pins = _pins(lock)
    problems = []
    for requirement in _declared(extras):
        if requirement.marker is not None and not requirement.marker.evaluate():
            continue
        pinned = pins.get(canonicalize_name(requirement.name))
        if pinned is None:
            problems.append(f"{requirement} is not pinned")
        elif pinned not in requirement.specifier:
            problems.append(f"{requirement} is pinned to {pinned}")
    return problems


def test_ci_lock_satisfies_every_declared_requirement():
    problems = _problems(CI_LOCK, CI_EXTRAS)
    assert problems == [], (
        "requirements-ci.txt is stale against pyproject.toml; regenerate it with "
        "`python scripts/lock_requirements.py` and commit the result: "
        + "; ".join(problems)
    )


def test_runtime_lock_satisfies_every_runtime_requirement():
    problems = _problems(RUNTIME_LOCK, ())
    assert problems == [], (
        "requirements-runtime.txt is stale against pyproject.toml; regenerate it "
        "with `python scripts/lock_requirements.py` and commit the result: "
        + "; ".join(problems)
    )
    assert "pytest" not in _pins(RUNTIME_LOCK), (
        "the runtime lock must not carry test-only packages; it is what an "
        "operator installs to run the service"
    )


def test_the_runtime_install_declares_numpy_for_the_default_music_engine():
    declared = {
        canonicalize_name(requirement.name)
        for requirement in _declared(())
    }
    assert "numpy" in declared, (
        "the default fake-music engine imports numpy at request time; it must be "
        "a runtime dependency, not only a dev or speech extra"
    )
    assert "numpy" in _pins(RUNTIME_LOCK), (
        "requirements-runtime.txt must pin numpy; regenerate it with "
        "`python scripts/lock_requirements.py`"
    )


def test_locks_pin_exactly_one_version_per_package():
    for lock in (CI_LOCK, RUNTIME_LOCK):
        pins = _pins(lock)
        assert pins, f"{lock.name} has no pins"
        assert "python-inference" not in pins, (
            "the service itself is imported from src by pytest's pythonpath "
            f"setting and must not be pinned in {lock.name}"
        )
