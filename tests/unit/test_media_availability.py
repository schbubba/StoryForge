"""Optional media engines: one availability check, one logged reason."""

from __future__ import annotations

import logging
import sys
import types

import pytest

from inference.contracts.exceptions import ConfigurationError
from inference.contracts.responses import MediaEngineAvailability
from inference.main import create_app
from inference.media import (
    acestep_available,
    default_media_engines,
    kokoro_available,
    media_catalog_and_availability,
)
from inference.media.availability import optional_engine_available, optional_engine_reason
from inference.media.credentials import media_credential_status
from inference.media.facts import shipped_media_catalog
from inference.media.hosted import DeepgramSpeechEngine, deepgram_credential
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings

LOGGER = "inference.media.availability"
DEEPGRAM_VARIABLE = "INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY"
DEEPGRAM_TOKEN_VARIABLE = "INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN"
LEGACY_DEEPGRAM_VARIABLE = "DEEPGRAM_API_KEY"


def fake_module(name: str, **attributes) -> types.ModuleType:
    module = types.ModuleType(name)
    for key, value in attributes.items():
        setattr(module, key, value)
    return module


def test_a_missing_package_is_reported_as_not_installed(monkeypatch, caplog):
    def missing(name: str):
        raise ModuleNotFoundError(f"No module named '{name}'", name=name)

    monkeypatch.setattr("inference.media.availability.importlib.import_module", missing)

    with caplog.at_level(logging.INFO, logger=LOGGER):
        assert acestep_available() is False

    assert len(caplog.records) == 1
    record = caplog.records[0]
    # An extra that is not installed is normal, so it is not a warning.
    assert record.levelno == logging.INFO
    assert "ace-step" in record.getMessage()
    assert "not installed" in record.getMessage()


def test_an_installed_package_without_the_symbol_warns(monkeypatch, caplog):
    monkeypatch.setitem(sys.modules, "diffusers", fake_module("diffusers"))

    with caplog.at_level(logging.WARNING, logger=LOGGER):
        assert acestep_available() is False

    assert len(caplog.records) == 1
    record = caplog.records[0]
    assert record.levelno == logging.WARNING
    assert "ace-step" in record.getMessage()
    assert "AceStepPipeline" in record.getMessage()


def test_a_broken_install_names_the_missing_dependency(monkeypatch, caplog):
    def broken(name: str):
        raise ModuleNotFoundError("No module named 'torch'", name="torch")

    monkeypatch.setattr("inference.media.availability.importlib.import_module", broken)

    with caplog.at_level(logging.WARNING, logger=LOGGER):
        assert acestep_available() is False

    record = caplog.records[0]
    assert record.levelno == logging.WARNING
    assert "torch" in record.getMessage()


def test_kokoro_reports_its_own_reason_through_the_same_check(monkeypatch, caplog):
    monkeypatch.setitem(sys.modules, "kokoro", fake_module("kokoro"))

    with caplog.at_level(logging.INFO, logger=LOGGER):
        assert kokoro_available() is False

    record = caplog.records[0]
    assert "kokoro" in record.getMessage()
    assert "KPipeline" in record.getMessage()


def test_a_dotted_module_that_is_absent_counts_as_not_installed(monkeypatch, caplog):
    def missing(name: str):
        # Importing a submodule fails on its top-level package.
        raise ModuleNotFoundError("No module named 'missingpkg'", name="missingpkg")

    monkeypatch.setattr("inference.media.availability.importlib.import_module", missing)

    with caplog.at_level(logging.INFO, logger=LOGGER):
        available = optional_engine_available("x", "missingpkg.sub", "Thing")

    assert available is False
    record = caplog.records[0]
    assert record.levelno == logging.INFO
    assert "not installed" in record.getMessage()


def test_an_import_failure_without_a_name_reports_no_phantom_dependency(monkeypatch, caplog):
    def weird(name: str):
        raise ModuleNotFoundError("cannot import")

    monkeypatch.setattr("inference.media.availability.importlib.import_module", weird)

    with caplog.at_level(logging.WARNING, logger=LOGGER):
        assert optional_engine_available("x", "weirdpkg", "Thing") is False

    message = caplog.records[0].getMessage()
    assert "weirdpkg" in message
    assert "None" not in message


