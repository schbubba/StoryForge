"""The user override directory: where it is, and what startup does with it.

The loader already merged an override directory. These tests pin the startup
side, which is what an operator relies on when a definition is not in the
installed package: the documented default, the path setting, what each
directory contributed, and the errors.
"""

from __future__ import annotations

import logging
import os
from pathlib import Path

import pytest
import yaml
from fastapi.testclient import TestClient

from inference.configuration.settings import ServiceSettings
from inference.contracts.exceptions import ConfigurationError
from inference.integrations import (
    KNOWN_ADAPTERS,
    IntegrationLoadError,
    load_catalog,
    shipped_catalog,
)
from inference.integrations.paths import override_catalog_for
from inference.main import create_app
from inference.providers.registration import resolve_provider_configs
from tests.support import make_settings

#: A provider that is code already: one definition adds it with no Python change.
FAKE = {
    "schemaVersion": 1,
    "kind": "inference",
    "id": "fake",
    "name": "Fake provider",
    "description": "A scripted server that speaks the chat contract.",
    "version": "1.0",
    "adapter": "openai-compatible",
    "protocol": "sse",
    "endpoint": {
        "default": "http://127.0.0.1:9/v1",
        "configurable": True,
        "local": True,
    },
    "auth": {"schemes": ["none"]},
    "config": [
        {"name": "max_tokens_field", "default": "max_completion_tokens"},
        {"name": "json_schema_supported", "default": True},
        {"name": "degraded_on_503", "default": False},
        {"name": "per_model_capabilities", "default": False},
        {"name": "excluded_model_patterns", "default": []},
    ],
    "capabilities": [
        {"id": "chat", "method": "POST", "path": "chat/completions"},
        {"id": "list_models", "method": "GET", "path": "models"},
        {"id": "health", "method": "GET", "path": "models"},
    ],
}


def _write(directory: Path, document: dict) -> Path:
    path = directory / document["id"] / "integration.yaml"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(yaml.safe_dump(document), encoding="utf-8")
    return path


def _client(**overrides) -> TestClient:
    """An app that registers from the catalog, not from injected providers."""
    return TestClient(create_app(make_settings(**overrides)))


def _provider_ids(client) -> set[str]:
    """The registered providers, without a health probe for each one."""
    return set(client.app.state.container.providers.ids())


def _shipped(document_id: str) -> dict:
    source = shipped_catalog() / "inference" / document_id / "integration.yaml"
    return yaml.safe_load(source.read_text(encoding="utf-8"))


def test_the_default_override_directory_is_the_documented_one() -> None:
    roaming = Path("C:/Users/me/AppData/Roaming")

    assert override_catalog_for(
        "nt", {"APPDATA": str(roaming)}, Path("C:/Users/me")
    ) == (roaming / "StoryForge" / "integrations")
    # A Windows user without APPDATA keeps the same layout under home.
    assert override_catalog_for("nt", {}, Path("C:/Users/me")) == (
        Path("C:/Users/me") / "AppData" / "Roaming" / "StoryForge" / "integrations"
    )
    assert override_catalog_for("posix", {}, Path("/home/me")) == (
        Path("/home/me") / ".config" / "storyforge" / "integrations"
    )


def test_an_override_replaces_a_shipped_definition(tmp_path: Path) -> None:
    overrides = tmp_path / "overrides"
    document = _shipped("lmstudio")
    document["name"] = "Local studio"
    path = _write(overrides, document)

    catalog = load_catalog(shipped_catalog(), overrides, adapters=KNOWN_ADAPTERS)

    assert len(catalog) == 11
    replaced = catalog.get("inference", "lmstudio")
    assert replaced is not None
    assert replaced.definition.name == "Local studio"
    # The definition reports the file it was read from, which is the override.
    assert Path(replaced.source).resolve() == path.resolve()


