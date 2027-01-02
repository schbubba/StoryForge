"""Keep the hashed lock files honest against ``pyproject.toml``.

CI and the runtime install the locks and never resolve ``pyproject.toml``, so a
dependency bump that is not followed by a regeneration would leave every gate
testing the old version while still passing. These checks catch that offline:
they read only the files, so they are deterministic and need no network.

Requirements behind an environment marker that is false on the running platform
are not installed here and are therefore not expected to be pinned.
"""

from __future__ import annotations

import tomllib
from pathlib import Path

import pytest
from packaging.requirements import Requirement
from packaging.utils import canonicalize_name
from packaging.version import Version

from scripts import lock_requirements
from scripts.lock_requirements import declared_build_requirements, declared_requirements
from tests.unit._lockfile import lock_entries

ROOT = Path(__file__).resolve().parents[2]
CI_LOCK = ROOT / "requirements-ci.txt"
RUNTIME_LOCK = ROOT / "requirements-runtime.txt"
MCP_LOCK = ROOT / "requirements-mcp.txt"
BUILD_LOCK = ROOT / "requirements-build.txt"
AUDIT_LOCK = ROOT / "requirements-audit.txt"

# Extras each lock installs alongside the runtime requirements.
CI_EXTRAS = ("dev", "mcp")
MCP_EXTRAS = ("mcp",)
AUDIT_EXTRAS = ("audit",)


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


def _requirements(lock: Path) -> list[Requirement]:
    requirements: list[Requirement] = []
    for tokens in lock_entries(lock):
        text = " ".join(token for token in tokens if not token.startswith("--hash="))
        requirements.append(Requirement(text))
    return requirements


def _declared(
    extras: tuple[str, ...], *, include_runtime: bool = True
) -> list[Requirement]:
    return [
        Requirement(spec)
        for spec in declared_requirements(extras, include_runtime=include_runtime)
    ]


def _problems(
    lock: Path, extras: tuple[str, ...], *, include_runtime: bool = True
) -> list[str]:
    pins = _pins(lock)
    problems = []
    for requirement in _declared(extras, include_runtime=include_runtime):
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


def test_mcp_lock_satisfies_every_mcp_requirement_and_pins_the_sdk():
    problems = _problems(MCP_LOCK, MCP_EXTRAS)
    assert problems == [], (
        "requirements-mcp.txt is stale against pyproject.toml; regenerate it with "
        "`python scripts/lock_requirements.py` and commit the result: "
        + "; ".join(problems)
    )
    pins = _pins(MCP_LOCK)
    assert pins["mcp"].release[:2] == (2, 3), (
        "the MCP SDK must stay on the pinned 2.3.x line"
    )
    assert "fastapi" in pins and "httpx" in pins, (
        "the MCP lock must carry the runtime requirements the gateway needs too"
    )
    assert "pytest" not in pins, (
        "the MCP lock must not carry test-only packages"
    )


def test_audit_lock_satisfies_every_audit_requirement():
    problems = _problems(AUDIT_LOCK, AUDIT_EXTRAS, include_runtime=False)
    assert problems == [], (
        "requirements-audit.txt is stale against pyproject.toml; regenerate it "
        "with `python scripts/lock_requirements.py` and commit the result: "
        + "; ".join(problems)
    )
    pins = _pins(AUDIT_LOCK)
    assert "pip-audit" in pins
    assert "fastapi" not in pins, (
        "the audit lock must be scanner-only and must not duplicate the runtime "
        "dependency resolution"
    )