def test_a_plain_import_failure_is_a_warning(monkeypatch, caplog):
    def broken(name: str):
        raise ImportError("undefined symbol: Thing")

    monkeypatch.setattr("inference.media.availability.importlib.import_module", broken)

    with caplog.at_level(logging.WARNING, logger=LOGGER):
        assert optional_engine_available("x", "brokenpkg", "Thing") is False

    record = caplog.records[0]
    assert record.levelno == logging.WARNING
    assert "undefined symbol: Thing" in record.getMessage()


@pytest.mark.parametrize("error", [ImportError("no export"), RuntimeError("boom")])
def test_a_lazy_export_that_raises_is_reported_not_raised(monkeypatch, caplog, error):
    # diffusers serves exports through a lazy module, which raises from
    # __getattr__ when the name is absent. Catalog build must not crash there.
    class Lazy(types.ModuleType):
        def __getattr__(self, name: str):
            raise error

    monkeypatch.setitem(sys.modules, "diffusers", Lazy("diffusers"))

    with caplog.at_level(logging.WARNING, logger=LOGGER):
        assert acestep_available() is False

    record = caplog.records[0]
    assert record.levelno == logging.WARNING
    assert "AceStepPipeline" in record.getMessage()


def test_a_symbol_that_is_none_counts_as_missing(monkeypatch, caplog):
    monkeypatch.setitem(
        sys.modules, "diffusers", fake_module("diffusers", AceStepPipeline=None)
    )

    with caplog.at_level(logging.WARNING, logger=LOGGER):
        assert acestep_available() is False

    assert "AceStepPipeline" in caplog.records[0].getMessage()


def test_the_catalog_logs_each_missing_engine_with_its_reason(monkeypatch, caplog):
    fake = fake_module("diffusers")

    def import_module(name: str):
        if name == "diffusers":
            return fake
        raise ModuleNotFoundError(f"No module named '{name}'", name=name)

    monkeypatch.setattr("inference.media.availability.importlib.import_module", import_module)

    with caplog.at_level(logging.INFO, logger=LOGGER):
        engines = [engine.engine_id for engine in default_media_engines()]

    assert "kokoro" not in engines
    assert "ace-step" not in engines
    infos = [record.getMessage() for record in caplog.records if record.levelno == logging.INFO]
    warnings = [
        record.getMessage() for record in caplog.records if record.levelno == logging.WARNING
    ]
    # The absent extra is normal and only informs; the broken install warns.
    assert any("kokoro" in message and "not installed" in message for message in infos)
    assert any("ace-step" in message and "AceStepPipeline" in message for message in warnings)


def test_a_lazy_export_error_keeps_its_path_out_of_the_reason(monkeypatch, caplog):
    class Lazy(types.ModuleType):
        def __getattr__(self, name: str):
            raise ImportError(f"cannot load /home/operator/private/{name}.bin")

    monkeypatch.setitem(sys.modules, "diffusers", Lazy("diffusers"))

    with caplog.at_level(logging.WARNING, logger=LOGGER):
        reason = optional_engine_reason("ace-step", "diffusers", "AceStepPipeline")

    # The report is a public payload: a short cause, not an upstream path.
    assert reason == "'diffusers' does not provide 'AceStepPipeline'"
    assert "/home/operator" not in reason
    # The diagnostic stays in the log, where the operator can read it.
    assert any("/home/operator" in record.getMessage() for record in caplog.records)


def test_the_report_names_what_would_enable_the_hosted_engine(monkeypatch):
    monkeypatch.delenv(LEGACY_DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_TOKEN_VARIABLE, raising=False)
    client = TestClient(create_app(make_settings(), []))

    with client:
        report = client.get("/v1/capabilities").json()

    entries = {entry["engine_id"]: entry for entry in report["media_engines"]}
    assert entries["deepgram-aura-2"] == {
        "engine_id": "deepgram-aura-2",
        "available": False,
        "reason": f"{DEEPGRAM_VARIABLE} is not set",
    }