def test_a_definition_outside_the_repo_registers_its_provider(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    overrides = tmp_path / "overrides"
    _write(overrides, FAKE)
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_FAKE__ENABLED", "true")
    shipped = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    with caplog.at_level(logging.INFO, logger="inference.main"):
        with _client(integrations_path=str(overrides)) as client:
            assert "fake" in _provider_ids(client)
            catalog = client.app.state.catalog

    assert Path(catalog.get("inference", "fake").source).resolve().is_relative_to(
        overrides.resolve()
    )
    # The hash covers the merged catalog, so a change outside the repo shows.
    assert catalog.digest != shipped.digest
    record = next(
        entry
        for entry in caplog.records
        if entry.getMessage().startswith("Loaded the integration catalog")
    )
    assert "11 shipped, 1 from the override directory" in record.getMessage()
    assert record.getMessage().endswith("(inference/fake)")
    assert record.overrides == ["inference/fake"]
    assert record.override_path == str(overrides.resolve())


def test_the_default_directory_is_read_when_no_path_is_configured(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr(Path, "home", classmethod(lambda cls: tmp_path))
    monkeypatch.setenv("APPDATA", str(tmp_path / "roaming"))
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_FAKE__ENABLED", "true")
    overrides = override_catalog_for(os.name, os.environ, tmp_path)
    _write(overrides, FAKE)

    with _client(integrations_path=None) as client:
        assert "fake" in _provider_ids(client)


def test_an_unconfigured_start_is_quiet(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    # Every fresh install has no per-user directory. That is not worth a warning.
    monkeypatch.setattr(Path, "home", classmethod(lambda cls: tmp_path))
    monkeypatch.setenv("APPDATA", str(tmp_path / "roaming"))

    with caplog.at_level(logging.WARNING, logger="inference.main"):
        with _client(integrations_path=None) as client:
            assert len(client.app.state.catalog) == 11

    assert [
        record for record in caplog.records if record.levelno >= logging.WARNING
    ] == []


def test_pointing_the_setting_at_the_shipped_catalog_reads_no_overrides(
    caplog: pytest.LogCaptureFixture,
) -> None:
    # Re-reading the shipped files as overrides would report every shipped
    # definition as an override, which is never the intent.
    with caplog.at_level(logging.INFO, logger="inference.main"):
        with _client(integrations_path=str(shipped_catalog())) as client:
            assert len(client.app.state.catalog) == 11

    record = next(
        entry
        for entry in caplog.records
        if entry.getMessage().startswith("Loaded the integration catalog")
    )
    assert "11 shipped, 0 from the override directory" in record.getMessage()
    assert any(
        entry.getMessage().startswith(
            "The integration override directory contains the shipped catalog"
        )
        for entry in caplog.records
    )


def test_a_parent_of_the_shipped_catalog_is_refused_too(
    caplog: pytest.LogCaptureFixture,
) -> None:
    # The parent would make the loader scan the whole tree, and every shipped
    # definition would be reported as an override.
    parent = Path(__file__).resolve().parents[2]

    with caplog.at_level(logging.INFO, logger="inference.main"):
        with _client(integrations_path=str(parent)) as client:
            assert len(client.app.state.catalog) == 11

    assert any(
        entry.getMessage().startswith(
            "The integration override directory contains the shipped catalog"
        )
        for entry in caplog.records
    )


def test_a_configured_path_that_is_a_file_stops_startup(tmp_path: Path) -> None:
    path = tmp_path / "overrides"
    path.write_text("not a directory", encoding="utf-8")

    # A path that exists but is not a directory is an operator mistake, not an
    # installation without overrides.
    with pytest.raises(ConfigurationError) as caught:
        with _client(integrations_path=str(path)):
            pass
    assert str(path.resolve()) in str(caught.value)


def test_an_override_with_a_different_version_stops_startup(tmp_path: Path) -> None:
    overrides = tmp_path / "overrides"
    document = _shipped("lmstudio")
    document["version"] = "2.0"
    path = _write(overrides, document)

    # Two versions of one definition are a conflict until one is removed.
    with pytest.raises(IntegrationLoadError) as caught:
        with _client(integrations_path=str(overrides)):
            pass
    assert path.name in str(caught.value)
    assert "version" in str(caught.value)


def test_a_missing_override_directory_is_not_an_error(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    absent = tmp_path / "absent"

    with caplog.at_level(logging.WARNING, logger="inference.main"):
        with _client(integrations_path=str(absent)) as client:
            assert len(client.app.state.catalog) == 11

    warnings = [
        record
        for record in caplog.records
        if record.levelno == logging.WARNING
        and record.getMessage().startswith(
            "Integration override directory does not exist"
        )
    ]
    assert warnings
    assert warnings[0].path == str(absent)


def test_a_default_directory_that_is_a_file_is_skipped(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    # Nothing was configured, so a stray file where the directory belongs must
    # not stop an install that never asked for overrides.
    monkeypatch.setattr(Path, "home", classmethod(lambda cls: tmp_path))
    monkeypatch.setenv("APPDATA", str(tmp_path / "roaming"))
    overrides = override_catalog_for(os.name, os.environ, tmp_path)
    overrides.parent.mkdir(parents=True, exist_ok=True)
    overrides.write_text("not a directory", encoding="utf-8")

    with caplog.at_level(logging.WARNING, logger="inference.main"):
        with _client(integrations_path=None) as client:
            assert len(client.app.state.catalog) == 11

    assert any(
        record.getMessage().startswith("Integration override path is not a directory")
        for record in caplog.records
    )


def test_an_empty_path_reads_no_overrides(tmp_path: Path) -> None:
    overrides = tmp_path / "overrides"
    (overrides / "broken").mkdir(parents=True)
    (overrides / "broken" / "integration.yaml").write_text("kind: [", encoding="utf-8")

    # The same file is fatal when the directory is configured.
    with pytest.raises(IntegrationLoadError):
        with _client(integrations_path=str(overrides)):
            pass

    with _client(integrations_path="") as client:
        assert len(client.app.state.catalog) == 11
        assert all(
            not Path(entry.source).resolve().is_relative_to(overrides)
            for entry in client.app.state.catalog.entries.values()
        )


def test_the_override_path_variable_is_not_a_definition_block() -> None:
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    # It shares the integration prefix, so the unknown-name check must skip it.
    configs = resolve_provider_configs(
        ServiceSettings(_env_file=None, colibri={"enabled": False}),
        catalog,
        environ={"INFERENCE_INTEGRATIONS_PATH": "C:/somewhere"},
    )

    assert configs
