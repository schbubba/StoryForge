"""Documentation transfer package consistency (#984, #985, #986).

The compatibility table, docs index, guides and link checker must match the
code constants and the current tree. The tests read the source files offline,
so a version or path change cannot leave the policy quietly stale.
"""

from __future__ import annotations

import json
import re
from pathlib import Path

from inference.contracts import CONTRACT_VERSION
from inference.integrations import SCHEMA_VERSION as INTEGRATION_SCHEMA_VERSION
from inference.storage.database import SCHEMA_VERSION as RUNTIME_DATABASE_SCHEMA_VERSION
from inference.workflow import WORKFLOW_STEP_CONTRACT_VERSION
from scripts.check_docs_links import _markdown_files, check_file, check_repository

ROOT = Path(__file__).resolve().parents[2]


def _read(relative: str) -> str:
    return (ROOT / relative).read_text(encoding="utf-8")


def _csharp_string(text: str, name: str) -> str:
    match = re.search(rf'\b{name}\s*=\s*"([^"]+)"', text)
    assert match is not None, f"{name} not found"
    return match.group(1)


def _csharp_int(text: str, name: str) -> int:
    match = re.search(rf"\b{name}\s*=\s*(\d+)", text)
    assert match is not None, f"{name} not found"
    return int(match.group(1))


def test_link_checker_passes_on_the_repository() -> None:
    assert check_repository(ROOT) == []


def test_link_checker_reports_missing_paths_and_anchors(tmp_path: Path) -> None:
    path = tmp_path / "README.md"
    path.write_text(
        "# Title\n"
        "\n"
        "[ok](#title)\n"
        "[missing](missing.md)\n"
        "[bad anchor](#not-a-heading)\n"
        "\n"
        "```\n"
        "[ignored](ignored.md)\n"
        "```\n"
        "\n"
        "`[inline](ignored-too.md)`\n",
        encoding="utf-8",
    )

    problems = check_file(tmp_path, path)

    assert any("missing.md does not exist" in problem for problem in problems)
    assert any("no heading anchor 'not-a-heading'" in problem for problem in problems)
    assert not any("ignored" in problem for problem in problems)
    assert not any("#title" in problem for problem in problems)


def test_compatibility_policy_matches_code_contract_versions() -> None:
    compat = _read("docs/compatibility.md")
    app_version = json.loads(_read("openapi.app.json"))["info"]["version"]
    wire_version = json.loads(_read("openapi.json"))["info"]["version"]
    host_contract = _csharp_string(
        _read("dotnet/src/InferencePlatform.Contracts/InferenceServiceException.cs"),
        "Version",
    )
    assert ROOT / "CHANGELOG.md" in _markdown_files(ROOT)
    host_step_contract = _csharp_string(
        _read("dotnet/src/StoryForge.App/Workflows/RuntimeHealthProbe.cs"),
        "ExpectedStepContractVersion",
    )

    assert wire_version == CONTRACT_VERSION
    assert host_contract == CONTRACT_VERSION
    assert host_step_contract == WORKFLOW_STEP_CONTRACT_VERSION
    assert f"| Host application API | `/api` v1; OpenAPI `info.version` `{app_version}`" in compat
    assert f"| Inference wire contract | `{CONTRACT_VERSION}`" in compat
    assert f"| Workflow step contract | `{WORKFLOW_STEP_CONTRACT_VERSION}`" in compat


