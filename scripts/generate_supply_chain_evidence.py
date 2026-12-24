"""Generate the CycloneDX SBOM and third-party licence inventory.

    python scripts/generate_supply_chain_evidence.py \
        --output-dir dist/supply-chain

The inputs are the committed lock files:

- every ``dotnet/**/packages.lock.json`` (NuGet package id, version, hash and
  dependency edges);
- ``requirements-runtime.txt``, ``requirements-mcp.txt``,
  ``requirements-build.txt``, ``requirements-ci.txt`` and
  ``requirements-audit.txt`` (pinned Python versions and artifact hashes);
  licence metadata is read from the committed
  ``docs/supply-chain/pypi-licence-metadata.json`` snapshot for each exact
  locked version (refresh it with ``--refresh-pypi-metadata`` when Python locks
  change);
- ``ui/package-lock.json`` and the local ``ui/native/capacitor-native`` package
  (npm version, integrity hash, licence and dependency edges).

NuGet licence metadata is read from restored ``.nuspec`` files in the NuGet
package cache, so CI runs ``dotnet restore`` first. The generated files are
deterministic: no timestamps or local absolute paths are written. Output is
``sbom.cdx.json`` (CycloneDX 1.5), ``licence-inventory.json``,
``licence-inventory.md`` and ``release-evidence.json`` (SHA-256 checksums of
the evidence files and any ``--artifact`` build artifacts supplied).

A licence expression must be allowed by
``docs/supply-chain/licence-policy.json``. A blocked or unknown licence fails
the run unless a reviewed entry in ``docs/supply-chain/licence-exceptions.json``
matches the exact component and has a reason, approved_by and date.
"""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
import re
import sys
import time
import tomllib
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from collections import Counter
from collections.abc import Callable
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_POLICY = Path("docs/supply-chain/licence-policy.json")
DEFAULT_EXCEPTIONS = Path("docs/supply-chain/licence-exceptions.json")
DEFAULT_PYPI_SNAPSHOT = Path("docs/supply-chain/pypi-licence-metadata.json")
DEFAULT_OUTPUT = ROOT / "dist" / "supply-chain"
DEFAULT_NUGET_CACHE = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget" / "packages"))
PYPI_URL = "https://pypi.org/pypi/{name}/{version}/json"
TIMEOUT_SECONDS = 30.0

PYTHON_LOCKS = {
    "runtime": ("requirements-runtime.txt", (), True),
    "mcp": ("requirements-mcp.txt", ("mcp",), True),
    "build": ("requirements-build.txt", (), False),
    "ci": ("requirements-ci.txt", ("dev", "mcp"), True),
    "audit": ("requirements-audit.txt", ("audit",), False),
}

LICENSE_ALIASES = {
    "mit": "MIT",
    "apache-2.0": "Apache-2.0",
    "apache 2.0": "Apache-2.0",
    "bsd": "BSD-3-Clause",
    "bsd-2-clause": "BSD-2-Clause",
    "bsd-3-clause": "BSD-3-Clause",
    "mpl-2.0": "MPL-2.0",
    "psf": "PSF-2.0",
    "psfl": "PSF-2.0",
    "python-2.0": "Python-2.0",
    "isc": "ISC",
    "unlicense": "Unlicense",
    "cc0-1.0": "CC0-1.0",
    "zlib": "Zlib",
}

CLASSIFIER_LICENSES = {
    "License :: OSI Approved :: MIT License": "MIT",
    "License :: OSI Approved :: Apache Software License": "Apache-2.0",
    "License :: OSI Approved :: BSD License": "BSD-3-Clause",
    "License :: OSI Approved :: Mozilla Public License 2.0 (MPL 2.0)": "MPL-2.0",
    "License :: OSI Approved :: Python Software Foundation License": "PSF-2.0",
    "License :: OSI Approved :: ISC License (ISCL)": "ISC",
    "License :: OSI Approved :: The Unlicense (Unlicense)": "Unlicense",
    "License :: OSI Approved :: zlib/libpng License": "Zlib",
    "License :: OSI Approved :: GNU General Public License v3 (GPLv3)": "GPL-3.0-only",
    "License :: OSI Approved :: GNU Lesser General Public License v3 (LGPLv3)": "LGPL-3.0-only",
}

TOKEN = re.compile(r"\s*(\(|\)|\bAND\b|\bOR\b|[A-Za-z0-9][A-Za-z0-9.+\-]*)")
REQUIREMENT = re.compile(r"^([A-Za-z0-9_.-]+)==(\S+)(?:\s*;\s*(.+?))?$")
NAME_TOKEN = re.compile(r"^\s*([A-Za-z0-9_.-]+)")


class LicencePolicyError(RuntimeError):
    """A component licence is blocked or cannot be determined."""

    def __init__(self, violations: list[str]) -> None:
        self.violations = violations
        super().__init__("supply-chain licence policy failed")


def canonical_name(name: str) -> str:
    return re.sub(r"[-_.]+", "-", name).lower()


def purl(ecosystem: str, name: str, version: str) -> str:
    """Return a package URL for one component."""
    quoted_version = urllib.parse.quote(version, safe="-._~+")
    if ecosystem == "pypi":
        quoted_name = urllib.parse.quote(canonical_name(name), safe="-._~")
        return f"pkg:pypi/{quoted_name}@{quoted_version}"
    if ecosystem in ("npm", "native"):
        encoded = urllib.parse.quote(name, safe="/-._~")
        return f"pkg:npm/{encoded}@{quoted_version}"
    # NuGet package ids are case-insensitive; dots are part of the package id.
    quoted_name = urllib.parse.quote(name.lower(), safe="-._~")
    return f"pkg:nuget/{quoted_name}@{quoted_version}"


def _component(
    ecosystem: str,
    name: str,
    version: str,
    licence: str,
    source: str,
    *,
    direct: bool = False,
    first_party: bool = False,
    note: str | None = None,
) -> dict[str, Any]:
    component = {
        "ecosystem": ecosystem,
        "name": name,
        "version": version,
        "licence": licence,
        "direct": direct,
        "sets": set(),
        "sources": {source},
        "hashes": set(),
        "notes": {note} if note else set(),
        "depends": set(),
    }
    if first_party:
        component["firstParty"] = True
    return component


