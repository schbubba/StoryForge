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
import os
import sys
from collections.abc import Callable
from pathlib import Path
from typing import Any

try:
    from scripts.supply_chain_collectors import (
        DEFAULT_PYPI_SNAPSHOT,
        NAME_TOKEN,
        PYPI_URL,
        PYTHON_LOCKS,
        REQUIREMENT,
        TIMEOUT_SECONDS,
        _b64_hex,
        _component,
        _integrity_hashes,
        _nuspec_metadata,
        _resolve_npm_dependency,
        _sbom_component,
        _sha256_file,
        _sort_key,
        collect_all,
        collect_integrations,
        collect_native_build_dependencies,
        collect_npm,
        collect_nuget,
        collect_python,
        declared_direct,
        fetch_pypi_metadata,
        load_pypi_snapshot,
        parse_requirements,
        purl,
        refresh_pypi_snapshot,
        snapshot_provider,
    )
    from scripts.supply_chain_policy import (
        CLASSIFIER_LICENSES,
        DEFAULT_EXCEPTIONS,
        DEFAULT_POLICY,
        LICENSE_ALIASES,
        TOKEN,
        LicencePolicyError,
        canonical_name,
        classify_licences,
        expression_tokens,
        licence_expression_allowed,
        load_exceptions,
        load_policy,
        normalize_python_licence,
        valid_licence_expression,
    )
    from scripts.supply_chain_report import (
        _markdown_escape,
        build_evidence_documents,
        render_markdown,
        write_evidence_outputs,
    )
except ModuleNotFoundError:  # direct script execution
    from supply_chain_collectors import (
        DEFAULT_PYPI_SNAPSHOT,
        NAME_TOKEN,
        PYPI_URL,
        PYTHON_LOCKS,
        REQUIREMENT,
        TIMEOUT_SECONDS,
        _b64_hex,
        _component,
        _integrity_hashes,
        _nuspec_metadata,
        _resolve_npm_dependency,
        _sbom_component,
        _sha256_file,
        _sort_key,
        collect_all,
        collect_integrations,
        collect_native_build_dependencies,
        collect_npm,
        collect_nuget,
        collect_python,
        declared_direct,
        fetch_pypi_metadata,
        load_pypi_snapshot,
        parse_requirements,
        purl,
        refresh_pypi_snapshot,
        snapshot_provider,
    )
    from supply_chain_policy import (
        CLASSIFIER_LICENSES,
        DEFAULT_EXCEPTIONS,
        DEFAULT_POLICY,
        LICENSE_ALIASES,
        TOKEN,
        LicencePolicyError,
        canonical_name,
        classify_licences,
        expression_tokens,
        licence_expression_allowed,
        load_exceptions,
        load_policy,
        normalize_python_licence,
        valid_licence_expression,
    )
    from supply_chain_report import (
        _markdown_escape,
        build_evidence_documents,
        render_markdown,
        write_evidence_outputs,
    )

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_OUTPUT = ROOT / "dist" / "supply-chain"
DEFAULT_NUGET_CACHE = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget" / "packages"))

__all__ = [
    "ROOT",
    "DEFAULT_POLICY",
    "DEFAULT_EXCEPTIONS",
    "DEFAULT_PYPI_SNAPSHOT",
    "DEFAULT_OUTPUT",
    "DEFAULT_NUGET_CACHE",
    "PYPI_URL",
    "TIMEOUT_SECONDS",
    "PYTHON_LOCKS",
    "LICENSE_ALIASES",
    "CLASSIFIER_LICENSES",
    "TOKEN",
    "REQUIREMENT",
    "NAME_TOKEN",
    "LicencePolicyError",
    "canonical_name",
    "purl",
    "_component",
    "_b64_hex",
    "_sha256_file",
    "_integrity_hashes",
    "expression_tokens",
    "licence_expression_allowed",
    "valid_licence_expression",
    "normalize_python_licence",
    "load_pypi_snapshot",
    "snapshot_provider",
    "refresh_pypi_snapshot",
    "fetch_pypi_metadata",
    "parse_requirements",
    "declared_direct",
    "collect_python",
    "_nuspec_metadata",
    "collect_nuget",
    "_resolve_npm_dependency",
    "collect_npm",
    "collect_integrations",
    "collect_native_build_dependencies",
    "load_policy",
    "load_exceptions",
    "_sort_key",
    "_sbom_component",
    "_markdown_escape",
    "render_markdown",
    "generate_evidence",
    "main",
]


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
    root_refs = collect_all(
        root,
        nuget_cache,
        python_metadata_provider,
        pypi_snapshot_path,
        components,
    )
    warnings, violations = classify_licences(components, allowed, fallbacks, exceptions)
    inventory, sbom, summary = build_evidence_documents(
        components,
        root_refs,
        root,
        source_revision,
        violations,
    )
    if violations:
        raise LicencePolicyError(violations)
    manifest = write_evidence_outputs(
        output_dir,
        inventory,
        sbom,
        artifact_paths,
        source_revision,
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
    output_dir = arguments.output_dir or (root / DEFAULT_OUTPUT)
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
