"""Optional media engines: one availability check, one logged reason."""

from __future__ import annotations

import logging
import sys
import types

import pytest

from inference.media import acestep_available, default_media_engines, kokoro_available
from inference.media.availability import optional_engine_available

LOGGER = "inference.media.availability"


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


def test_a_complete_install_is_available_and_quiet(monkeypatch, caplog):
    monkeypatch.setitem(
        sys.modules, "diffusers", fake_module("diffusers", AceStepPipeline=object)
    )

    with caplog.at_level(logging.DEBUG, logger=LOGGER):
        assert acestep_available() is True

    assert caplog.records == []