def test_compatibility_policy_matches_package_and_storage_versions() -> None:
    compat = _read("docs/compatibility.md")
    constants = dict(
        re.findall(
            r'public const string (\w+) = "([^"]+)";',
            _read("dotnet/src/StoryForge.Core/Workflows/WorkflowPackageConstants.cs"),
        )
    )
    for name in ("WorkflowSchema", "WorkflowSchemaV2", "DataModelSchema", "RuntimeContract"):
        assert f"`{constants[name]}`" in compat

    audit = _read("dotnet/src/StoryForge.App/Audit/AuditContract.cs")
    audit_contract = _csharp_string(audit, "Contract")
    audit_schema = _csharp_int(audit, "SchemaVersion")
    assert f"`{audit_contract}`, schema version `{audit_schema}`" in compat

    project_backup = _read("dotnet/src/StoryForge.Conductor/Projects/ProjectBackup.cs")
    backup_name = _csharp_string(project_backup, "FormatName")
    backup_version = _csharp_int(project_backup, "FormatVersion")
    assert f"`{backup_name}` version `{backup_version}`" in compat
    assert "ProjectBackup.cs" in compat
    assert "ProjectCommand.cs" not in compat

    host_backup = _read("dotnet/src/StoryForge.App/Web/Settings/HostBackupService.cs")
    host_backup_name = _csharp_string(host_backup, "FormatName")
    host_backup_version = _csharp_int(host_backup, "FormatVersion")
    assert f"`{host_backup_name}` version `{host_backup_version}`" in compat

    diagnostics = _read("dotnet/src/StoryForge.Conductor/Workflows/WorkflowDiagnostic.cs")
    invalid_package = _csharp_string(diagnostics, "InvalidPackage")
    assert invalid_package == "package.invalid"
    assert f"`{invalid_package}` diagnostic" in compat
    assert "`invalid_package`" not in compat

    builder = _read("dotnet/src/StoryForge.App/Web/Workflows/WorkflowBuilderPackage.cs")
    assert _csharp_string(builder, "DefaultSchema") == "storyforge.workflow/v2"
    normalized = " ".join(compat.split())
    assert "change the draft schema field from `storyforge.workflow/v1`" in normalized
    assert "default to schema v2" in normalized
    schema_row = next(
        line for line in compat.splitlines()
        if line.startswith("| Workflow manifest schema |")
    ).lower()
    assert "new blank and starter builder drafts default to v2" in schema_row
    assert "copy and import preserve the source package schema" in schema_row
    assert "builder creates v2 drafts" not in normalized.lower()
    assert "builder creates `storyforge.workflow/v2` drafts" not in normalized.lower()
    assert "draft package only; **not a clean pass**" in _read("docs/handover.md").lower()
    handover = " ".join(_read("docs/handover.md").split())
    assert "--output-dir dist/supply-chain" in handover
    assert '--source-revision "$(git rev-parse HEAD)"' in handover

    assert f"`schemaVersion` `{INTEGRATION_SCHEMA_VERSION}`" in compat

    runtime_config = _read("src/inference/configuration/runtime.py")
    config_match = re.search(r"CONFIG_DOCUMENT_VERSION = (\d+)", runtime_config)
    assert config_match is not None
    assert f"`config_version` `{config_match.group(1)}`" in compat
    assert f"`user_version` `{RUNTIME_DATABASE_SCHEMA_VERSION}`" in compat

    operations = (
        _read("dotnet/src/StoryForge.Operations/OperationsStore.cs")
        + "\n"
        + _read("dotnet/src/StoryForge.Operations/OperationsStore.Schema.cs")
    )
    migrations = [int(version) for version in re.findall(r"new\(\s+(\d+),\s*\n\s+\"", operations)]
    assert migrations == list(range(1, 15))
    assert f"through version `{migrations[-1]}`" in compat


def test_compatibility_policy_states_decisions_and_process() -> None:
    compat = _read("docs/compatibility.md")
    normalized = " ".join(compat.split())
    changelog = _read("CHANGELOG.md")
    contributing = _read("CONTRIBUTING.md")

    assert "not frozen" in normalized
    assert "first external client" in normalized
    assert "90 days" in normalized
    assert "Deprecated" in compat and "Removed" in compat
    assert "## Unreleased" in changelog
    for section in ("Added", "Changed", "Deprecated", "Removed", "Fixed", "Security"):
        assert f"`{section}`" in compat
        assert f"### {section}" in changelog
    assert "CHANGELOG.md" in contributing
    assert "docs/compatibility.md" in contributing
    assert "python scripts/check_docs_links.py" in contributing


