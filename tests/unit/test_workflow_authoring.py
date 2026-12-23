"""Workflow package index, authoring guide and manifest consistency (#967)."""

from __future__ import annotations

import re
from pathlib import Path

import yaml

from scripts.check_docs_links import check_file

ROOT = Path(__file__).resolve().parents[2]

DEFAULT_PACKAGES = {
    "evaluate-retry-example": {
        "schema": "storyforge.workflow/v2",
        "category": "example",
        "subcategory": "evaluation-retry",
        "inputs": {"request": ("models/request.yaml", True)},
        "outputs": {"note": ("models/note.yaml", "draft.plan")},
        "capabilities": {"text-generation@1.0.0", "evaluation@1.0.0"},
        "steps": {
            "draft": "plan.generate@1.0.0",
            "quality": "evaluate@1.0.0",
        },
    },
    "example-story": {
        "schema": "storyforge.workflow/v1",
        "category": "example",
        "subcategory": "story",
        "inputs": {},
        "outputs": {},
        "capabilities": {"text-generation@1.0.0"},
        "steps": {
            "draft": "text.generate@1.0.0",
            "review": "text.review@1.0.0",
        },
    },
    "freelancer-onboarding-kit": {
        "schema": "storyforge.workflow/v2",
        "category": "business",
        "subcategory": "client-onboarding",
        "inputs": {"brief": ("models/product-brief.yaml", True)},
        "outputs": {
            "kit": ("models/bundle-asset.yaml", "bundle.bundle"),
            "manifest": ("models/bundle-manifest.yaml", "bundle.manifest"),
        },
        "capabilities": {
            "text-generation@1.0.0",
            "approval@1.0.0",
            "packaging@1.0.0",
            "validation@1.0.0",
            "deterministic-transform@1.0.0",
        },
        "steps": {
            "plan": "plan.generate@1.0.0",
            "draft": "plan.generate@1.0.0",
            "review": "plan.generate@1.0.0",
            "revise": "foreach.generate@1.1.0",
            "collect": "data.collect@1.0.0",
            "validate": "text.validate@1.0.0",
            "promo": "text.generate@1.0.0",
            "design": "plan.generate@1.0.0",
            "cover": "text.generate@1.0.0",
            "sanitize": "svg.sanitize@1.0.0",
            "readme": "text.generate@1.0.0",
            "approval": "human.approval@1.0.0",
            "bundle": "bundle.package@1.0.0",
        },
    },
    "statement-of-work": {
        "schema": "storyforge.workflow/v2",
        "category": "business",
        "subcategory": "professional-services",
        "inputs": {"intake": ("models/intake.yaml", True)},
        "outputs": {"draft": ("models/draft.yaml", "draft.text")},
        "capabilities": {"text-generation@1.0.0"},
        "steps": {"draft": "text.generate@1.0.0"},
    },
    "workflow-idea-research": {
        "schema": "storyforge.workflow/v2",
        "category": "platform",
        "subcategory": "research",
        "inputs": {"brief": ("models/research-brief.yaml", True)},
        "outputs": {
            "report": ("models/research-report.yaml", "report.text"),
            "dossier": ("models/research-dossier.yaml", "dossier.result"),
        },
        "capabilities": {
            "text-generation@1.0.0",
            "deterministic-transform@1.0.0",
            "evaluation@1.0.0",
        },
        "steps": {
            "plan": "plan.generate@1.0.0",
            "ideate": "plan.generate@1.0.0",
            "quality": "evaluate@1.0.0",
            "review": "text.review@1.1.0",
            "dossier": "data.merge@1.0.0",
            "report": "text.generate@1.0.0",
        },
    },
}

ARCHIVED_PACKAGES = {
    "short-drama-episode": {
        "schema": "storyforge.workflow/v2",
        "category": "video",
        "subcategory": "short-drama",
        "inputs": {
            "brief": ("models/episode-brief.yaml", True),
            "context": ("models/story-context.yaml", True),
        },
        "outputs": {},
        "capabilities": {"text-generation@1.0.0"},
        "steps": {
            "outline": "plan.generate@1.0.0",
            "draft": "text.generate@1.0.0",
            "review": "text.review@1.0.0",
        },
    },
    "short-drama-production": {
        "schema": "storyforge.workflow/v2",
        "category": "video",
        "subcategory": "short-drama",
        "inputs": {
            "brief": ("models/episode-brief.yaml", True),
            "context": ("models/story-context.yaml", True),
        },
        "outputs": {},
        "capabilities": {
            "text-generation@1.0.0",
            "deterministic-transform@1.0.0",
            "media-generation@1.0.0",
            "media-render@1.0.0",
            "approval@1.0.0",
        },
        "steps": {
            "outline": "plan.generate@1.0.0",
            "outline-approval": "human.approval@1.0.0",
            "draft": "text.generate@1.0.0",
            "review": "text.review@1.0.0",
            "draft-approval": "human.approval@1.0.0",
            "shots": "plan.generate@1.0.0",
            "voice-lines": "plan.generate@1.0.0",
            "stills": "media.generate@1.0.0",
            "voice": "media.generate@1.0.0",
            "sound-plan": "plan.generate@1.0.0",
            "music": "media.generate@1.0.0",
            "effects": "media.generate@1.0.0",
            "timeline": "timeline.build@1.0.0",
            "render": "timeline.render@1.0.0",
            "export": "export.package@1.0.0",
        },
    },
}