def _b64_hex(value: str) -> str:
    return base64.b64decode(value).hex()


def _sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _integrity_hashes(integrity: str | None) -> set[tuple[str, str]]:
    hashes: set[tuple[str, str]] = set()
    if not integrity:
        return hashes
    for entry in integrity.split():
        algorithm, separator, value = entry.partition("-")
        if not separator:
            continue
        names = {"sha1": "SHA-1", "sha256": "SHA-256", "sha384": "SHA-384", "sha512": "SHA-512"}
        if algorithm in names and value:
            hashes.add((names[algorithm], _b64_hex(value)))
    return hashes


def expression_tokens(expression: str) -> list[str]:
    tokens: list[str] = []
    position = 0
    while position < len(expression):
        match = TOKEN.match(expression, position)
        if match is None:
            raise ValueError(f"invalid licence expression token at {expression[position:]!r}")
        tokens.append(match.group(1))
        position = match.end()
    return tokens


def licence_expression_allowed(expression: str, allowed: set[str]) -> bool:
    """Evaluate SPDX AND/OR/parenthesis expression against an allowlist."""
    try:
        tokens = expression_tokens(expression)
    except ValueError:
        return False
    if not tokens:
        return False
    position = 0

    def parse_or() -> bool:
        nonlocal position
        value = parse_and()
        while position < len(tokens) and tokens[position] == "OR":
            position += 1
            value = parse_and() or value
        return value

    def parse_and() -> bool:
        nonlocal position
        value = parse_factor()
        while position < len(tokens) and tokens[position] == "AND":
            position += 1
            value = parse_factor() and value
        return value

    def parse_factor() -> bool:
        nonlocal position
        if position >= len(tokens):
            raise ValueError("unexpected end")
        token = tokens[position]
        if token == "(":
            position += 1
            value = parse_or()
            if position >= len(tokens) or tokens[position] != ")":
                raise ValueError("missing )")
            position += 1
            return value
        if token in (")", "AND", "OR"):
            raise ValueError("unexpected operator")
        position += 1
        return token in allowed

    try:
        result = parse_or()
        if position != len(tokens):
            return False
        return result
    except ValueError:
        return False


def valid_licence_expression(expression: str) -> bool:
    """Return true when the expression is a well-formed SPDX AND/OR expression."""
    try:
        tokens = expression_tokens(expression)
    except ValueError:
        return False
    identifiers = {token for token in tokens if token not in ("AND", "OR", "(", ")")}
    return bool(identifiers) and licence_expression_allowed(expression, identifiers)


def normalize_python_licence(metadata: dict[str, Any]) -> str:
    """Normalize PyPI/installed metadata to one SPDX expression or NOASSERTION."""
    expression = str(metadata.get("license_expression") or "").strip()
    if expression:
        return expression
    raw = str(metadata.get("license") or "").strip()
    if raw and len(raw) <= 64 and "\n" not in raw:
        alias = LICENSE_ALIASES.get(raw.lower())
        if alias:
            return alias
        try:
            tokens = expression_tokens(raw)
        except ValueError:
            tokens = []
        if any(token in ("AND", "OR", "(", ")") for token in tokens):
            return raw
        if re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9.+\-]*", raw):
            return raw
    mapped: set[str] = set()
    for item in metadata.get("classifiers") or []:
        if isinstance(item, str) and item in CLASSIFIER_LICENSES:
            mapped.add(CLASSIFIER_LICENSES[item])
    if mapped:
        return " AND ".join(sorted(mapped))
    return "NOASSERTION"


def load_pypi_snapshot(
    root: Path, snapshot_path: Path | None = None
) -> dict[tuple[str, str], dict[str, str]]:
    path = snapshot_path or (root / DEFAULT_PYPI_SNAPSHOT)
    if not path.is_file():
        raise RuntimeError(
            f"missing Python licence metadata snapshot {path}; run "
            "`python scripts/generate_supply_chain_evidence.py --refresh-pypi-metadata`"
        )
    data = json.loads(path.read_text(encoding="utf-8"))
    packages: dict[tuple[str, str], dict[str, str]] = {}
    for item in data.get("packages", []):
        name = str(item.get("name") or "")
        version = str(item.get("version") or "")
        licence = str(item.get("licence") or "")
        if not name or not version or not licence:
            raise RuntimeError(f"{path}: incomplete snapshot entry: {item}")
        packages[(canonical_name(name), version)] = {"name": name, "licence": licence}
    if not packages:
        raise RuntimeError(f"{path}: no Python licence metadata entries")
    return packages


def snapshot_provider(
    packages: dict[tuple[str, str], dict[str, str]],
) -> Callable[[str, str], dict[str, Any]]:
    def provide(name: str, version: str) -> dict[str, Any]:
        entry = packages.get((canonical_name(name), version))
        if entry is None:
            raise RuntimeError(
                f"Python package {name} {version} is missing from the committed licence "
                "metadata snapshot; run `python scripts/generate_supply_chain_evidence.py "
                "--refresh-pypi-metadata` and commit the result"
            )
        return {"license_expression": entry["licence"]}

    return provide


