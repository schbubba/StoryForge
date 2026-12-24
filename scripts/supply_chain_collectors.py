"""Collect Python, NuGet, npm, integration and native build components."""

from __future__ import annotations

import base64
import hashlib
import json
import re
import time
import tomllib
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from collections.abc import Callable
from pathlib import Path
from typing import Any

try:
    from scripts.supply_chain_policy import canonical_name, normalize_python_licence
except ModuleNotFoundError:  # direct script execution
    from supply_chain_policy import canonical_name, normalize_python_licence

DEFAULT_PYPI_SNAPSHOT = Path("docs/supply-chain/pypi-licence-metadata.json")
PYPI_URL = "https://pypi.org/pypi/{name}/{version}/json"
TIMEOUT_SECONDS = 30.0

PYTHON_LOCKS = {
    "runtime": ("requirements-runtime.txt", (), True),
    "mcp": ("requirements-mcp.txt", ("mcp",), True),
    "build": ("requirements-build.txt", (), False),
    "ci": ("requirements-ci.txt", ("dev", "mcp"), True),
    "audit": ("requirements-audit.txt", ("audit",), False),
}

REQUIREMENT = re.compile(r"^([A-Za-z0-9_.-]+)==(\S+)(?:\s*;\s*(.+?))?$")
NAME_TOKEN = re.compile(r"^\s*([A-Za-z0-9_.-]+)")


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


_NPM_NATIVE_PATH = "native/capacitor-native"


def _collect_npm_native(
    root: Path, components: dict[tuple[str, str, str], dict[str, Any]]
) -> tuple[str, str, str]:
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
    return native_key


def _npm_path_maps(
    packages: dict[str, Any],
    native_key: tuple[str, str, str],
    components: dict[tuple[str, str, str], dict[str, Any]],
) -> tuple[
    dict[str, tuple[str, str, str]],
    dict[str, tuple[str, str, str]],
    dict[str, tuple[str, str, str]],
]:
    link_paths: dict[str, tuple[str, str, str]] = {}
    workspace_paths: dict[str, tuple[str, str, str]] = {}
    if _NPM_NATIVE_PATH in packages:
        workspace_paths[_NPM_NATIVE_PATH] = native_key
    for package_path, meta in packages.items():
        if not package_path or not isinstance(meta, dict) or not meta.get("link"):
            continue
        resolved = str(meta.get("resolved") or "")
        if resolved != _NPM_NATIVE_PATH:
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
    return link_paths, workspace_paths, path_keys


def _npm_resolved_key(
    path: str | None,
    link_paths: dict[str, tuple[str, str, str]],
    path_keys: dict[str, tuple[str, str, str]],
) -> tuple[str, str, str] | None:
    if path is None:
        return None
    return link_paths.get(path) or path_keys.get(path)


def _npm_direct_refs(
    packages: dict[str, Any],
    link_paths: dict[str, tuple[str, str, str]],
    path_keys: dict[str, tuple[str, str, str]],
    components: dict[tuple[str, str, str], dict[str, Any]],
) -> set[tuple[str, str, str]]:
    root_meta = packages[""]
    root_dependencies = {
        **(root_meta.get("dependencies") or {}),
        **(root_meta.get("devDependencies") or {}),
        **(root_meta.get("optionalDependencies") or {}),
    }
    direct_refs: set[tuple[str, str, str]] = set()
    for dependency in sorted(root_dependencies):
        resolved = _resolve_npm_dependency(packages, "", dependency)
        key = _npm_resolved_key(resolved, link_paths, path_keys)
        if key is None:
            raise RuntimeError(
                f"ui/package-lock.json: root dependency {dependency} does not resolve "
                f"(resolved path: {resolved!r})"
            )
        direct_refs.add(key)
        components[key]["direct"] = True
    return direct_refs


def _connect_npm_dependencies(
    packages: dict[str, Any],
    workspace_paths: dict[str, tuple[str, str, str]],
    link_paths: dict[str, tuple[str, str, str]],
    path_keys: dict[str, tuple[str, str, str]],
    components: dict[tuple[str, str, str], dict[str, Any]],
) -> None:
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
            target = _npm_resolved_key(resolved, link_paths, path_keys)
            if target is None:
                raise RuntimeError(
                    f"ui/package-lock.json: {package_path} dependency {dependency} "
                    f"resolved to unknown path {resolved!r}"
                )
            components[key]["depends"].add(target)


def collect_npm(
    root: Path,
    components: dict[tuple[str, str, str], dict[str, Any]],
) -> set[tuple[str, str, str]]:
    lock_path = root / "ui" / "package-lock.json"
    data = json.loads(lock_path.read_text(encoding="utf-8"))
    packages = data.get("packages", {})
    if not isinstance(packages, dict) or "" not in packages:
        raise RuntimeError("ui/package-lock.json has no packages map")
    native_key = _collect_npm_native(root, components)
    link_paths, workspace_paths, path_keys = _npm_path_maps(packages, native_key, components)
    direct_refs = _npm_direct_refs(packages, link_paths, path_keys, components)
    _connect_npm_dependencies(packages, workspace_paths, link_paths, path_keys, components)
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


def collect_all(
    root: Path,
    nuget_cache: Path,
    python_metadata_provider: Callable[[str, str], dict[str, Any]] | None,
    pypi_snapshot_path: Path | None,
    components: dict[tuple[str, str, str], dict[str, Any]],
) -> set[tuple[str, str, str]]:
    root_refs: set[tuple[str, str, str]] = set()
    root_refs |= collect_nuget(root, nuget_cache, components)
    root_refs |= collect_npm(root, components)
    if python_metadata_provider is None:
        snapshot = load_pypi_snapshot(root, pypi_snapshot_path)
        python_metadata_provider = snapshot_provider(snapshot)
    root_refs |= collect_python(root, python_metadata_provider, components)
    return root_refs