DETERMINISTIC_TESTS = {
    "dotnet/tests/StoryForge.Tests/WorkflowPackageLoaderTests.cs": (
        "Example_package_loads_with_all_models_and_steps",
        "Statement_of_work_pilot_package_loads_with_typed_intake_and_draft_output",
        "Workflow_idea_research_package_loads_with_generic_steps",
        "Freelancer_kit_approval_names_every_bundled_input",
        "Freelancer_kit_declares_its_final_outputs",
        "Archived_story_packages_validate_from_archive_directory",
        "Short_drama_package_loads_with_general_step_types",
        "Copied_short_drama_package_resolves_relative_paths",
    ),
    "dotnet/tests/StoryForge.Tests/WorkflowCommandRunTests.cs": (
        "Batch_runs_different_packages_in_one_manifest",
        "Run_statement_of_work_package_maps_intake_and_writes_draft_artifact",
        "Run_writes_outline_draft_and_review",
    ),
    "dotnet/tests/StoryForge.Tests/WorkflowEvaluationTests.cs": (
        "Evaluate_contract_and_example_package_load",
    ),
    "dotnet/tests/StoryForge.Tests/WorkflowExampleAcceptanceTests.cs": (
        "Evaluate_retry_example_runs_end_to_end_with_deterministic_runtime",
        "Workflow_idea_research_runs_end_to_end_with_deterministic_runtime",
        "Freelancer_onboarding_kit_runs_to_approval_and_finishes_bundle_with_deterministic_runtime",
    ),
    "dotnet/tests/StoryForge.Tests/WorkflowApiTests.cs": (
        "Service_exposes_the_shared_input_and_output_schemas",
    ),
    "dotnet/tests/StoryForge.Tests/WorkflowCommandTests.cs": (
        "Validate_accepts_the_archived_story_packages",
    ),
}


def _read(relative: str) -> str:
    return (ROOT / relative).read_text(encoding="utf-8")


def _manifest(path: str) -> dict:
    return yaml.safe_load(_read(path))


def _all_packages() -> list[tuple[str, dict]]:
    packages: list[tuple[str, dict]] = []
    for base, expected in (
        ("workflows", DEFAULT_PACKAGES),
        ("archive/workflows", ARCHIVED_PACKAGES),
    ):
        for package_id in expected:
            packages.append(
                (f"{base}/{package_id}", _manifest(f"{base}/{package_id}/workflow.yaml"))
            )
    return packages


def test_package_directories_and_docs_list_all_seven_packages() -> None:
    default_dirs = {path.name for path in (ROOT / "workflows").iterdir() if path.is_dir()}
    archived_dirs = {
        path.name for path in (ROOT / "archive" / "workflows").iterdir() if path.is_dir()
    }
    assert default_dirs == set(DEFAULT_PACKAGES)
    assert archived_dirs == set(ARCHIVED_PACKAGES)

    index = _read("workflows/README.md")
    guide = _read("docs/workflow-authoring.md")
    archive = _read("archive/workflows/README.md")

    for package_id in DEFAULT_PACKAGES:
        assert f"`{package_id}`" in index
        assert package_id in guide
        assert (ROOT / "workflows" / package_id / "README.md").is_file()
        assert f"({package_id}/README.md)" in index
    for package_id in ARCHIVED_PACKAGES:
        assert package_id in index
        assert package_id in guide
        assert f"`{package_id}`" in archive
        assert (ROOT / "archive" / "workflows" / package_id / "README.md").is_file()
        assert f"({package_id}/README.md)" in archive


