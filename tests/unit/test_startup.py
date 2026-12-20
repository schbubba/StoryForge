"""Focused tests for startup helpers extracted from inference.main."""

from __future__ import annotations

import logging
from pathlib import Path

import pytest

from inference.contracts.exceptions import ConfigurationError
from inference.integrations import (
    KNOWN_ADAPTERS,
    IntegrationLoadError,
    load_catalog,
    shipped_catalog,
)
from inference.monitoring.diagnostics import attached_occurrence
from inference.startup import build_auth_service, prepare_startup, start_audit_emitter
from inference.startup_catalog import load_startup_catalog
from tests.support import make_settings


class _Occurrences:
    def __init__(self) -> None:
        self.items: list = []

    def record(self, occurrence) -> None:
        self.items.append(occurrence)


def test_catalog_helper_warns_and_records_missing_override(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    absent = tmp_path / "absent"
    occurrences = _Occurrences()
    log = logging.getLogger("inference.test.startup")

    with caplog.at_level(logging.WARNING, logger="inference.test.startup"):
        catalog = load_startup_catalog(
            make_settings(integrations_path=str(absent)),
            occurrences,
            log=log,
        )

    expected = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    assert catalog.digest == expected.digest
    assert len(occurrences.items) == 1
    occurrence = occurrences.items[0]
    assert occurrence.code == "integration.override-missing"
    assert occurrence.severity.value == "warning"
    assert occurrence.details == {"setting": "integrations_path"}
    record = next(
        entry
        for entry in caplog.records
        if entry.getMessage().startswith(
            "Integration override directory does not exist"
        )
    )
    assert record.path == str(absent)
    assert record.diagnostic_code == "integration.override-missing"
    assert record.category == "integration"
    assert record.source_boundary == "integration.catalog"


def test_catalog_helper_records_invalid_override_and_attaches_error(
    tmp_path: Path,
) -> None:
    path = tmp_path / "overrides"
    path.write_text("not a directory", encoding="utf-8")
    occurrences = _Occurrences()
    log = logging.getLogger("inference.test.startup")

    with pytest.raises(ConfigurationError) as caught:
        load_startup_catalog(
            make_settings(integrations_path=str(path)),
            occurrences,
            log=log,
        )

    assert str(path.resolve()) in str(caught.value)
    assert caught.value.details["setting"] == "integrations_path"
    attached = attached_occurrence(caught.value)
    assert attached is not None
    assert attached.code == "integration.override-path-invalid"
    assert len(occurrences.items) == 1
    assert occurrences.items[0].occurrence_id == attached.occurrence_id


def test_catalog_helper_records_failed_load_and_attaches_error() -> None:
    occurrences = _Occurrences()
    log = logging.getLogger("inference.test.startup")

    def broken(*args, **kwargs):
        raise IntegrationLoadError(
            "integrations/inference/broken/integration.yaml", "id", "bad definition"
        )

    with pytest.raises(IntegrationLoadError) as caught:
        load_startup_catalog(
            make_settings(integrations_path=""),
            occurrences,
            log=log,
            loader=broken,
        )

    attached = attached_occurrence(caught.value)
    assert attached is not None
    assert attached.code == "integration.catalog-load-failed"
    assert len(occurrences.items) == 1
    assert occurrences.items[0].code == "integration.catalog-load-failed"


def test_prepare_startup_warns_when_database_is_disabled(
    caplog: pytest.LogCaptureFixture,
) -> None:
    settings = make_settings(database_path="")
    log = logging.getLogger("inference.test.startup")

    with caplog.at_level(logging.WARNING, logger="inference.test.startup"):
        resources = prepare_startup(
            settings,
            enable_database=True,
            config_store=None,
            api_keys=None,
            verifications=None,
            secret_store=None,
            log=log,
        )

    assert resources.settings is settings
    assert resources.config_store is None
    assert resources.api_keys is None
    assert resources.verifications is None
    assert resources.secret_store is None
    assert resources.diagnostic_store is None
    record = next(
        entry
        for entry in caplog.records
        if entry.getMessage().startswith(
            "Runtime configuration database disabled"
        )
    )
    assert record.setting == "database_path"
    assert record.diagnostic_code == "configuration.database-disabled"
    assert record.category == "configuration"
    assert record.source_boundary == "inference.service"


def test_prepare_startup_keeps_injected_stores_when_database_is_off() -> None:
    settings = make_settings()
    config = object()
    keys = object()
    verifications = object()
    secret_store = object()
    log = logging.getLogger("inference.test.startup")

    resources = prepare_startup(
        settings,
        enable_database=False,
        config_store=config,
        api_keys=keys,
        verifications=verifications,
        secret_store=secret_store,
        log=log,
    )

    assert resources.settings is settings
    assert resources.config_store is config
    assert resources.api_keys is keys
    assert resources.verifications is verifications
    assert resources.secret_store is secret_store
    assert resources.diagnostic_store is None


def test_build_auth_service_returns_none_when_authentication_is_off() -> None:
    log = logging.getLogger("inference.test.startup")

    assert build_auth_service(
        make_settings(), None, network_bind=False, log=log
    ) is None


def test_build_auth_service_requires_a_key_store() -> None:
    settings = make_settings(auth_enabled=True)
    log = logging.getLogger("inference.test.startup")

    with pytest.raises(ConfigurationError) as caught:
        build_auth_service(settings, None, network_bind=False, log=log)

    assert caught.value.details["setting"] == "auth_enabled"
    assert "API-key store" in caught.value.message


@pytest.mark.asyncio
async def test_start_audit_emitter_starts_supplied_emitter() -> None:
    class _Emitter:
        def __init__(self) -> None:
            self.started = False

        async def start(self) -> None:
            self.started = True

    emitter = _Emitter()
    resolved = await start_audit_emitter(make_settings(), emitter)

    assert resolved is emitter
    assert emitter.started is True


@pytest.mark.asyncio
async def test_start_audit_emitter_is_none_without_configuration() -> None:
    settings = make_settings(audit_service_url=None, audit_service_token=None)

    assert await start_audit_emitter(settings, None) is None