def test_the_hosted_engine_reads_the_definition_credential(monkeypatch):
    monkeypatch.delenv(LEGACY_DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_TOKEN_VARIABLE, raising=False)
    monkeypatch.setenv(DEEPGRAM_VARIABLE, "dg-secret")
    client = TestClient(create_app(make_settings(), []))

    with client:
        report = client.get("/v1/capabilities").json()

    entries = {entry["engine_id"]: entry for entry in report["media_engines"]}
    assert entries["deepgram-aura-2"] == {
        "engine_id": "deepgram-aura-2",
        "available": True,
        "reason": None,
    }
    assert "dg-secret" not in str(report)


def test_the_old_hosted_variable_warns_once_without_the_value(monkeypatch, caplog):
    from inference.media import hosted

    monkeypatch.setattr(hosted, "_legacy_warning_emitted", False)
    monkeypatch.delenv(DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_TOKEN_VARIABLE, raising=False)
    monkeypatch.setenv(LEGACY_DEEPGRAM_VARIABLE, "old-deepgram-secret")

    with caplog.at_level(logging.WARNING, logger="inference.media.hosted"):
        client = TestClient(create_app(make_settings(), []))
        with client:
            report = client.get("/v1/capabilities").json()
        # Repeated probes and direct engine construction must not warn again.
        assert hosted.deepgram_available() is True
        assert hosted.deepgram_available() is True
        DeepgramSpeechEngine()

    entries = {entry["engine_id"]: entry for entry in report["media_engines"]}
    assert entries["deepgram-aura-2"]["available"] is True
    warnings = [
        record.getMessage()
        for record in caplog.records
        if "DEEPGRAM_API_KEY is deprecated" in record.getMessage()
    ]
    assert len(warnings) == 1
    assert all("old-deepgram-secret" not in record.getMessage() for record in caplog.records)
    assert "old-deepgram-secret" not in str(report)


def test_the_new_hosted_variable_wins_and_status_reports_the_source():
    loaded = shipped_media_catalog().get("media", "deepgram-aura-2")
    assert loaded is not None

    both = media_credential_status(
        loaded.definition,
        environ={DEEPGRAM_VARIABLE: "new-key", LEGACY_DEEPGRAM_VARIABLE: "old-key"},
    )
    assert both.api_key_set is True
    assert both.api_key_source == "environment"
    credential = deepgram_credential(
        environ={DEEPGRAM_VARIABLE: "new-key", LEGACY_DEEPGRAM_VARIABLE: "old-key"}
    )
    assert credential.api_key == "new-key"
    assert credential.source == "environment"

    legacy = media_credential_status(
        loaded.definition, environ={LEGACY_DEEPGRAM_VARIABLE: "old-key"}
    )
    assert legacy.api_key_set is True
    assert legacy.api_key_source == "environment"

    missing = media_credential_status(loaded.definition, environ={})
    assert missing.api_key_set is False
    assert missing.api_key_source == "unset"