def test_build_lock_satisfies_every_build_system_requirement():
    pins = _pins(BUILD_LOCK)
    problems = []
    for requirement in map(Requirement, declared_build_requirements()):
        if requirement.marker is not None and not requirement.marker.evaluate():
            continue
        pinned = pins.get(canonicalize_name(requirement.name))
        if pinned is None:
            problems.append(f"{requirement} is not pinned")
        elif pinned not in requirement.specifier:
            problems.append(f"{requirement} is pinned to {pinned}")
    assert problems == [], (
        "requirements-build.txt is stale against pyproject.toml [build-system]; "
        "regenerate it with `python scripts/lock_requirements.py` and commit the "
        "result: "
        + "; ".join(problems)
    )
    assert "hatchling" in pins
    assert "fastapi" not in pins, (
        "the build lock must carry the build backend only, not the runtime set"
    )
    assert "pytest" not in pins, (
        "the build lock must not carry test-only packages"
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


def test_runtime_mcp_and_ci_locks_share_identical_pins():
    locks = {
        "runtime": _pins(RUNTIME_LOCK),
        "mcp": _pins(MCP_LOCK),
        "ci": _pins(CI_LOCK),
    }
    mismatches: list[str] = []
    for left, right in (("runtime", "mcp"), ("runtime", "ci"), ("mcp", "ci")):
        for name in sorted(set(locks[left]) & set(locks[right])):
            if locks[left][name] != locks[right][name]:
                mismatches.append(
                    f"{name}: {left}={locks[left][name]}, {right}={locks[right][name]}"
                )
    assert mismatches == [], (
        "packages shared by requirements-runtime.txt, requirements-mcp.txt and "
        "requirements-ci.txt must have identical pins; regenerate all locks with "
        "`python scripts/lock_requirements.py`: "
        + "; ".join(mismatches)
    )


def test_the_runtime_install_declares_numpy_for_the_default_music_engine():
    declared = {
        canonicalize_name(requirement.name)
        for requirement in _declared(())
    }
    assert "numpy" in declared, (
        "the default fake-music engine imports numpy at request time; it must be "
        "a runtime dependency, not only a dev extra"
    )
    assert "numpy" in _pins(RUNTIME_LOCK), (
        "requirements-runtime.txt must pin numpy; regenerate it with "
        "`python scripts/lock_requirements.py`"
    )


def test_speech_engine_is_a_documented_manual_install_not_an_extra():
    project = tomllib.loads((ROOT / "pyproject.toml").read_text(encoding="utf-8"))
    assert "speech" not in project["project"].get("optional-dependencies", {})
    docs = (ROOT / "docs" / "inference-service.md").read_text(encoding="utf-8")
    assert ".venv/Scripts/python -m pip install kokoro soundfile" in docs
    assert "Python <3.13" in docs
    assert "Python 3.11 or 3.12" in docs


def test_windows_only_packages_are_marked_for_ci_linux_install():
    linux = {
        "sys_platform": "linux",
        "platform_system": "Linux",
        "os_name": "posix",
    }
    windows = {
        "sys_platform": "win32",
        "platform_system": "Windows",
        "os_name": "nt",
    }
    for lock in (CI_LOCK, RUNTIME_LOCK, MCP_LOCK, BUILD_LOCK, AUDIT_LOCK):
        for requirement in _requirements(lock):
            if canonicalize_name(requirement.name) != "pywin32":
                continue
            assert requirement.marker is not None, (
                f"{lock.name}: {requirement} has Windows-only wheels and needs a platform marker"
            )
            assert requirement.marker.evaluate(linux) is False, (
                f"{lock.name}: {requirement} must be skipped on Linux"
            )
            assert requirement.marker.evaluate(windows) is True, (
                f"{lock.name}: {requirement} must still install on Windows"
            )


def test_platform_markers_include_resolved_package_required_only_on_linux():
    resolved = {
        "demo": {
            "version": "1.0.0",
            "requires_dist": ["linux-only; sys_platform == 'linux'"],
        },
        "linux-only": {"version": "1.0.0", "requires_dist": []},
    }
    markers = lock_requirements._platform_markers(resolved, ["demo"])
    assert markers == {"linux-only": 'sys_platform == "linux"'}


def test_lock_writing_fails_when_linux_only_dependency_is_missing(
    monkeypatch: pytest.MonkeyPatch, tmp_path: Path
):
    resolved = {
        "demo": {
            "version": "1.0.0",
            "requires_dist": ["linux-only; sys_platform == 'linux'"],
        }
    }
    monkeypatch.setattr(
        lock_requirements,
        "_resolve",
        lambda specs, constraints=None: resolved,
    )
    target = tmp_path / "requirements-test.txt"
    with pytest.raises(lock_requirements.LockClosureError) as error:
        lock_requirements._write(target, "test lock", ["demo"])
    assert "linux-only" in str(error.value)
    assert "linux" in str(error.value)
    assert not target.exists()


def test_locks_pin_exactly_one_version_per_package():
    for lock in (CI_LOCK, RUNTIME_LOCK, MCP_LOCK, BUILD_LOCK, AUDIT_LOCK):
        pins = _pins(lock)
        assert pins, f"{lock.name} has no pins"
        assert "python-inference" not in pins, (
            "the service itself is imported from src by pytest's pythonpath "
            f"setting and must not be pinned in {lock.name}"
        )