def test_manifests_match_documented_contracts() -> None:
    expected_all = {**DEFAULT_PACKAGES, **ARCHIVED_PACKAGES}
    for relative, manifest in _all_packages():
        package_id = relative.rsplit("/", 1)[1]
        expected = expected_all[package_id]

        assert manifest["id"] == package_id
        assert manifest["version"] == "1.0.0"
        assert manifest["schema"] == expected["schema"]
        assert manifest["category"] == expected["category"]
        assert manifest["subcategory"] == expected["subcategory"]
        assert manifest["runtime"]["contract"] == "storyforge.workflow-runtime/v1"
        assert set(manifest["requirements"]["capabilities"]) == expected["capabilities"]
        assert len(manifest.get("metadata", {})) <= 3
        assert re.fullmatch(r"[a-z0-9]+(?:-[a-z0-9]+)*", manifest["category"])
        assert re.fullmatch(r"[a-z0-9]+(?:-[a-z0-9]+)*", manifest["subcategory"])

        actual_inputs = {
            item["name"]: (item["model"], item["required"])
            for item in manifest.get("inputs", [])
        }
        actual_outputs = {
            item["name"]: (item["model"], item["from"])
            for item in manifest.get("outputs", [])
        }
        actual_steps = {step["id"]: step["uses"] for step in manifest["steps"]}

        assert actual_inputs == expected["inputs"]
        assert actual_outputs == expected["outputs"]
        assert actual_steps == expected["steps"]
        assert len(actual_steps) == len(manifest["steps"])

        for item in [*manifest.get("inputs", []), *manifest.get("outputs", [])]:
            assert re.fullmatch(r"models/[a-z0-9-]+\.yaml", item["model"])
        for step in manifest["steps"]:
            assert step["description"]
            assert step["uses"].count("@") == 1

        models_dir = ROOT / relative / "models"
        model_files = {
            path.relative_to(ROOT / relative).as_posix()
            for path in models_dir.glob("*.yaml")
        }
        listed_models = {entry["path"] for entry in manifest["models"]}
        assert listed_models == model_files
        for model_path in sorted(listed_models):
            model = _manifest(f"{relative}/{model_path}")
            assert model["schema"] == "storyforge.data-model/v1"
            assert model["id"] == Path(model_path).stem
            assert model["version"] == "1.0.0"
            assert model["kind"] in {"object", "text", "binary"}
            if model["kind"] == "text" or model["kind"] == "binary":
                assert model.get("fields", []) == []
            else:
                assert model.get("fields")

    assert DEFAULT_PACKAGES["example-story"]["inputs"] == {}
    assert DEFAULT_PACKAGES["example-story"]["outputs"] == {}


def test_authoring_guide_covers_required_authoring_and_acceptance_topics() -> None:
    guide = _read("docs/workflow-authoring.md")

    for topic in (
        "## Shipped packages",
        "## Package layout",
        "### Package scopes and discovery",
        "## Manifest essentials",
        "### Schema v1 and v2",
        "## Data models",
        "## Steps, dependencies and conditions",
        "### Special step contracts",
        "## Validate, test and publish",
        "### Edge cases and recovery",
        "## Validate, run and accept",
        "### Deterministic and reproducible acceptance by package",
        "### Add a package",
    ):
        assert topic in guide

    for phrase in (
        "storyforge.workflow/v1",
        "storyforge.workflow/v2",
        "storyforge.data-model/v1",
        "storyforge.workflow-runtime/v1",
        "from: inputs.",
        "depends-on",
        "when:",
        "{{feedback}}",
        "workflow validate",
        "workflow run",
        "workflow approve",
        "Copy and import in the workflow builder preserve the source package schema",
        "package.scope-collision",
        "package.capability-missing",
        "step.connection-model",
        "step.dependency-cycle",
        "human.approval@1.0.0",
        "bundle.package@1.0.0",
        "evaluate@1.0.0",
        "WorkflowExampleAcceptanceTests",
        "does not prove live provider quality, token limits, media rendering or",
        "not verified",
    ):
        assert phrase in guide

    for package_id, expected in {**DEFAULT_PACKAGES, **ARCHIVED_PACKAGES}.items():
        assert package_id in guide
        assert "`" + expected["schema"] + "`" in guide
        for name in expected["inputs"]:
            assert f"`{name}`" in guide
        for name in expected["outputs"]:
            assert f"`{name}`" in guide


def test_owned_docs_links_and_authoring_guide_references_resolve() -> None:
    for relative in (
        "workflows/README.md",
        "archive/workflows/README.md",
        "docs/workflow-authoring.md",
    ):
        assert check_file(ROOT, ROOT / relative) == []

    index = _read("workflows/README.md")
    guide = _read("docs/workflow-authoring.md")
    builder_guide = _read("docs/workflow-builder.md")
    archive = _read("archive/workflows/README.md")

    assert "(../docs/workflow-authoring.md" in index
    assert "(../workflows/README.md)" in guide
    assert "(../archive/workflows/README.md)" in guide
    assert "(workflow-authoring.md)" in builder_guide
    assert "(../../docs/workflow-authoring.md)" in archive


def test_documented_deterministic_tests_exist_and_limits_are_stated() -> None:
    guide = _read("docs/workflow-authoring.md")
    for relative, test_names in DETERMINISTIC_TESTS.items():
        source = _read(relative)
        for test_name in test_names:
            assert test_name in guide, f"guide does not name {test_name}"
            assert re.search(rf"public\s+(?:async\s+Task|void)\s+{test_name}\s*\(", source), (
                f"{relative} no longer contains {test_name}"
            )

    assert "No offline deterministic full-run fixture is present" not in guide
    assert guide.count("Deterministic fake-runtime full run path") == 3
    assert "short-drama-production" in guide
    assert "A real run needs image, speech, music and effect engines plus ffmpeg" in guide
    assert "that run is not verified" in guide