def refresh_pypi_snapshot(
    root: Path,
    snapshot_path: Path | None = None,
    metadata_provider: Callable[[str, str], dict[str, Any]] | None = None,
) -> int:
    """Fetch PyPI licence metadata for every locked version and write the snapshot."""
    provider = metadata_provider or fetch_pypi_metadata
    locked: set[tuple[str, str]] = set()
    for filename, _, _ in PYTHON_LOCKS.values():
        path = root / filename
        if not path.is_file():
            raise RuntimeError(f"missing Python lock file: {filename}")
        for canonical, entry in parse_requirements(path).items():
            locked.add((canonical, entry["version"]))
    packages = []
    for canonical, version in sorted(locked):
        metadata = provider(canonical, version)
        packages.append(
            {
                "name": canonical,
                "version": version,
                "licence": normalize_python_licence(metadata),
            }
        )
    target = snapshot_path or (root / DEFAULT_PYPI_SNAPSHOT)
    target.parent.mkdir(parents=True, exist_ok=True)
    document = {
        "schemaVersion": 1,
        "description": (
            "Normalized PyPI licence metadata for the exact Python versions pinned in "
            "requirements-*.txt. Refresh with --refresh-pypi-metadata when Python locks "
            "change; review the diff with the lock change."
        ),
        "packages": packages,
    }
    target.write_text(json.dumps(document, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    print(f"Wrote Python licence metadata snapshot for {len(packages)} locked versions.")
    return len(packages)


def fetch_pypi_metadata(name: str, version: str) -> dict[str, Any]:
    url = PYPI_URL.format(name=urllib.parse.quote(name), version=urllib.parse.quote(version))
    last_error: Exception | None = None
    for attempt in range(3):
        try:
            with urllib.request.urlopen(url, timeout=TIMEOUT_SECONDS) as response:
                payload = json.load(response)
            if not isinstance(payload, dict) or not isinstance(payload.get("info"), dict):
                raise RuntimeError(f"PyPI returned unexpected metadata for {name} {version}")
            return payload["info"]
        except urllib.error.HTTPError as exc:
            last_error = exc
            if exc.code == 404:
                raise RuntimeError(
                    f"PyPI does not publish {name} {version}: HTTP 404"
                ) from exc
            if (exc.code == 429 or 500 <= exc.code < 600) and attempt < 2:
                time.sleep(1.5 * (attempt + 1))
                continue
            raise RuntimeError(
                f"PyPI metadata request for {name} {version} failed: HTTP {exc.code}"
            ) from exc
        except (urllib.error.URLError, TimeoutError, OSError) as exc:
            last_error = exc
            if attempt < 2:
                time.sleep(1.5 * (attempt + 1))
                continue
            raise RuntimeError(
                f"cannot read PyPI metadata for {name} {version}: {exc}"
            ) from exc
    raise RuntimeError(f"cannot read PyPI metadata for {name} {version}: {last_error}")


def parse_requirements(path: Path) -> dict[str, dict[str, Any]]:
    """Parse one generated hashed requirements file."""
    entries: dict[str, dict[str, Any]] = {}
    buffer = ""
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if line.endswith("\\"):
            buffer += line[:-1].strip() + " "
            continue
        line = (buffer + line).strip()
        buffer = ""
        if line.startswith("--hash="):
            raise RuntimeError(f"{path.name}: hash without a requirement: {line}")
        requirement_part, _, hash_part = line.partition(" --hash=")
        hashes = set(re.findall(r"--hash=sha256:([0-9a-f]{64})", "--hash=" + hash_part))
        if not hashes:
            raise RuntimeError(f"{path.name}: no hash for {requirement_part}")
        match = REQUIREMENT.match(requirement_part)
        if match is None:
            raise RuntimeError(f"{path.name}: unsupported requirement {requirement_part!r}")
        name, version, marker = match.groups()
        key = canonical_name(name)
        entries[key] = {
            "name": name,
            "version": version,
            "hashes": hashes,
            "marker": marker or "",
            "source": path.name,
        }
    if buffer:
        raise RuntimeError(f"{path.name}: trailing continuation line")
    if not entries:
        raise RuntimeError(f"{path.name}: no pinned requirements")
    return entries


def declared_direct(root: Path) -> dict[str, set[str]]:
    document = tomllib.loads((root / "pyproject.toml").read_text(encoding="utf-8"))
    project = document["project"]

    def names(specs: list[str]) -> set[str]:
        result = set()
        for spec in specs:
            match = NAME_TOKEN.match(spec)
            if match is None:
                raise RuntimeError(f"pyproject.toml: unsupported requirement {spec!r}")
            result.add(canonical_name(match.group(1)))
        return result

    runtime = names(project.get("dependencies", []))
    optional = project.get("optional-dependencies", {})
    build = names(document.get("build-system", {}).get("requires", []))
    direct: dict[str, set[str]] = {}
    for set_name, (_, extras, include_runtime) in PYTHON_LOCKS.items():
        if set_name == "build":
            direct[set_name] = set(build)
            continue
        selected = set(runtime) if include_runtime else set()
        for extra in extras:
            selected |= names(optional.get(extra, []))
        direct[set_name] = selected
    return direct


def collect_python(
    root: Path,
    metadata_provider: Callable[[str, str], dict[str, Any]],
    components: dict[tuple[str, str, str], dict[str, Any]],
) -> set[tuple[str, str, str]]:
    direct = declared_direct(root)
    direct_refs: set[tuple[str, str, str]] = set()
    metadata_cache: dict[tuple[str, str], dict[str, Any]] = {}
    for set_name, (filename, _, _) in PYTHON_LOCKS.items():
        path = root / filename
        if not path.is_file():
            raise RuntimeError(f"missing Python lock file: {filename}")
        for canonical, entry in parse_requirements(path).items():
            key = ("pypi", canonical, entry["version"])
            component = components.setdefault(
                key,
                _component(
                    "pypi",
                    entry["name"],
                    entry["version"],
                    "",
                    f"requirements-{set_name}.txt",
                ),
            )
            component["sets"].add(set_name)
            component["sources"].add(f"requirements-{set_name}.txt")
            component["hashes"].update(("SHA-256", digest) for digest in entry["hashes"])
            if entry["marker"]:
                component["notes"].add(f"platform marker: {entry['marker']}")
            if canonical in direct[set_name]:
                component["direct"] = True
                direct_refs.add(key)
            cache_key = (canonical, entry["version"])
            if cache_key not in metadata_cache:
                metadata_cache[cache_key] = metadata_provider(canonical, entry["version"])
            component["licence"] = normalize_python_licence(metadata_cache[cache_key])
    return direct_refs


def _nuspec_metadata(path: Path) -> tuple[str, str]:
    nuspecs = sorted(path.glob("*.nuspec"))
    if not nuspecs:
        raise RuntimeError(f"no .nuspec in {path}; run dotnet restore first")
    root = ET.parse(nuspecs[0]).getroot()
    metadata = next((item for item in root if item.tag.endswith("metadata")), None)
    if metadata is None:
        return "NOASSERTION", "nuspec has no metadata element"
    license_element = next(
        (item for item in metadata if item.tag.endswith("license")), None
    )
    if license_element is not None and license_element.text:
        text = license_element.text.strip()
        if license_element.attrib.get("type", "expression") == "expression":
            return text, "nuspec license expression"
        return "NOASSERTION", f"nuspec license file: {text}"
    license_url = next(
        (item for item in metadata if item.tag.endswith("licenseUrl")), None
    )
    url = license_url.text.strip() if license_url is not None and license_url.text else ""
    return "NOASSERTION", f"nuspec has no license expression (licenseUrl: {url})"


def collect_nuget(
    root: Path,
    nuget_cache: Path,
    components: dict[tuple[str, str, str], dict[str, Any]],
) -> set[tuple[str, str, str]]:
    direct_refs: set[tuple[str, str, str]] = set()
    lock_files = sorted((root / "dotnet").rglob("packages.lock.json"))
    if not lock_files:
        raise RuntimeError("no dotnet/**/packages.lock.json files found")
    for lock_path in lock_files:
        source = lock_path.relative_to(root).as_posix()
        data = json.loads(lock_path.read_text(encoding="utf-8"))
        for dependencies in data.get("dependencies", {}).values():
            if not isinstance(dependencies, dict):
                continue
            resolved = {
                canonical_name(name): meta.get("resolved")
                for name, meta in dependencies.items()
                if isinstance(meta, dict) and meta.get("type") in ("Direct", "Transitive")
            }
            for name, meta in dependencies.items():
                if not isinstance(meta, dict) or meta.get("type") not in ("Direct", "Transitive"):
                    continue
                version = str(meta.get("resolved") or "")
                if not version:
                    raise RuntimeError(f"{source}: {name} has no resolved version")
                canonical = canonical_name(name)
                key = ("nuget", canonical, version)
                component = components.setdefault(
                    key,
                    _component("nuget", name, version, "", source),
                )
                component["sources"].add(source)
                if meta.get("type") == "Direct":
                    component["direct"] = True
                    direct_refs.add(key)
                if meta.get("contentHash"):
                    component["hashes"].add(("SHA-512", _b64_hex(str(meta["contentHash"]))))
                for dep_name in (meta.get("dependencies") or {}):
                    target_version = resolved.get(canonical_name(dep_name))
                    if not target_version:
                        raise RuntimeError(
                            f"{source}: {name} {version} dependency {dep_name} is not "
                            "resolved in the lock file"
                        )
                    dependency = ("nuget", canonical_name(dep_name), target_version)
                    component["depends"].add(dependency)
                if not component["licence"]:
                    package_dir = nuget_cache / str(component["name"]).lower() / version
                    expression, note = _nuspec_metadata(package_dir)
                    component["licence"] = expression
                    if note:
                        component["notes"].add(note)
    return direct_refs


def _resolve_npm_dependency(packages: dict[str, Any], parent: str, name: str) -> str | None:
    prefix = parent
    while True:
        candidate = (f"{prefix}/" if prefix else "") + f"node_modules/{name}"
        if candidate in packages:
            return candidate
        if not prefix:
            return None
        index = prefix.rfind("/node_modules/")
        if index != -1:
            prefix = prefix[:index]
        elif prefix.startswith("node_modules/"):
            prefix = ""
        else:
            return None


def collect_npm(
    root: Path,
    components: dict[tuple[str, str, str], dict[str, Any]],
) -> set[tuple[str, str, str]]:
    lock_path = root / "ui" / "package-lock.json"
    data = json.loads(lock_path.read_text(encoding="utf-8"))
    packages = data.get("packages", {})
    if not isinstance(packages, dict) or "" not in packages:
        raise RuntimeError("ui/package-lock.json has no packages map")
    native_path = root / "ui" / "native" / "capacitor-native" / "package.json"
    native = json.loads(native_path.read_text(encoding="utf-8"))
    native_name = str(native.get("name") or "@storyforge/capacitor-native")
    native_version = str(native.get("version") or "0.0.0")
    native_raw_licence = str(native.get("license") or "NOASSERTION").strip()
    if native_raw_licence == "UNLICENSED" or native_raw_licence.startswith("SEE LICENSE IN "):
        native_licence = "Proprietary"
    else:
        raise RuntimeError(
            "ui/native/capacitor-native/package.json must declare proprietary "
            f"licence metadata (UNLICENSED or SEE LICENSE IN ...), not {native_raw_licence!r}"
        )
    native_key = ("native", canonical_name(native_name), native_version)
    components[native_key] = _component(
        "native",
        native_name,
        native_version,
        native_licence,
        "ui/native/capacitor-native/package.json",
        direct=True,
        first_party=True,
        note=(
            "local Capacitor native plugin under the root proprietary LICENSE; "
            "Capacitor packages are in npm dependencies"
        ),
    )

    target_path = "native/capacitor-native"
    link_paths: dict[str, tuple[str, str, str]] = {}
    workspace_paths: dict[str, tuple[str, str, str]] = {}
    if target_path in packages:
        workspace_paths[target_path] = native_key
    for package_path, meta in packages.items():
        if not package_path or not isinstance(meta, dict) or not meta.get("link"):
            continue
        resolved = str(meta.get("resolved") or "")
        if resolved != target_path:
            raise RuntimeError(
                f"ui/package-lock.json: unsupported local link {package_path} -> "
                f"{resolved or '(empty)'}"
            )
        link_paths[package_path] = native_key

    path_keys: dict[str, tuple[str, str, str]] = {}
    for package_path, meta in packages.items():
        if not package_path or not isinstance(meta, dict) or meta.get("link"):
            continue
        if package_path in workspace_paths:
            path_keys[package_path] = workspace_paths[package_path]
            continue
        name = str(meta.get("name") or package_path.rsplit("node_modules/", 1)[-1])
        version = str(meta.get("version") or "")
        if not version:
            raise RuntimeError(f"ui/package-lock.json: {package_path} has no version")
        key = ("npm", canonical_name(name), version)
        path_keys[package_path] = key
        component = components.setdefault(
            key,
            _component(
                "npm",
                name,
                version,
                str(meta.get("license") or "NOASSERTION"),
                "ui/package-lock.json",
            ),
        )
        if meta.get("dev"):
            component["notes"].add("development dependency")
        if name.startswith("@capacitor/"):
            component["notes"].add("Capacitor native bridge package")
        component["hashes"].update(_integrity_hashes(str(meta.get("integrity") or "")))

    def resolved_key(path: str | None) -> tuple[str, str, str] | None:
        if path is None:
            return None
        return link_paths.get(path) or path_keys.get(path)

    root_meta = packages[""]
    root_dependencies = {
        **(root_meta.get("dependencies") or {}),
        **(root_meta.get("devDependencies") or {}),
        **(root_meta.get("optionalDependencies") or {}),
    }
    direct_refs: set[tuple[str, str, str]] = set()
    for dependency in sorted(root_dependencies):
        resolved = _resolve_npm_dependency(packages, "", dependency)
        key = resolved_key(resolved)
        if key is None:
            raise RuntimeError(
                f"ui/package-lock.json: root dependency {dependency} does not resolve "
                f"(resolved path: {resolved!r})"
            )
        direct_refs.add(key)
        components[key]["direct"] = True

    for package_path, meta in packages.items():
        if (
            not package_path
            or not isinstance(meta, dict)
            or meta.get("link")
            or package_path in workspace_paths
        ):
            continue
        key = path_keys.get(package_path)
        if key is None:
            continue
        normal = {
            **(meta.get("dependencies") or {}),
            **(meta.get("optionalDependencies") or {}),
        }
        peers = meta.get("peerDependencies") or {}
        peer_meta = meta.get("peerDependenciesMeta") or {}
        for dependency in sorted(set(normal) | set(peers)):
            resolved = _resolve_npm_dependency(packages, package_path, dependency)
            if resolved is None:
                peer_only = dependency in peers and dependency not in normal
                peer_options = peer_meta.get(dependency) if isinstance(peer_meta, dict) else None
                optional_peer = bool(peer_options.get("optional")) if isinstance(
                    peer_options, dict
                ) else False
                if peer_only and optional_peer:
                    continue
                raise RuntimeError(
                    f"ui/package-lock.json: {package_path} dependency {dependency} "
                    "does not resolve"
                )
            target = resolved_key(resolved)
            if target is None:
                raise RuntimeError(
                    f"ui/package-lock.json: {package_path} dependency {dependency} "
                    f"resolved to unknown path {resolved!r}"
                )
            components[key]["depends"].add(target)
    return direct_refs


def collect_integrations(root: Path) -> list[dict[str, str]]:
    import yaml

    entries: list[dict[str, str]] = []
    for path in sorted((root / "integrations").glob("*/*/integration.yaml")):
        data = yaml.safe_load(path.read_text(encoding="utf-8"))
        if not isinstance(data, dict):
            continue
        media = data.get("media") if isinstance(data.get("media"), dict) else {}
        licence = str(media.get("licence") or "")
        entries.append(
            {
                "kind": str(data.get("kind") or ""),
                "id": str(data.get("id") or ""),
                "name": str(data.get("name") or ""),
                "model": str(media.get("model") or ""),
                "licence": licence or "Not recorded in repository",
                "source": path.relative_to(root).as_posix(),
                "note": (
                    f"Declared model licence for {media.get('model')}"
                    if licence and media.get("model")
                    else "Hosted or local provider terms; review before redistribution"
                    if not licence
                    else "Declared in integration definition"
                ),
            }
        )
    return entries


def collect_native_build_dependencies(root: Path) -> list[dict[str, str]]:
    """List direct native build declarations without guessing resolution or licence."""
    base = root / "ui" / "native" / "capacitor-native"
    entries: list[dict[str, str]] = []

    gradle = base / "android" / "build.gradle"
    if gradle.is_file():
        text = gradle.read_text(encoding="utf-8")
        defaults = {
            match.group(1): match.group(2)
            for match in re.finditer(
                r"^\s*(\w+)\s*=\s*rootProject\.hasProperty\([^)]*\)\s*\?"
                r"\s*rootProject\.ext\.\w+\s*:\s*['\"]([^'\"]+)['\"]",
                text,
                re.MULTILINE,
            )
        }
        for match in re.finditer(
            r"^\s*(classpath|implementation|testImplementation|androidTestImplementation|"
            r"annotationProcessor)\s+['\"]([^'\"]+)['\"]",
            text,
            re.MULTILINE,
        ):
            configuration, coordinate = match.groups()
            if coordinate.startswith("project(") or "fileTree" in coordinate:
                continue
            parts = coordinate.split(":")
            if len(parts) != 3:
                raise RuntimeError(f"unsupported Android Gradle dependency: {coordinate}")
            group, artifact, version = parts
            version = re.sub(
                r"\$\{?(\w+)\}?",
                lambda token: defaults.get(token.group(1), token.group(0)),
                version,
            )
            entries.append(
                {
                    "ecosystem": "maven",
                    "name": f"{group}:{artifact}",
                    "version": version,
                    "configuration": configuration,
                    "source": gradle.relative_to(root).as_posix(),
                    "note": "Declared in Android build script; not lock-resolved",
                }
            )

    podspec = base / "StoryforgeCapacitorNative.podspec"
    if podspec.is_file():
        text = podspec.read_text(encoding="utf-8")
        for match in re.finditer(
            r"^\s*s\.dependency\s+['\"]([^'\"]+)['\"]"
            r"(?:\s*,\s*['\"]([^'\"]+)['\"])?",
            text,
            re.MULTILINE,
        ):
            name, version = match.groups()
            entries.append(
                {
                    "ecosystem": "cocoapods",
                    "name": name,
                    "version": version or "Unspecified",
                    "configuration": "pod",
                    "source": podspec.relative_to(root).as_posix(),
                    "note": "Declared in CocoaPods podspec; not lock-resolved",
                }
            )

    swift = base / "Package.swift"
    if swift.is_file():
        text = swift.read_text(encoding="utf-8")
        for match in re.finditer(
            r"\.package\(\s*url:\s*\"([^\"]+)\"\s*,\s*from:\s*\"([^\"]+)\"\s*\)",
            text,
        ):
            url, version = match.groups()
            name = url.rstrip("/").rsplit("/", 1)[-1].removesuffix(".git")
            entries.append(
                {
                    "ecosystem": "swift",
                    "name": name,
                    "version": f">={version}",
                    "configuration": "package",
                    "source": swift.relative_to(root).as_posix(),
                    "note": "Declared in Swift Package manifest; not lock-resolved",
                }
            )

    entries.sort(
        key=lambda item: (
            item["ecosystem"],
            item["name"],
            item["version"],
            item["configuration"],
        )
    )
    return entries


def load_policy(
    root: Path, policy_path: Path | None
) -> tuple[set[str], dict[tuple[str, str, str], dict[str, Any]]]:
    path = policy_path or (root / DEFAULT_POLICY)
    data = json.loads(path.read_text(encoding="utf-8"))
    allowed = {str(item) for item in data.get("allowed_expressions", [])}
    if not allowed:
        raise RuntimeError(f"{path} has no allowed_expressions")
    fallbacks: dict[tuple[str, str, str], dict[str, Any]] = {}
    for item in data.get("metadata_fallbacks", []):
        key = (
            str(item["ecosystem"]),
            canonical_name(str(item["name"])),
            str(item["version"]),
        )
        fallbacks[key] = item
    return allowed, fallbacks


def load_exceptions(
    root: Path, exceptions_path: Path | None
) -> dict[tuple[str, str, str, str], dict[str, Any]]:
    path = exceptions_path or (root / DEFAULT_EXCEPTIONS)
    if not path.is_file():
        return {}
    data = json.loads(path.read_text(encoding="utf-8"))
    result: dict[tuple[str, str, str, str], dict[str, Any]] = {}
    for item in data.get("exceptions", []):
        for field in ("ecosystem", "name", "version", "licence", "reason", "approved_by", "date"):
            if not str(item.get(field) or "").strip():
                raise RuntimeError(f"{path}: exception entry missing {field}: {item}")
        key = (
            str(item["ecosystem"]),
            canonical_name(str(item["name"])),
            str(item["version"]),
            str(item["licence"]),
        )
        result[key] = item
    return result


def _sort_key(component: dict[str, Any]) -> tuple[str, str, str, str]:
    return (
        str(component["ecosystem"]),
        str(component["name"]).lower(),
        str(component["version"]),
        str(component["licence"]),
    )


def _sbom_component(component: dict[str, Any]) -> dict[str, Any]:
    ecosystem = str(component["ecosystem"])
    name = str(component["name"])
    version = str(component["version"])
    ref = purl(ecosystem, name, version)
    if component.get("firstParty"):
        licenses: list[dict[str, Any]] = [{"license": {"name": "Proprietary"}}]
    else:
        licenses = [{"expression": component["licence"]}]
    entry: dict[str, Any] = {
        "type": "library",
        "bom-ref": ref,
        "name": name,
        "version": version,
        "purl": ref,
        "licenses": licenses,
    }
    hashes = sorted(component["hashes"])
    if hashes:
        entry["hashes"] = [{"alg": algorithm, "content": digest} for algorithm, digest in hashes]
    properties = [{"name": "storyforge:ecosystem", "value": ecosystem}]
    if component["sets"]:
        properties.append(
            {"name": "storyforge:lock-sets", "value": ",".join(sorted(component["sets"]))}
        )
    properties.append(
        {"name": "storyforge:direct", "value": "true" if component["direct"] else "false"}
    )
    entry["properties"] = properties
    return entry


def _markdown_escape(value: str) -> str:
    return value.replace("|", "\\|").replace("\n", " ")


def render_markdown(inventory: dict[str, Any]) -> str:
    summary = inventory["summary"]
    lines = [
        "# Third-party licence inventory",
        "",
        "Generated by `scripts/generate_supply_chain_evidence.py` from the committed",
        "lock files and restored NuGet metadata. This is an engineering inventory,",
        "not legal advice or a licence clearance opinion.",
        "",
        f"- Components: **{summary['components']}**",
        f"- Licences allowed by policy: **{summary['allowed']}**",
        f"- First-party components under the root LICENSE: **{summary['firstParty']}**",
        f"- Reviewed exceptions: **{summary['exceptions']}**",
        f"- Integration definitions: **{summary['integrationDefinitions']}**",
        f"- Native build dependency declarations: **{summary['nativeBuildDependencies']}**",
        "",
        f"Policy: `{inventory['policy']}`; exceptions: `{inventory['exceptions']}`.",
        "",
        "## Components",
        "",
        "| Ecosystem | Package | Version | Licence | Direct | Source / notes |",
        "| --- | --- | --- | --- | --- | --- |",
    ]
    for component in inventory["components"]:
        notes = "; ".join(sorted(component.get("notes", [])))
        source = ", ".join(sorted(component.get("sources", [])))
        detail = " — ".join(item for item in (source, notes) if item)
        lines.append(
            "| "
            + " | ".join(
                _markdown_escape(str(value))
                for value in (
                    component["ecosystem"],
                    component["name"],
                    component["version"],
                    component["licence"],
                    "yes" if component["direct"] else "transitive",
                    detail,
                )
            )
            + " |"
        )
    lines.extend(
        [
            "",
            "## Native build dependency declarations",
            "",
            "These direct declarations are read from the native plugin build files.",
            "They are not lock-resolved packages, have no verified licence here, and",
            "are not part of the component allowlist. Verify them when a native shell",
            "or plugin build is released.",
            "",
            "| Ecosystem | Package | Version | Configuration | Source | Note |",
            "| --- | --- | --- | --- | --- | --- |",
        ]
    )
    for item in inventory["nativeBuildDependencies"]:
        lines.append(
            "| "
            + " | ".join(
                _markdown_escape(str(item[field]))
                for field in ("ecosystem", "name", "version", "configuration", "source", "note")
            )
            + " |"
        )
    lines.extend(
        [
            "",
            "## Provider, model and media integrations",
            "",
            "Declarations come from `integrations/**/integration.yaml`. Provider",
            "services and models are governed by their own terms; these entries are",
            "not third-party code packages and are not covered by the dependency",
            "licence allowlist.",
            "",
            "| Kind | Id | Model | Declared licence | Source | Note |",
            "| --- | --- | --- | --- | --- | --- |",
        ]
    )
    for item in inventory["integrationDefinitions"]:
        lines.append(
            "| "
            + " | ".join(
                _markdown_escape(str(item[field]))
                for field in ("kind", "id", "model", "licence", "source", "note")
            )
            + " |"
        )
    lines.extend(
        [
            "",
            "## Known limits",
            "",
            "- Python versions and hashes come from the four committed hashed lock",
            "  files; licence metadata comes from the committed PyPI metadata snapshot",
            "  for each exact locked version. Refresh the snapshot when Python locks",
            "  change. A package's declared metadata is not a legal review of its files.",
            "- NuGet versions, hashes and dependency edges come from",
            "  `packages.lock.json`; licences come from the restored `.nuspec`.",
            "  Historical packages with only a licence URL use the documented",
            "  metadata fallback in the policy file.",
            "- The self-contained .NET runtime packs selected for a RID-specific",
            "  publish are not in the committed `packages.lock.json` files, and the",
            "  bundled Python runtime is supplied by the operator. Neither is",
            "  enumerated here; record them with the release package when needed.",
            "- The Capacitor native plugin and Capacitor native bridge packages are",
            "  covered. Direct native build declarations are listed separately above;",
            "  Android Gradle, CocoaPods and Swift Package transitive graphs are not",
            "  resolved because native application projects are not built or locked",
            "  in this repository.",
            "- Python lock files flatten dependency relationships; this SBOM records",
            "  the direct/transitive designation from `pyproject.toml` but not",
            "  per-edge Python relationships. Optional manual engine installs and",
            "  downloaded model weights are not in the lock files.",
            "",
        ]
    )
    return "\n".join(lines)


def generate_evidence(
    root: Path = ROOT,
    output_dir: Path = DEFAULT_OUTPUT,
    nuget_cache: Path = DEFAULT_NUGET_CACHE,
    policy_path: Path | None = None,
    exceptions_path: Path | None = None,
    python_metadata_provider: Callable[[str, str], dict[str, Any]] | None = None,
    pypi_snapshot_path: Path | None = None,
    source_revision: str | None = None,
    artifact_paths: list[Path] | None = None,
) -> dict[str, Any]:
    allowed, fallbacks = load_policy(root, policy_path)
    exceptions = load_exceptions(root, exceptions_path)
    components: dict[tuple[str, str, str], dict[str, Any]] = {}
    root_refs = set()
    root_refs |= collect_nuget(root, nuget_cache, components)
    root_refs |= collect_npm(root, components)
    if python_metadata_provider is None:
        snapshot = load_pypi_snapshot(root, pypi_snapshot_path)
        python_metadata_provider = snapshot_provider(snapshot)
    root_refs |= collect_python(root, python_metadata_provider, components)

    warnings: list[str] = []
    violations: list[str] = []
    for key, component in components.items():
        if component.get("firstParty"):
            component["licenceStatus"] = "first-party"
            component["notes"].add(
                "first-party local package under the root proprietary LICENSE; "
                "not a third-party dependency"
            )
            continue
        if component["licence"] == "NOASSERTION" and key in fallbacks:
            fallback = fallbacks[key]
            component["licence"] = str(fallback["expression"])
            component["notes"].add(
                f"metadata fallback: {fallback.get('source', 'policy')}"
            )
        expression = str(component["licence"])
        if not valid_licence_expression(expression):
            component["licenceStatus"] = "blocked"
            violations.append(
                f"{key[0]} {component['name']} {component['version']}: malformed licence "
                f"expression {expression!r}"
            )
            continue
        if licence_expression_allowed(expression, allowed):
            component["licenceStatus"] = "allowed"
            continue
        exception_key = (key[0], key[1], key[2], expression)
        exception = exceptions.get(exception_key)
        if exception:
            component["licenceStatus"] = "exception"
            component["notes"].add(
                f"reviewed exception: {exception['reason']} (approved by "
                f"{exception['approved_by']}, {exception['date']})"
            )
            warnings.append(
                f"{key[0]} {component['name']} {component['version']}: "
                f"{expression} allowed by exception"
            )
        else:
            component["licenceStatus"] = "blocked"
            violations.append(
                f"{key[0]} {component['name']} {component['version']}: {expression} (sources: "
                f"{', '.join(sorted(component['sources']))})"
            )

    inventory_components = []
    sbom_components = []
    dependency_map: dict[str, set[str]] = {}
    all_refs = {
        key: purl(
            str(components[key]["ecosystem"]),
            str(components[key]["name"]),
            str(components[key]["version"]),
        )
        for key in components
    }
    ref_counts = Counter(all_refs.values())
    duplicate_refs = sorted(ref for ref, count in ref_counts.items() if count > 1)
    if duplicate_refs:
        raise RuntimeError(
            "duplicate SBOM bom-ref values (check component identity mapping): "
            + ", ".join(duplicate_refs)
        )
    missing_root = sorted(key for key in root_refs if key not in all_refs)
    if missing_root:
        raise RuntimeError(f"root dependency is not in the component inventory: {missing_root}")
    for component in components.values():
        missing_deps = sorted(dep for dep in component["depends"] if dep not in all_refs)
        if missing_deps:
            raise RuntimeError(
                f"{component['ecosystem']} {component['name']} {component['version']} has "
                f"unresolved dependency references: {missing_deps}"
            )
    for key in sorted(components, key=lambda item: _sort_key(components[item])):
        component = components[key]
        ref = all_refs[key]
        sbom_components.append(_sbom_component(component))
        inventory_components.append(
            {
                "ecosystem": component["ecosystem"],
                "name": component["name"],
                "version": component["version"],
                "licence": component["licence"],
                "licenceStatus": component["licenceStatus"],
                "direct": component["direct"],
                "sets": sorted(component["sets"]),
                "sources": sorted(component["sources"]),
                "notes": sorted(component["notes"]),
            }
        )
        depends = {all_refs[dep_key] for dep_key in component["depends"]}
        if depends:
            dependency_map[ref] = depends

    root_dependencies = {all_refs[key] for key in root_refs}
    dependencies = [{"ref": "storyforge", "dependsOn": sorted(root_dependencies)}]
    for ref in sorted(dependency_map):
        dependencies.append({"ref": ref, "dependsOn": sorted(dependency_map[ref])})
    integrations = collect_integrations(root)
    native_build = collect_native_build_dependencies(root)
    counts: dict[str, int] = {}
    for component in components.values():
        ecosystem = str(component["ecosystem"])
        counts[ecosystem] = counts.get(ecosystem, 0) + 1
    summary = {
        "components": len(components),
        "byEcosystem": dict(sorted(counts.items())),
        "allowed": sum(1 for item in components.values() if item["licenceStatus"] == "allowed"),
        "firstParty": sum(
            1 for item in components.values() if item["licenceStatus"] == "first-party"
        ),
        "exceptions": sum(
            1 for item in components.values() if item["licenceStatus"] == "exception"
        ),
        "violations": len(violations),
        "integrationDefinitions": len(integrations),
        "nativeBuildDependencies": len(native_build),
    }
    inventory = {
        "schemaVersion": 1,
        "generatedBy": "scripts/generate_supply_chain_evidence.py",
        "policy": DEFAULT_POLICY.as_posix(),
        "exceptions": DEFAULT_EXCEPTIONS.as_posix(),
        "summary": summary,
        "components": inventory_components,
        "integrationDefinitions": integrations,
        "nativeBuildDependencies": native_build,
        "nativeCoverageNote": (
            "The local Capacitor plugin and Capacitor npm bridge packages are covered. "
            "Android Gradle/CocoaPods/Swift PM transitive graphs are not locked or built here."
        ),
    }
    metadata: dict[str, Any] = {
        "tools": [
            {
                "vendor": "StoryForge",
                "name": "generate_supply_chain_evidence.py",
                "version": "1",
            }
        ],
        "component": {
            "type": "application",
            "bom-ref": "storyforge",
            "name": "StoryForge",
        },
    }
    if source_revision:
        inventory["sourceRevision"] = source_revision
        metadata["properties"] = [
            {"name": "storyforge:source-revision", "value": source_revision}
        ]
    sbom = {
        "bomFormat": "CycloneDX",
        "specVersion": "1.5",
        "version": 1,
        "metadata": metadata,
        "components": sbom_components,
        "dependencies": dependencies,
    }
    if violations:
        raise LicencePolicyError(violations)
    output_dir.mkdir(parents=True, exist_ok=True)
    (output_dir / "sbom.cdx.json").write_text(
        json.dumps(sbom, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )
    (output_dir / "licence-inventory.json").write_text(
        json.dumps(inventory, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )
    (output_dir / "licence-inventory.md").write_text(render_markdown(inventory), encoding="utf-8")
    manifest: dict[str, Any] = {
        "schemaVersion": 1,
        "generatedBy": "scripts/generate_supply_chain_evidence.py",
        "evidence": [
            {"name": name, "sha256": _sha256_file(output_dir / name)}
            for name in ("sbom.cdx.json", "licence-inventory.json", "licence-inventory.md")
        ],
        "artifacts": [],
    }
    if source_revision:
        manifest["sourceRevision"] = source_revision
    seen_artifacts: set[str] = set()
    for supplied in artifact_paths or []:
        path = supplied if supplied.is_absolute() else (Path.cwd() / supplied)
        path = path.resolve()
        if not path.is_file():
            raise RuntimeError(f"release artifact not found: {supplied}")
        if path.name in seen_artifacts:
            raise RuntimeError(f"duplicate release artifact name: {path.name}")
        seen_artifacts.add(path.name)
        manifest["artifacts"].append(
            {"name": path.name, "sha256": _sha256_file(path)}
        )
    manifest["artifacts"].sort(key=lambda item: item["name"])
    (output_dir / "release-evidence.json").write_text(
        json.dumps(manifest, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )
    for warning in warnings:
        print(f"::warning::{warning}")
    print(
        f"Wrote supply-chain evidence for {len(components)} components "
        f"({summary['byEcosystem']}); exceptions={summary['exceptions']}."
    )
    return {
        "inventory": inventory,
        "sbom": sbom,
        "warnings": warnings,
        "releaseEvidence": manifest,
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=ROOT)
    parser.add_argument("--output-dir", type=Path, default=None)
    parser.add_argument("--nuget-cache", type=Path, default=DEFAULT_NUGET_CACHE)
    parser.add_argument("--policy", type=Path, default=None)
    parser.add_argument("--exceptions", type=Path, default=None)
    parser.add_argument("--pypi-snapshot", type=Path, default=None)
    parser.add_argument(
        "--artifact",
        action="append",
        type=Path,
        default=[],
        help="built release artifact to hash into release-evidence.json (repeatable)",
    )
    parser.add_argument(
        "--refresh-pypi-metadata",
        action="store_true",
        help="fetch PyPI licence metadata for locked versions and update the snapshot",
    )
    parser.add_argument(
        "--source-revision",
        default=None,
        help="commit or build revision to record in the evidence (for example GITHUB_SHA)",
    )
    arguments = parser.parse_args(argv)
    root = arguments.root.resolve()
    output_dir = arguments.output_dir or (root / "dist" / "supply-chain")
    snapshot_path = arguments.pypi_snapshot or (root / DEFAULT_PYPI_SNAPSHOT)
    try:
        if arguments.refresh_pypi_metadata:
            refresh_pypi_snapshot(root, snapshot_path)
        generate_evidence(
            root=root,
            output_dir=output_dir,
            nuget_cache=arguments.nuget_cache,
            policy_path=arguments.policy,
            exceptions_path=arguments.exceptions,
            pypi_snapshot_path=snapshot_path,
            source_revision=arguments.source_revision,
            artifact_paths=arguments.artifact,
        )
    except LicencePolicyError as error:
        for violation in error.violations:
            print(f"::error::licence policy: {violation}", file=sys.stderr)
        print(
            "Add a reviewed exception to docs/supply-chain/licence-exceptions.json "
            "only after legal review, or remove the dependency.",
            file=sys.stderr,
        )
        return 1
    except RuntimeError as error:
        print(f"::error::{error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
