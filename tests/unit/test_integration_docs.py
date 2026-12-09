"""A definition README must agree with its YAML.

Design §3 in ``docs/design/declarative-integrations.md``: the README is the
human record and the YAML is the machine record. The check compares capability
ids, setting names, secret flags and unsupported features, and fails on either
direction of a mismatch. ``scripts/check_integration_docs.py`` runs in the
``Python tests`` gate through this module.
"""

from __future__ import annotations

from pathlib import Path

import yaml

from inference.integrations import AdapterSpec, load_text
from scripts.check_integration_docs import check_directory, check_readme

ROOT = Path(__file__).resolve().parents[2]
SOURCE = "integrations/inference/openai-compatible/integration.yaml"
README = "integrations/inference/openai-compatible/README.md"

ADAPTERS = {
    "openai-compatible": AdapterSpec(kind="inference", protocols=frozenset({"sse"})),
}

DEFINITION = {
    "schemaVersion": 1,
    "kind": "inference",
    "id": "openai-compatible",
    "name": "OpenAI-compatible API",
    "description": "One chat contract for OpenAI-compatible providers.",
    "version": "1.0",
    "adapter": "openai-compatible",
    "protocol": "sse",
    "endpoint": {"default": "https://api.openai.com/v1", "configurable": True},
    "auth": {
        "schemes": ["bearer"],
        "fields": [
            {"name": "api_key", "secret": True, "required": True},
            {"name": "base_url", "secret": False},
        ],
    },
    "capabilities": [{"id": "chat", "streaming": True}, {"id": "list_models"}],
    "unsupported": [
        {"feature": "video_generation", "reason": "The chat contract has no video request."}
    ],
}

TEXT = """# OpenAI-compatible API

## What it does not support

- `video_generation`. The chat contract has no video request.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | yes | yes | Bearer token. |
| `base_url` | no | no | API base. |

`api_key` is the only secret.

## Capabilities and limits

| Capability | Streaming | Meaning |
| --- | --- | --- |
| `chat` | yes | One chat completion. |
| `list_models` | no | The endpoint's models. |

Capabilities: `chat` (streaming), `list_models`.
"""


def _check(text: str = TEXT) -> list[str]:
    loaded = load_text(yaml.safe_dump(DEFINITION), source=SOURCE, adapters=ADAPTERS)
    return check_readme(loaded, text, source=README)


def test_a_matching_readme_passes() -> None:
    assert _check() == []


def test_the_shipped_readmes_agree_with_their_definitions() -> None:
    assert check_directory(ROOT / "integrations") == []


def test_a_missing_capability_in_the_readme_is_rejected() -> None:
    text = TEXT.replace("| `list_models` | no | The endpoint's models. |\n", "")

    problems = _check(text)

    assert len(problems) == 1
    assert "list_models" in problems[0]
    assert "missing from the Capability table" in problems[0]


def test_a_capability_the_definition_does_not_declare_is_rejected() -> None:
    text = TEXT.replace(
        "| `list_models` | no | The endpoint's models. |",
        "| `list_models` | no | The endpoint's models. |\n"
        "| `embeddings` | no | Vectors. |",
    )

    problems = _check(text)

    assert len(problems) == 1
    assert "embeddings" in problems[0]
    assert "does not declare it" in problems[0]


def test_a_capability_named_only_by_the_readme_line_is_rejected() -> None:
    text = TEXT.replace(
        "Capabilities: `chat` (streaming), `list_models`.",
        "Capabilities: `chat` (streaming), `list_models`, `embeddings`.",
    )

    problems = _check(text)

    assert len(problems) == 1
    assert "embeddings" in problems[0]
    assert "Capabilities line" in problems[0]


def test_a_readme_without_a_capabilities_line_is_rejected() -> None:
    text = TEXT.replace("Capabilities: `chat` (streaming), `list_models`.\n", "")

    problems = _check(text)

    assert len(problems) == 1
    assert "no 'Capabilities:' line" in problems[0]


def test_a_missing_setting_in_the_readme_is_rejected() -> None:
    text = TEXT.replace("| `base_url` | no | no | API base. |\n", "")

    problems = _check(text)

    assert len(problems) == 1
    assert "base_url" in problems[0]
    assert "missing from the Setting table" in problems[0]


def test_a_setting_the_definition_does_not_declare_is_rejected() -> None:
    text = TEXT.replace(
        "| `base_url` | no | no | API base. |",
        "| `base_url` | no | no | API base. |\n| `region` | no | no | Region. |",
    )

    problems = _check(text)

    assert len(problems) == 1
    assert "region" in problems[0]
    assert "does not declare it" in problems[0]


def test_a_secret_setting_marked_not_secret_is_rejected() -> None:
    text = TEXT.replace(
        "| `api_key` | yes | yes | Bearer token. |",
        "| `api_key` | yes | no | Bearer token. |",
    )

    problems = _check(text)

    assert len(problems) == 1
    assert "api_key" in problems[0]
    assert "is secret in the definition" in problems[0]


def test_a_plain_setting_marked_secret_is_rejected() -> None:
    text = TEXT.replace(
        "| `base_url` | no | no | API base. |",
        "| `base_url` | no | yes | API base. |",
    )

    problems = _check(text)

    assert len(problems) == 1
    assert "base_url" in problems[0]
    assert "is not secret in the definition" in problems[0]


def test_a_secret_cell_that_is_not_yes_or_no_is_rejected() -> None:
    text = TEXT.replace(
        "| `api_key` | yes | yes | Bearer token. |",
        "| `api_key` | yes | maybe | Bearer token. |",
    )

    problems = _check(text)

    assert len(problems) == 1
    assert "must say 'yes' or 'no'" in problems[0]


def test_a_readme_without_a_settings_table_is_rejected() -> None:
    start = TEXT.index("## Settings")
    end = TEXT.index("## Capabilities and limits")
    text = TEXT[:start] + TEXT[end:]

    problems = _check(text)

    assert len(problems) == 1
    assert "no Setting table" in problems[0]


def test_a_readme_without_a_capability_table_is_rejected() -> None:
    text = TEXT[: TEXT.index("## Capabilities and limits")]
    text += "## Capabilities and limits\n\nCapabilities: `chat` (streaming), `list_models`.\n"

    problems = _check(text)

    assert len(problems) == 1
    assert "no Capability table" in problems[0]


def test_a_definition_without_a_readme_is_rejected(tmp_path: Path) -> None:
    directory = tmp_path / "inference" / "openai-compatible"
    directory.mkdir(parents=True)
    (directory / "integration.yaml").write_text(
        yaml.safe_dump(DEFINITION), encoding="utf-8"
    )

    problems = check_directory(tmp_path, adapters=ADAPTERS)

    assert len(problems) == 1
    assert problems[0].endswith("README.md: missing")


def test_a_broken_definition_is_reported_not_raised(tmp_path: Path) -> None:
    directory = tmp_path / "inference" / "broken"
    directory.mkdir(parents=True)
    (directory / "integration.yaml").write_text("kind: [", encoding="utf-8")
    (directory / "README.md").write_text("# Broken\n", encoding="utf-8")

    problems = check_directory(tmp_path, adapters=ADAPTERS)

    assert len(problems) == 1
    assert "invalid YAML" in problems[0]


def test_an_unsupported_feature_missing_from_the_readme_is_rejected() -> None:
    text = TEXT.replace(
        "- `video_generation`. The chat contract has no video request.\n", ""
    )

    problems = _check(text)

    assert len(problems) == 1
    assert "video_generation" in problems[0]
    assert "What it does not support" in problems[0]