def test_setting_both_deepgram_credential_names_is_refused(monkeypatch):
    monkeypatch.delenv(LEGACY_DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.setenv(DEEPGRAM_VARIABLE, "one-key")
    monkeypatch.setenv(DEEPGRAM_TOKEN_VARIABLE, "another-key")

    with pytest.raises(ConfigurationError, match="API_KEY and TOKEN"):
        media_catalog_and_availability()


def test_the_registry_reports_one_contract_row_per_engine(monkeypatch):
    monkeypatch.delenv(LEGACY_DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_TOKEN_VARIABLE, raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_TOGETHER_IMAGES__API_KEY", raising=False)
    monkeypatch.setitem(sys.modules, "diffusers", fake_module("diffusers"))

    engines, availability = media_catalog_and_availability()

    rows = {row.engine_id: row for row in availability}
    assert all(isinstance(row, MediaEngineAvailability) for row in availability)
    assert [row.engine_id for row in availability] == sorted(rows)
    # A row exists for every engine in the catalog and every optional one.
    assert set(rows) - {engine.engine_id for engine in engines} == {
        "ace-step",
        "deepgram-aura-2",
        "kokoro",
        "openai-images",
        "together-images",
    }
    assert rows["openai-images"].reason == (
        "INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY is not set"
    )
    assert rows["together-images"].reason == (
        "INFERENCE_INTEGRATIONS_TOGETHER_IMAGES__API_KEY is not set"
    )
    assert rows["deepgram-aura-2"].reason == f"{DEEPGRAM_VARIABLE} is not set"
    assert rows["ace-step"].reason == "'diffusers' does not provide 'AceStepPipeline'"
    assert rows["fake-image"] == MediaEngineAvailability(
        engine_id="fake-image", available=True
    )


def test_a_configured_rest_engine_has_an_available_row(monkeypatch):
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY", "sk-test")
    monkeypatch.delenv(LEGACY_DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_TOKEN_VARIABLE, raising=False)

    engines, availability = media_catalog_and_availability()

    rows = {row.engine_id: row for row in availability}
    assert rows["openai-images"].available is True
    assert rows["openai-images"].reason is None
    assert "openai-images" in {engine.engine_id for engine in engines}


def test_the_report_lists_a_configured_rest_engine(monkeypatch):
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY", "sk-test")
    monkeypatch.delenv(LEGACY_DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_TOKEN_VARIABLE, raising=False)
    client = TestClient(create_app(make_settings(), []))

    with client:
        report = client.get("/v1/capabilities").json()

    entries = {entry["engine_id"]: entry for entry in report["media_engines"]}
    assert entries["openai-images"]["available"] is True
    assert entries["openai-images"]["reason"] is None


def test_an_excluded_engine_leaves_no_availability_row(monkeypatch):
    monkeypatch.delenv(LEGACY_DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_TOKEN_VARIABLE, raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_TOGETHER_IMAGES__API_KEY", raising=False)

    engines, availability = media_catalog_and_availability(
        include_kokoro=False, include_deepgram=False, include_ace_step=False
    )

    catalog_ids = {engine.engine_id for engine in engines}
    assert catalog_ids == {
        "fake-image",
        "fake-music",
        "fake-sound-effect",
        "fake-speech",
        "fake-video",
    }
    # An excluded engine is not reported at all: neither present nor unavailable.
    # The REST definitions are not part of the include flags, so they still get
    # one row; neither hosted image definition has a key in this test.
    assert {row.engine_id for row in availability} == catalog_ids | {
        "openai-images",
        "together-images",
    }


def test_the_capability_report_explains_a_missing_engine(monkeypatch, caplog):
    # diffusers present without the pipeline class: a broken install, not an
    # absent extra, so the report must carry the probe's own warning text.
    monkeypatch.delenv(LEGACY_DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_VARIABLE, raising=False)
    monkeypatch.delenv(DEEPGRAM_TOKEN_VARIABLE, raising=False)
    monkeypatch.setitem(sys.modules, "diffusers", fake_module("diffusers"))

    with caplog.at_level(logging.INFO, logger=LOGGER):
        client = TestClient(create_app(make_settings(), []))
    with client:
        report = client.get("/v1/capabilities").json()

    entries = {entry["engine_id"]: entry for entry in report["media_engines"]}
    assert entries["ace-step"]["available"] is False
    reason = entries["ace-step"]["reason"]
    assert "AceStepPipeline" in reason
    # An engine this build can run is listed as available, with no reason.
    assert entries["fake-image"] == {
        "engine_id": "fake-image",
        "available": True,
        "reason": None,
    }
    # The reason is the same text the probe logged, not a second explanation.
    assert any(reason in record.getMessage() for record in caplog.records)


def test_a_complete_install_is_available_and_quiet(monkeypatch, caplog):
    monkeypatch.setitem(
        sys.modules, "diffusers", fake_module("diffusers", AceStepPipeline=object)
    )

    with caplog.at_level(logging.DEBUG, logger=LOGGER):
        assert acestep_available() is True

    assert caplog.records == []
