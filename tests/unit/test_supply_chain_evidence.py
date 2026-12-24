"""Offline tests for the SBOM and licence-inventory generator."""

from __future__ import annotations

import base64
import hashlib
import json
from pathlib import Path
from typing import Any

import pytest

from scripts import generate_supply_chain_evidence as evidence

ROOT = Path(__file__).resolve().parents[2]
SHA256_HASH = "a" * 64
CONTENT_HASH = base64.b64encode(b"demo-content").decode("ascii")
NPM_HASH = base64.b64encode(b"npm-content").decode("ascii")


def _write(path: Path, content: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8")


def _nuspec(identifier: str, version: str, metadata: str) -> str:
    return (
        '<?xml version="1.0" encoding="utf-8"?>\n'
        '<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">\n'
        f"  <metadata><id>{identifier}</id><version>{version}</version>{metadata}</metadata>\n"
        "</package>\n"
    )


def _requirements(*entries: tuple[str, str]) -> str:
    return "".join(
        f"{name}=={version} \\\n    --hash=sha256:{SHA256_HASH}\n" for name, version in entries
    )


def _fixture(tmp_path: Path) -> tuple[Path, dict[str, Any]]:
    root = tmp_path / "repo"
    cache = tmp_path / "nuget"
    policy = {
        "schemaVersion": 1,
        "allowed_expressions": ["MIT", "Apache-2.0", "CC0-1.0"],
        "metadata_fallbacks": [
            {
                "ecosystem": "nuget",
                "name": "Legacy.Package",
                "version": "1.0.0",
                "expression": "MIT",
                "source": "https://example.invalid/legacy-licence",
            }
        ],
    }
    _write(root / "docs/supply-chain/licence-policy.json", json.dumps(policy))
    _write(
        root / "docs/supply-chain/licence-exceptions.json",
        json.dumps({"schemaVersion": 1, "exceptions": []}),
    )
    _write(
        root / "pyproject.toml",
        '[build-system]\nrequires = ["build-demo"]\nbuild-backend = "build_demo"\n'
        '[project]\nname = "fixture"\nversion = "0.1.0"\n'
        'dependencies = ["demo-py>=1"]\n'
        "[project.optional-dependencies]\n"
        'dev = ["pytest-demo"]\n'
        "mcp = []\n"
        'audit = ["pip-audit-demo"]\n',
    )
    _write(
        root / "requirements-runtime.txt",
        _requirements(("demo-py", "1.0.0"), ("demo-transitive", "2.0.0")),
    )
    _write(root / "requirements-mcp.txt", _requirements(("demo-py", "1.0.0")))
    _write(
        root / "requirements-build.txt",
        _requirements(("build-demo", "5.0.0"), ("build-transitive", "6.0.0")),
    )
    _write(
        root / "requirements-ci.txt",
        _requirements(("demo-py", "1.0.0"), ("pytest-demo", "4.0.0")),
    )
    _write(root / "requirements-audit.txt", _requirements(("pip-audit-demo", "3.0.0")))
    _write(
        root / "dotnet/src/App/packages.lock.json",
        json.dumps(
            {
                "version": 1,
                "dependencies": {
                    "net8.0": {
                        "Demo.NuGet": {
                            "type": "Direct",
                            "requested": "[1.0.0, )",
                            "resolved": "1.0.0",
                            "contentHash": CONTENT_HASH,
                            "dependencies": {"Demo.Transitive": "2.0.0"},
                        },
                        "Demo.Transitive": {
                            "type": "Transitive",
                            "resolved": "2.0.0",
                            "contentHash": CONTENT_HASH,
                        },
                        "Legacy.Package": {
                            "type": "Direct",
                            "resolved": "1.0.0",
                            "contentHash": CONTENT_HASH,
                        },
                    }
                },
            }
        ),
    )
    _write(
        cache / "demo.nuget/1.0.0/demo.nuget.nuspec",
        _nuspec("Demo.NuGet", "1.0.0", '<license type="expression">MIT</license>'),
    )
    _write(
        cache / "demo.transitive/2.0.0/demo.transitive.nuspec",
        _nuspec("Demo.Transitive", "2.0.0", '<license type="expression">Apache-2.0</license>'),
    )
    _write(
        cache / "legacy.package/1.0.0/legacy.package.nuspec",
        _nuspec("Legacy.Package", "1.0.0", "<licenseUrl>https://example.invalid</licenseUrl>"),
    )
    _write(
        root / "ui/native/capacitor-native/package.json",
        json.dumps(
            {
                "name": "@storyforge/capacitor-native",
                "version": "0.1.0",
                "license": "UNLICENSED",
            }
        ),
    )
    _write(
        root / "ui/package-lock.json",
        json.dumps(
            {
                "name": "fixture-ui",
                "lockfileVersion": 3,
                "packages": {
                    "": {
                        "name": "fixture-ui",
                        "dependencies": {
                            "demo-ui": "^1.0.0",
                            "@storyforge/capacitor-native": "file:native/capacitor-native",
                        },
                        "devDependencies": {"demo-dev": "^1.0.0"},
                    },
                    "node_modules/demo-ui": {
                        "version": "1.2.3",
                        "license": "MIT",
                        "integrity": f"sha512-{NPM_HASH}",
                        "dependencies": {"demo-ui-dep": "^1.0.0"},
                    },
                    "node_modules/demo-ui-dep": {
                        "version": "1.5.0",
                        "license": "Apache-2.0",
                        "integrity": f"sha512-{NPM_HASH}",
                    },
                    "node_modules/demo-dev": {
                        "version": "2.0.0",
                        "license": "MIT",
                        "integrity": f"sha512-{NPM_HASH}",
                        "dev": True,
                    },
                    "node_modules/@storyforge/capacitor-native": {
                        "resolved": "native/capacitor-native",
                        "link": True,
                    },
                    "native/capacitor-native": {
                        "name": "@storyforge/capacitor-native",
                        "version": "0.1.0",
                        "license": "UNLICENSED",
                    },
                },
            }
        ),
    )
    _write(
        root / "integrations/media/demo/integration.yaml",
        "kind: media\nid: demo\nname: Demo\nmedia:\n  model: demo-model\n  licence: CC0-1.0\n",
    )
    _write(
        root / "integrations/inference/plain/integration.yaml",
        "kind: inference\nid: plain\nname: Plain\n",
    )
    metadata = {
        "demo-py": {"license_expression": "MIT"},
        "demo-transitive": {"license": "Apache 2.0"},
        "pytest-demo": {"classifiers": ["License :: OSI Approved :: MIT License"]},
        "pip-audit-demo": {"license_expression": "MIT"},
        "build-demo": {"license_expression": "MIT"},
        "build-transitive": {"license_expression": "MIT"},
    }
    return root, metadata


def _provider(metadata: dict[str, Any]):
    def provide(name: str, version: str) -> dict[str, Any]:
        assert version
        return metadata[name]

    return provide


def test_expression_evaluation_and_normalization() -> None:
    assert evidence.licence_expression_allowed("MIT OR Apache-2.0", {"MIT"}) is True
    assert evidence.licence_expression_allowed("MIT AND Apache-2.0", {"MIT"}) is False
    assert evidence.licence_expression_allowed("(MIT OR Apache-2.0) AND MIT", {"MIT"}) is True
    assert evidence.licence_expression_allowed("NOASSERTION", {"MIT"}) is False
    assert evidence.licence_expression_allowed("MIT OR", {"MIT"}) is False
    assert evidence.valid_licence_expression("MIT OR Apache-2.0") is True
    assert evidence.valid_licence_expression("MIT AND (Apache-2.0 OR ISC)") is True
    assert evidence.valid_licence_expression("MIT OR") is False
    assert evidence.valid_licence_expression("MIT/Apache") is False
    assert evidence.valid_licence_expression("") is False

    assert evidence.normalize_python_licence({"license_expression": "MIT OR Apache-2.0"}) == (
        "MIT OR Apache-2.0"
    )
    assert evidence.normalize_python_licence({"license": "Apache 2.0"}) == "Apache-2.0"
    assert evidence.normalize_python_licence({"license": "PSF"}) == "PSF-2.0"
    assert evidence.normalize_python_licence(
        {"classifiers": ["License :: OSI Approved :: MIT License"]}
    ) == "MIT"
    assert evidence.normalize_python_licence(
        {
            "license": "Apache License\nVersion 2.0, January 2004\n" + "x" * 80,
            "classifiers": ["License :: OSI Approved :: Apache Software License"],
        }
    ) == "Apache-2.0"
    assert evidence.normalize_python_licence({"license": ""}) == "NOASSERTION"


def test_generates_deterministic_sbom_and_inventory_without_local_paths(tmp_path: Path) -> None:
    root, metadata = _fixture(tmp_path)
    first_dir = tmp_path / "first"
    second_dir = tmp_path / "second"

    first = evidence.generate_evidence(
        root=root,
        output_dir=first_dir,
        nuget_cache=tmp_path / "nuget",
        python_metadata_provider=_provider(metadata),
        source_revision="0123456789abcdef",
    )
    evidence.generate_evidence(
        root=root,
        output_dir=second_dir,
        nuget_cache=tmp_path / "nuget",
        python_metadata_provider=_provider(metadata),
        source_revision="0123456789abcdef",
    )

    for name in (
        "sbom.cdx.json",
        "licence-inventory.json",
        "licence-inventory.md",
        "release-evidence.json",
    ):
        first_bytes = (first_dir / name).read_bytes()
        assert first_bytes == (second_dir / name).read_bytes()
        text = first_bytes.decode("utf-8")
        assert str(tmp_path) not in text
        assert tmp_path.as_posix() not in text
        assert "generatedAt" not in text

    inventory = first["inventory"]
    assert inventory["sourceRevision"] == "0123456789abcdef"
    assert inventory["summary"] == {
        "allowed": 12,
        "firstParty": 1,
        "byEcosystem": {"native": 1, "npm": 3, "nuget": 3, "pypi": 6},
        "components": 13,
        "exceptions": 0,
        "integrationDefinitions": 2,
        "nativeBuildDependencies": 0,
        "violations": 0,
    }
    components = {
        (item["ecosystem"], item["name"], item["version"]): item
        for item in inventory["components"]
    }
    assert components[("nuget", "Demo.NuGet", "1.0.0")]["direct"] is True
    assert components[("nuget", "Demo.Transitive", "2.0.0")]["licence"] == "Apache-2.0"
    legacy = components[("nuget", "Legacy.Package", "1.0.0")]
    assert legacy["licence"] == "MIT"
    assert "metadata fallback" in " ".join(legacy["notes"])
    assert components[("pypi", "demo-py", "1.0.0")]["sets"] == ["ci", "mcp", "runtime"]
    build_demo = components[("pypi", "build-demo", "5.0.0")]
    assert build_demo["sets"] == ["build"]
    assert build_demo["direct"] is True
    build_transitive = components[("pypi", "build-transitive", "6.0.0")]
    assert build_transitive["sets"] == ["build"]
    assert build_transitive["direct"] is False
    assert components[("npm", "demo-ui", "1.2.3")]["direct"] is True
    assert components[("npm", "demo-ui-dep", "1.5.0")]["direct"] is False
    assert components[("npm", "demo-dev", "2.0.0")]["direct"] is True
    native_component = components[("native", "@storyforge/capacitor-native", "0.1.0")]
    assert native_component["direct"] is True
    assert native_component["licence"] == "Proprietary"
    assert native_component["licenceStatus"] == "first-party"
    assert "not a third-party dependency" in " ".join(native_component["notes"])
    integrations = {item["id"]: item for item in inventory["integrationDefinitions"]}
    assert integrations["demo"]["licence"] == "CC0-1.0"
    assert integrations["plain"]["licence"] == "Not recorded in repository"

    sbom = first["sbom"]
    assert sbom["bomFormat"] == "CycloneDX"
    assert sbom["specVersion"] == "1.5"
    assert sbom["metadata"]["properties"] == [
        {"name": "storyforge:source-revision", "value": "0123456789abcdef"}
    ]
    refs = [item["bom-ref"] for item in sbom["components"]]
    assert len(refs) == len(set(refs))
    native_components = [
        item for item in sbom["components"] if item["name"] == "@storyforge/capacitor-native"
    ]
    assert len(native_components) == 1
    assert native_components[0]["licenses"] == [{"license": {"name": "Proprietary"}}]
    by_name = {item["name"]: item for item in sbom["components"]}
    demo_nuget = by_name["Demo.NuGet"]
    assert demo_nuget["bom-ref"] == "pkg:nuget/demo.nuget@1.0.0"
    assert demo_nuget["licenses"] == [{"expression": "MIT"}]
    expected_nuget_hash = base64.b64decode(CONTENT_HASH).hex()
    assert {"alg": "SHA-512", "content": expected_nuget_hash} in demo_nuget["hashes"]
    demo_ui = by_name["demo-ui"]
    expected_npm_hash = base64.b64decode(NPM_HASH).hex()
    assert {"alg": "SHA-512", "content": expected_npm_hash} in demo_ui["hashes"]
    dependencies = {item["ref"]: item["dependsOn"] for item in sbom["dependencies"]}
    assert "pkg:nuget/legacy.package@1.0.0" in dependencies["storyforge"]
    assert "pkg:npm/%40storyforge/capacitor-native@0.1.0" in dependencies["storyforge"]
    assert "pkg:pypi/demo-py@1.0.0" in dependencies["storyforge"]
    assert "pkg:pypi/build-demo@5.0.0" in dependencies["storyforge"]
    assert dependencies["pkg:nuget/demo.nuget@1.0.0"] == [
        "pkg:nuget/demo.transitive@2.0.0"
    ]
    assert dependencies["pkg:npm/demo-ui@1.2.3"] == ["pkg:npm/demo-ui-dep@1.5.0"]
    known = set(refs) | {"storyforge"}
    for item in sbom["dependencies"]:
        assert item["ref"] in known
        assert set(item["dependsOn"]) <= set(refs)


def test_release_evidence_manifest_hashes_evidence_and_artifacts(
    tmp_path: Path,
) -> None:
    root, metadata = _fixture(tmp_path)
    artifact = tmp_path / "storyforge-1.0.0.tar.gz"
    artifact.write_bytes(b"built package archive")
    output = tmp_path / "evidence"

    result = evidence.generate_evidence(
        root=root,
        output_dir=output,
        nuget_cache=tmp_path / "nuget",
        python_metadata_provider=_provider(metadata),
        source_revision="abc123",
        artifact_paths=[artifact],
    )

    manifest = json.loads((output / "release-evidence.json").read_text(encoding="utf-8"))
    assert manifest == result["releaseEvidence"]
    assert manifest["sourceRevision"] == "abc123"
    assert [item["name"] for item in manifest["evidence"]] == [
        "sbom.cdx.json",
        "licence-inventory.json",
        "licence-inventory.md",
    ]
    assert all(len(item["sha256"]) == 64 for item in manifest["evidence"])
    assert manifest["artifacts"] == [
        {
            "name": "storyforge-1.0.0.tar.gz",
            "sha256": hashlib.sha256(b"built package archive").hexdigest(),
        }
    ]
    assert str(tmp_path) not in (output / "release-evidence.json").read_text(encoding="utf-8")


def test_real_native_build_dependencies_are_listed() -> None:
    entries = evidence.collect_native_build_dependencies(ROOT)
    names = {(item["ecosystem"], item["name"], item["version"]) for item in entries}

    assert ("maven", "com.android.tools.build:gradle", "9.4.1") in names
    assert ("maven", "androidx.appcompat:appcompat", "1.8.0") in names
    assert ("maven", "junit:junit", "4.13.2") in names
    assert ("maven", "androidx.test.ext:junit", "1.3.0") in names
    assert ("maven", "androidx.test.espresso:espresso-core", "3.7.0") in names
    assert ("cocoapods", "Capacitor", "Unspecified") in names
    assert ("swift", "capacitor", ">=9.0.0") in names
    assert all(item["note"].endswith("not lock-resolved") for item in entries)
    assert all(not Path(item["source"]).is_absolute() for item in entries)


def test_real_npm_lock_has_unique_refs_and_peer_edges() -> None:
    components: dict[tuple[str, str, str], dict[str, Any]] = {}
    direct = evidence.collect_npm(ROOT, components)

    refs = [
        evidence.purl(item["ecosystem"], item["name"], item["version"])
        for item in components.values()
    ]
    assert len(refs) == len(set(refs))
    native = [
        item for item in components.values() if item["name"] == "@storyforge/capacitor-native"
    ]
    assert len(native) == 1
    assert native[0]["ecosystem"] == "native"
    assert ("native", "@storyforge/capacitor-native", "0.1.0") in direct
    assert native[0]["licence"] == "Proprietary"
    assert native[0]["firstParty"] is True
    react_dom = next(
        item
        for key, item in components.items()
        if key[0] == "npm" and item["name"] == "react-dom"
    )
    react_version = next(
        key[2]
        for key, item in components.items()
        if key[0] == "npm" and item["name"] == "react"
    )
    assert ("npm", "react", react_version) in react_dom["depends"]


def test_real_native_package_declares_proprietary_metadata() -> None:
    native = json.loads(
        (ROOT / "ui/native/capacitor-native/package.json").read_text(encoding="utf-8")
    )
    lock = json.loads((ROOT / "ui/package-lock.json").read_text(encoding="utf-8"))
    podspec = (ROOT / "ui/native/capacitor-native/StoryforgeCapacitorNative.podspec").read_text(
        encoding="utf-8"
    )
    assert native["license"] == "UNLICENSED"
    assert lock["packages"]["native/capacitor-native"]["license"] == "UNLICENSED"
    assert "Proprietary" in podspec
    assert "MIT" not in podspec


def test_unresolved_npm_dependency_fails(tmp_path: Path) -> None:
    root, _ = _fixture(tmp_path)
    lock_path = root / "ui/package-lock.json"
    lock = json.loads(lock_path.read_text(encoding="utf-8"))
    lock["packages"][""]["dependencies"]["missing-package"] = "^1.0.0"
    lock_path.write_text(json.dumps(lock), encoding="utf-8")

    with pytest.raises(RuntimeError, match="missing-package"):
        evidence.collect_npm(root, {})


def test_snapshot_round_trip_and_missing_entry(tmp_path: Path) -> None:
    root, metadata = _fixture(tmp_path)
    snapshot_path = tmp_path / "pypi-snapshot.json"

    assert evidence.refresh_pypi_snapshot(
        root, snapshot_path, metadata_provider=_provider(metadata)
    ) == 6

    result = evidence.generate_evidence(
        root=root,
        output_dir=tmp_path / "from-snapshot",
        nuget_cache=tmp_path / "nuget",
        pypi_snapshot_path=snapshot_path,
    )
    assert result["inventory"]["summary"]["allowed"] == 12
    assert result["inventory"]["summary"]["firstParty"] == 1

    snapshot = json.loads(snapshot_path.read_text(encoding="utf-8"))
    snapshot["packages"] = [
        item for item in snapshot["packages"] if item["name"] != "demo-py"
    ]
    snapshot_path.write_text(json.dumps(snapshot), encoding="utf-8")
    with pytest.raises(RuntimeError, match="missing from the committed licence metadata"):
        evidence.generate_evidence(
            root=root,
            output_dir=tmp_path / "missing",
            nuget_cache=tmp_path / "nuget",
            pypi_snapshot_path=snapshot_path,
        )


def test_blocked_licence_fails_and_exact_exception_warns(tmp_path: Path) -> None:
    root, metadata = _fixture(tmp_path)
    metadata["demo-py"] = {"license_expression": "GPL-3.0-only"}
    output = tmp_path / "blocked"

    with pytest.raises(evidence.LicencePolicyError) as caught:
        evidence.generate_evidence(
            root=root,
            output_dir=output,
            nuget_cache=tmp_path / "nuget",
            python_metadata_provider=_provider(metadata),
        )

    assert any("pypi demo-py 1.0.0: GPL-3.0-only" in item for item in caught.value.violations)
    assert not output.exists()

    exceptions = {
        "schemaVersion": 1,
        "exceptions": [
            {
                "ecosystem": "pypi",
                "name": "demo-py",
                "version": "1.0.0",
                "licence": "GPL-3.0-only",
                "reason": "Fixture review for a blocked licence",
                "approved_by": "Legal fixture",
                "date": "2026-12-23",
            }
        ],
    }
    exceptions_path = root / "docs/supply-chain/licence-exceptions.json"
    exceptions_path.write_text(json.dumps(exceptions), encoding="utf-8")

    result = evidence.generate_evidence(
        root=root,
        output_dir=output,
        nuget_cache=tmp_path / "nuget",
        python_metadata_provider=_provider(metadata),
    )

    assert result["warnings"] == [
        "pypi demo-py 1.0.0: GPL-3.0-only allowed by exception"
    ]
    component = next(
        item
        for item in result["inventory"]["components"]
        if item["ecosystem"] == "pypi" and item["name"] == "demo-py"
    )
    assert component["licenceStatus"] == "exception"
    assert "reviewed exception" in " ".join(component["notes"])
    assert result["inventory"]["summary"]["exceptions"] == 1


def test_exception_requires_approval_fields(tmp_path: Path) -> None:
    root, _ = _fixture(tmp_path)
    exceptions_path = root / "docs/supply-chain/licence-exceptions.json"
    exceptions_path.write_text(
        json.dumps(
            {
                "schemaVersion": 1,
                "exceptions": [
                    {
                        "ecosystem": "pypi",
                        "name": "demo-py",
                        "version": "1.0.0",
                        "licence": "GPL-3.0-only",
                    }
                ],
            }
        ),
        encoding="utf-8",
    )

    with pytest.raises(RuntimeError, match="missing reason"):
        evidence.load_exceptions(root, None)