def test_package_docs_and_counts_match_the_default_distribution() -> None:
    readme = _read("README.md")
    compat = _read("docs/compatibility.md")
    workflows = [path for path in (ROOT / "workflows").iterdir() if path.is_dir()]
    archived = [path for path in (ROOT / "archive" / "workflows").iterdir() if path.is_dir()]
    schemas = {
        re.search(
            r"^schema:\s*(.+)$",
            (path / "workflow.yaml").read_text(encoding="utf-8"),
            re.MULTILINE,
        )
        .group(1)
        .strip()
        for path in workflows + archived
    }

    assert len(workflows) == 5
    assert len(archived) == 2
    assert schemas <= {"storyforge.workflow/v1", "storyforge.workflow/v2"}
    assert "five general workflow packages" in readme
    assert "Five shipped installation packages" in readme
    assert "Six shipped installation packages" not in readme
    assert "`storyforge.workflow/v1` and `storyforge.workflow/v2`" in compat


def test_docs_index_lists_every_document_and_separates_status() -> None:
    index = _read("docs/README.md")
    for path in sorted((ROOT / "docs").rglob("*.md")):
        if path == ROOT / "docs" / "README.md":
            continue
        relative = path.relative_to(ROOT / "docs").as_posix()
        assert f"]({relative})" in index, f"docs/README.md does not link {relative}"
    for heading in (
        "## Current guides and policies",
        "## Design records",
        "## Historical milestone summaries",
        "## Reports and snapshots",
        "## Research and closure archive",
    ):
        assert heading in index


def test_readme_links_the_current_guides_and_policies() -> None:
    readme = _read("README.md")
    for target in (
        "docs/README.md",
        "docs/getting-started.md",
        "docs/admin-guide.md",
        "docs/operator-guide.md",
        "docs/compatibility.md",
        "docs/handover.md",
        "docs/support.md",
        "CHANGELOG.md",
    ):
        assert f"]({target})" in readme, f"README.md does not link {target}"


def test_guide_scripts_and_commands_exist() -> None:
    application = _read("dotnet/src/StoryForge.App/Application.cs")
    operator = _read("docs/operator-guide.md")
    for source in (
        "docs/operator-guide.md",
        "docs/install-and-upgrade.md",
        "docs/compatibility.md",
    ):
        for script in set(
            re.findall(r"scripts/[A-Za-z0-9_.-]+\.(?:sh|ps1|py)", _read(source))
        ):
            assert (ROOT / script).is_file(), f"{source} references missing {script}"

    for phrase in (
        "workflow validate",
        "project backup",
        "project restore",
        "diagnostics --errors",
        "audit verify",
        "audit backup",
        "audit restore",
        "audit purge",
    ):
        assert phrase in application, f"CLI usage does not contain {phrase}"
        assert phrase in operator, f"operator guide does not document {phrase}"


def test_user_guides_reference_existing_primary_screens() -> None:
    getting_started = _read("docs/getting-started.md")
    admin = _read("docs/admin-guide.md")
    layout = _read("ui/src/components/Layout.tsx")
    for label in (
        "Workflows",
        "Projects",
        "Artifacts",
        "Runs",
        "Approvals",
        "Operations",
        "Batches",
        "Organizations",
        "Settings",
    ):
        assert label in layout, f"navigation does not contain {label}"
        assert label in getting_started, f"getting started does not mention {label}"
    assert "/setup" in getting_started
    assert "/setup" in _read("ui/src/App.tsx")
    assert "Agents" in admin
    assert "Agents" in _read("ui/src/pages/OrganizationsPage.tsx")


def test_guides_match_the_current_ui_and_backup_behavior() -> None:
    getting_started = _read("docs/getting-started.md")
    admin = " ".join(_read("docs/admin-guide.md").split())
    operator = " ".join(_read("docs/operator-guide.md").split())
    handover = " ".join(_read("docs/handover.md").split())
    contributing = _read("CONTRIBUTING.md")

    assert "Start a run from a project" not in getting_started
    assert "**Start run**" in getting_started
    assert "Start run" in _read("ui/src/components/WorkflowRunForm.tsx")
    assert "<WorkflowRunForm" in _read("ui/src/pages/CatalogPage.tsx")
    assert "can accept or reject them; the organization can revoke" in admin
    assert "from the copied `runs.db`" in operator
    assert "a separate `project.db` export of the project rows" in operator
    assert "Host restore is manual" in operator
    assert "ci `package build` job uploads" in handover.lower()
    assert "ci `package smoke` artifacts are temporary" in handover.lower()
    assert "docs/handover.md" in contributing
    assert "docs/support.md" in contributing
