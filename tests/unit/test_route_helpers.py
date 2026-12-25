"""Focused tests for shared inference route helpers."""

from __future__ import annotations

import json
import logging
from types import SimpleNamespace

import pytest
from fastapi import HTTPException

from inference.api import (
    auditing,
    config_helpers,
    credentials,
    routes,
    streaming,
    verification,
)
from inference.api.schemas import RuntimeConfig
from inference.contracts.exceptions import (
    AuditUnavailableError,
    InvalidRequestError,
    ProviderExecutionError,
    ProviderNotFoundError,
    ProviderUnavailableError,
)
from inference.contracts.responses import ErrorDetail, StreamEvent, StreamEventType
from inference.integrations import KNOWN_ADAPTERS, load_catalog, shipped_catalog
from inference.main import create_app
from inference.monitoring.diagnostics import attached_occurrence, build_occurrence
from inference.providers.openai_compatible.verification import EndpointCheck
from inference.security import Principal
from inference.storage.connections import connection_secret_ref
from inference.storage.keys import ApiScope
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings


def _catalog():
    return load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)


def _principal() -> Principal:
    return Principal(
        key_id="key-1",
        name="admin",
        scopes=frozenset({ApiScope.ADMIN}),
    )


def _request():
    return SimpleNamespace(
        state=SimpleNamespace(request_id="req-helper-1"),
        headers={},
        client=None,
    )


def _verification_record():
    return SimpleNamespace(
        base_url="https://api.openai.com/v1",
        health_method="GET",
        health_path="models",
        verified_at=None,
        credential_sent=True,
    )


class _Audit:
    def __init__(self, *, unavailable: bool = False) -> None:
        self.unavailable = unavailable
        self.events: list[dict] = []

    async def emit_mandatory(self, event: dict) -> None:
        if self.unavailable:
            raise AuditUnavailableError("audit unavailable")
        self.events.append(event)


class _SecretStore:
    def __init__(self, values: dict[str, str] | None = None) -> None:
        self.values = dict(values or {})
        self.revision = 1

    def read(self, key: str) -> str | None:
        return self.values.get(key)

    def set(self, key: str, value: str) -> None:
        self.values[key] = value

    def delete(self, key: str) -> bool:
        return self.values.pop(key, None) is not None

    def stored_revision(self) -> int:
        return self.revision


class _Discovery:
    def __init__(self) -> None:
        self.invalidated: list[str] = []

    def invalidate_health(self, key: str) -> None:
        self.invalidated.append(key)


class _Models:
    def __init__(self) -> None:
        self.invalidated: list[str] = []

    def invalidate(self, key: str) -> None:
        self.invalidated.append(key)


class _Verifications:
    def __init__(self, current: dict | None = None) -> None:
        self.current = dict(current or {})
        self.cleared: list[tuple[str, object]] = []
        self.recorded: list[tuple[str, dict]] = []

    def get(self, key: str):
        return self.current.get(key)

    def clear(self, key: str, connection=None) -> None:
        self.cleared.append((key, connection))

    def record(self, key: str, **kwargs) -> None:
        self.recorded.append((key, kwargs))


def test_stream_error_frame_encodes_terminal_error() -> None:
    frame = streaming.stream_error_frame(
        "req-1", ErrorDetail(code="provider_error", message="failed")
    )

    assert frame.startswith("event: error\ndata: ")
    data = json.loads(frame.split("data: ", 1)[1])
    assert data["type"] == "error"
    assert data["request_id"] == "req-1"
    assert data["error"]["code"] == "provider_error"


def test_record_stream_occurrence_handles_store_and_missing_store() -> None:
    recorded = []
    occurrence = build_occurrence(
        severity="error",
        code="provider.execution-failed",
        operation="inference.stream",
        message="failed",
        source_boundary="inference.service",
    )
    container = SimpleNamespace(
        diagnostic_occurrences=SimpleNamespace(record=recorded.append)
    )

    streaming.record_stream_occurrence(container, occurrence)
    streaming.record_stream_occurrence(SimpleNamespace(), occurrence)
    streaming.record_stream_occurrence(
        SimpleNamespace(diagnostic_occurrences=None), occurrence
    )

    assert recorded == [occurrence]


@pytest.mark.asyncio
async def test_stream_event_source_emits_delta_then_provider_error() -> None:
    recorded = []
    delta = StreamEvent(
        type=StreamEventType.DELTA,
        request_id="req-stream-1",
        delta="hi",
    )

    class _Inference:
        async def stream(self, payload, preparation):
            yield delta
            raise ProviderExecutionError(
                "boom", provider_id="mock", model_id="mock-7b"
            )

    container = SimpleNamespace(
        inference=_Inference(),
        diagnostic_occurrences=SimpleNamespace(record=recorded.append),
    )
    payload = SimpleNamespace(request_id="req-stream-1")
    http_request = SimpleNamespace(
        state=SimpleNamespace(trace_id="trace-stream-1")
    )

    frames = [
        frame
        async for frame in streaming.stream_event_source(
            container, payload, object(), http_request
        )
    ]

    assert len(frames) == 2
    assert frames[0].startswith("event: delta\n")
    assert frames[1].startswith("event: error\n")
    data = json.loads(frames[1].split("data: ", 1)[1])
    assert data["type"] == "error"
    assert data["request_id"] == "req-stream-1"
    assert data["error"]["code"] == "provider_error"
    assert len(recorded) == 1
    assert recorded[0].code == "provider.execution-failed"
    assert recorded[0].operation == "inference.stream"
    assert recorded[0].request_id == "req-stream-1"


@pytest.mark.asyncio
async def test_stream_event_source_emits_internal_error_for_unhandled_failure() -> None:
    recorded = []

    class _Inference:
        async def stream(self, payload, preparation):
            if False:  # pragma: no cover - makes this an async generator
                yield StreamEvent(
                    type=StreamEventType.DELTA,
                    request_id="req-stream-2",
                )
            raise RuntimeError("kaboom")

    container = SimpleNamespace(
        inference=_Inference(),
        diagnostic_occurrences=SimpleNamespace(record=recorded.append),
    )
    payload = SimpleNamespace(request_id="req-stream-2")
    http_request = SimpleNamespace(
        state=SimpleNamespace(trace_id="trace-stream-2")
    )

    frames = [
        frame
        async for frame in streaming.stream_event_source(
            container, payload, object(), http_request
        )
    ]

    assert len(frames) == 1
    data = json.loads(frames[0].split("data: ", 1)[1])
    assert data["type"] == "error"
    assert data["error"]["code"] == "internal_error"
    assert recorded[0].code == "runtime.unhandled-exception"


def test_require_secret_store_returns_store_or_503() -> None:
    with pytest.raises(HTTPException) as error:
        credentials.require_secret_store(SimpleNamespace(secret_store=None))
    assert error.value.status_code == 503

    store = object()
    assert (
        credentials.require_secret_store(SimpleNamespace(secret_store=store)) is store
    )


def test_connection_verification_target_resolves_route_and_errors() -> None:
    catalog = _catalog()

    (
        connection_id,
        integration_id,
        loaded,
        definition,
        routes_obj,
        method,
        path,
    ) = verification.connection_verification_target(
        "conn-one", "inference:openai", catalog
    )

    assert connection_id == "conn-one"
    assert integration_id == "openai"
    assert loaded is catalog.get("inference", "openai")
    assert definition.id == "openai"
    assert routes_obj.health == "models"
    assert (method, path) == ("GET", "models")

    with pytest.raises(InvalidRequestError):
        verification.connection_verification_target(
            "bad_id", "inference:openai", catalog
        )
    with pytest.raises(ProviderNotFoundError):
        verification.connection_verification_target(
            "conn-one", "inference:missing", catalog
        )


def test_record_connection_verification_logs_and_records_failure(
    caplog: pytest.LogCaptureFixture,
) -> None:
    recorded = []
    container = SimpleNamespace(
        diagnostic_occurrences=SimpleNamespace(record=recorded.append)
    )
    actor = {"actor_key_id": "key-1", "actor_name": "admin", "actor_anonymous": False}

    with caplog.at_level(logging.INFO, logger="inference.api.routes"):
        verification.record_connection_verification(
            container,
            actor=actor,
            passed=True,
            integration_id="openai",
            connection_id="conn-one",
            service_kind="inference:openai",
            health_route="GET models",
            status_code=200,
            latency_ms=1.5,
        )
        verification.record_connection_verification(
            container,
            actor=actor,
            passed=False,
            integration_id="openai",
            connection_id="conn-one",
            service_kind="inference:openai",
            health_route="GET models",
            status_code=401,
            latency_ms=2.0,
        )
        verification.record_connection_verification(
            container,
            actor=actor,
            passed=False,
            integration_id="openai",
            connection_id="conn-one",
            service_kind="inference:openai",
            health_route="GET models",
            status_code=200,
            latency_ms=2.5,
            response_problem="the response body is not valid JSON",
        )

    assert len(recorded) == 2
    occurrence = recorded[0]
    assert occurrence.code == "integration.verification-failed"
    assert occurrence.operation == "connection.verify"
    assert occurrence.connection_id == "conn-one"
    assert occurrence.details["http_status"] == 401
    incompatible = recorded[1]
    assert incompatible.details["http_status"] == 200
    assert "response body was not compatible" in incompatible.message
    assert "the response body is not valid JSON" in incompatible.message
    messages = [
        record
        for record in caplog.records
        if record.getMessage() == "Connection verified through the admin API"
    ]
    assert len(messages) == 3
    assert messages[0].passed is True
    assert messages[0].status_code == 200
    assert messages[1].passed is False
    assert messages[1].diagnostic_code == "integration.verification-failed"
    assert messages[2].response_problem == "the response body is not valid JSON"


def test_credential_audit_event_builds_credentials_event() -> None:
    event = credentials.credential_audit_event(
        _principal(),
        _request(),
        event_type="integration.credential.updated",
        action="set",
        target_type="integration",
        target_id="openai",
        metadata={"apiKeySet": True},
    )

    assert event["eventType"] == "integration.credential.updated"
    assert event["category"] == "credentials"
    assert event["action"] == "set"
    assert event["target"] == {"type": "integration", "id": "openai"}
    assert event["actor"] == {"type": "service", "id": "key-1", "name": "admin"}
    assert event["metadata"] == {"apiKeySet": True}
    assert event["source"]["requestId"] == "req-helper-1"


def test_snapshot_apply_and_restore_integration_credential_invalidate_caches() -> None:
    store = _SecretStore({"openai": "sk-old"})
    previous_verification = _verification_record()
    verifications = _Verifications(current={"openai": previous_verification})
    container = SimpleNamespace(
        secret_store=store,
        discovery=_Discovery(),
        verifications=verifications,
        models=_Models(),
    )

    previous = credentials.snapshot_integration_credential(container, "openai")
    assert previous.previous_secret == "sk-old"
    assert previous.previous_verification is previous_verification
    removed = credentials.apply_integration_credential(
        container, "openai", "sk-new", previous
    )

    assert removed is False
    assert store.values["openai"] == "sk-new"
    assert container.discovery.invalidated == ["openai"]
    assert [name for name, _ in container.verifications.cleared] == ["openai"]
    assert container.models.invalidated == ["openai"]

    credentials.restore_integration_credential(container, "openai", previous)

    assert store.values["openai"] == "sk-old"
    assert container.verifications.recorded == [
        (
            "openai",
            {
                "base_url": "https://api.openai.com/v1",
                "health_method": "GET",
                "health_path": "models",
                "verified_at": None,
                "credential_sent": True,
            },
        )
    ]

    removal = credentials.snapshot_integration_credential(container, "openai")
    assert removal.previous_secret == "sk-old"
    removed = credentials.apply_integration_credential(
        container, "openai", None, removal
    )

    assert removed is True
    assert "openai" not in store.values
    credentials.restore_integration_credential(container, "openai", removal)
    assert store.values["openai"] == "sk-old"


def test_connection_credential_snapshot_and_restore() -> None:
    secret_ref = connection_secret_ref("conn-one")
    store = _SecretStore({secret_ref: "sk-old"})
    container = SimpleNamespace(secret_store=store)

    previous = credentials.snapshot_connection_credential(container, "conn-one")

    assert previous.previous_secret == "sk-old"
    status = previous.service.set("conn-one", "sk-new")
    assert status.secret_ref == secret_ref
    assert status.secret_set is True
    assert store.values[secret_ref] == "sk-new"

    credentials.restore_connection_credential("conn-one", previous)
    assert store.values[secret_ref] == "sk-old"


@pytest.mark.asyncio
async def test_write_credential_with_rollback_restores_on_audit_failure() -> None:
    restored: list[str] = []
    container = SimpleNamespace(audit=_Audit())

    result = await credentials.write_credential_with_rollback(
        container,
        snapshot=lambda: "old",
        write=lambda previous: f"new:{previous}",
        audit_event=lambda value: {"eventType": "credential.updated", "value": value},
        restore=restored.append,
    )

    assert result == "new:old"
    assert container.audit.events[0]["value"] == "new:old"
    assert restored == []

    failed = SimpleNamespace(audit=_Audit(unavailable=True))
    with pytest.raises(AuditUnavailableError):
        await credentials.write_credential_with_rollback(
            failed,
            snapshot=lambda: "old",
            write=lambda previous: f"new:{previous}",
            audit_event=lambda value: {
                "eventType": "credential.updated",
                "value": value,
            },
            restore=restored.append,
        )

    assert restored == ["old"]


def test_integration_credential_view_handles_provider_media_and_environment(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    container = SimpleNamespace(
        settings=make_settings(),
        config_store=None,
        credential_resolver=None,
    )
    definition = SimpleNamespace(kind="inference")
    resolved = SimpleNamespace(
        api_key="sk-test", source="managed", ignored_environment=False
    )
    monkeypatch.setattr(
        credentials, "provider_credential", lambda *args, **kwargs: resolved
    )

    assert credentials.integration_credential_view(container, definition, False) == (
        True,
        "managed",
        None,
        False,
    )

    resolved_env = SimpleNamespace(
        api_key="sk-test", source="environment", ignored_environment=True
    )
    monkeypatch.setattr(
        credentials, "provider_credential", lambda *args, **kwargs: resolved_env
    )
    monkeypatch.setattr(credentials, "both_sources_warning", lambda: "both sources")
    monkeypatch.setattr(
        credentials, "environment_fallback_warning", lambda: "environment fallback"
    )

    assert credentials.integration_credential_view(container, definition, False) == (
        True,
        "environment",
        "both sources",
        False,
    )
    assert credentials.integration_credential_view(container, definition, True) == (
        True,
        "environment",
        "environment fallback",
        False,
    )

    media_definition = SimpleNamespace(kind="media")
    media_status = SimpleNamespace(
        api_key_set=False, api_key_source="unset", warning="no key"
    )
    monkeypatch.setattr(
        credentials, "media_credential_status", lambda *args, **kwargs: media_status
    )
    restarting = SimpleNamespace(
        settings=container.settings,
        config_store=None,
        credential_resolver=SimpleNamespace(restart_required=True),
    )
    assert credentials.integration_credential_view(
        restarting, media_definition, False
    ) == (False, "unset", "no key", True)


def test_apply_admin_config_update_persists_supplied_setting() -> None:
    app = create_app(make_settings(), [MockProvider()])
    with TestClient(app) as client:
        container = client.app.state.container
        catalog = client.app.state.catalog
        invalidated: list[str] = []

        stored_document, document = config_helpers.apply_admin_config_update(
            RuntimeConfig(service_name="helper-test"),
            container,
            catalog,
            invalidated,
            None,
        )

    assert document["service_name"] == "helper-test"
    assert stored_document["config_version"] == 7
    assert invalidated == []


def test_verification_invalidation_helpers_and_admin_rollback() -> None:
    verifications = _Verifications()
    container = SimpleNamespace(verifications=verifications)
    connection = object()

    config_helpers.clear_invalidated_verifications(
        container, ["openai", "lmstudio"], connection, {}
    )
    assert verifications.cleared == [("openai", connection), ("lmstudio", connection)]

    previous = _verification_record()
    config_helpers.restore_invalidated_verifications(
        container, ["openai", "lmstudio"], {"openai": previous}
    )
    assert verifications.cleared[-1] == ("lmstudio", None)
    assert verifications.recorded == [
        (
            "openai",
            {
                "base_url": "https://api.openai.com/v1",
                "health_method": "GET",
                "health_path": "models",
                "verified_at": None,
                "credential_sent": True,
            },
        )
    ]

    class _ConfigStore:
        def __init__(self) -> None:
            self.restored: list[dict] = []

        def restore(self, document: dict) -> None:
            self.restored.append(document)

    store = _ConfigStore()
    config_helpers.rollback_admin_config(
        store,
        container,
        {"service_name": "previous"},
        ["openai"],
        {"openai": previous},
    )
    assert store.restored == [{"service_name": "previous"}]
    config_helpers.clear_invalidated_verifications(
        SimpleNamespace(verifications=None), ["openai"], connection, {}
    )
    config_helpers.restore_invalidated_verifications(
        SimpleNamespace(verifications=None), ["openai"], {}
    )


@pytest.mark.asyncio
async def test_audit_mutation_with_rollback_runs_rollback_on_failure() -> None:
    rollback: list[str] = []
    container = SimpleNamespace(audit=_Audit())

    await auditing.audit_mutation_with_rollback(
        container, {"eventType": "x"}, lambda: rollback.append("called")
    )
    assert rollback == []
    assert container.audit.events == [{"eventType": "x"}]

    failed = SimpleNamespace(audit=_Audit(unavailable=True))
    with pytest.raises(AuditUnavailableError):
        await auditing.audit_mutation_with_rollback(
            failed, {"eventType": "x"}, lambda: rollback.append("called")
        )
    assert rollback == ["called"]


@pytest.mark.asyncio
async def test_audit_verification_writes_verify_event() -> None:
    container = SimpleNamespace(audit=_Audit())

    await auditing.audit_verification(
        container,
        _principal(),
        _request(),
        event_type="integration.verified",
        target_type="integration",
        target_id="openai",
        outcome="failure",
        severity="warning",
        metadata={"serviceKind": "inference:openai"},
    )

    event = container.audit.events[0]
    assert event["eventType"] == "integration.verified"
    assert event["category"] == "administration"
    assert event["action"] == "verify"
    assert event["outcome"] == "failure"
    assert event["severity"] == "warning"
    assert event["target"] == {"type": "integration", "id": "openai"}
    assert event["metadata"] == {"serviceKind": "inference:openai"}
    assert event["actor"] == {"type": "service", "id": "key-1", "name": "admin"}
    assert event["source"]["requestId"] == "req-helper-1"


def test_verification_failure_occurrence_attaches_details() -> None:
    error = ProviderUnavailableError("unreachable", provider_id="lmstudio")

    auditing.verification_failure_occurrence(
        error,
        operation="integration.verify",
        integration_id="lmstudio",
        details={"http_status": 503},
    )

    occurrence = attached_occurrence(error)
    assert occurrence is not None
    assert occurrence.code == "integration.verification-failed"
    assert occurrence.operation == "integration.verify"
    assert occurrence.source_boundary.value == "integration.catalog"
    assert occurrence.provider_id == "lmstudio"
    assert occurrence.integration_id == "lmstudio"
    assert occurrence.details["http_status"] == 503


def test_verification_base_url_and_api_key(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    catalog = _catalog()
    loaded = catalog.get("inference", "openai")
    definition = loaded.definition
    settings_now = make_settings()

    assert (
        verification.verification_base_url(
            loaded,
            definition,
            SimpleNamespace(base_url="https://example.test/v1/"),
            settings_now,
            "openai",
        )
        == "https://example.test/v1"
    )
    with pytest.raises(InvalidRequestError):
        verification.verification_base_url(
            loaded,
            definition,
            SimpleNamespace(base_url="ftp://bad"),
            settings_now,
            "openai",
        )

    monkeypatch.setattr(
        verification,
        "effective_endpoint",
        lambda *args, **kwargs: "https://configured.test/v1",
    )
    monkeypatch.setattr(
        verification, "provider_api_key", lambda *args, **kwargs: "sk-secret"
    )
    monkeypatch.setattr(
        verification,
        "same_origin",
        lambda left, right: left == right,
    )
    container = SimpleNamespace(credential_resolver=None)

    assert (
        verification.verification_api_key(
            container,
            loaded,
            definition,
            SimpleNamespace(base_url="https://other.test/v1"),
            "https://other.test/v1",
            settings_now,
        )
        is None
    )
    assert (
        verification.verification_api_key(
            container,
            loaded,
            definition,
            SimpleNamespace(base_url="https://configured.test/v1"),
            "https://configured.test/v1",
            settings_now,
        )
        == "sk-secret"
    )
    assert (
        verification.verification_api_key(
            container,
            loaded,
            definition,
            None,
            "https://configured.test/v1",
            settings_now,
        )
        == "sk-secret"
    )


@pytest.mark.asyncio
async def test_probe_health_route_returns_check_and_records_failure(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    catalog = _catalog()
    loaded = catalog.get("inference", "openai")
    definition = loaded.definition
    settings_now = make_settings()
    routes_obj = routes.routes_for(definition)
    calls: list[dict] = []

    async def healthy(**kwargs) -> EndpointCheck:
        calls.append(kwargs)
        return EndpointCheck(
            status_code=200,
            latency_ms=1.5,
            text='{"object": "list", "data": []}',
        )

    monkeypatch.setattr(routes, "check_endpoint", healthy)
    container = SimpleNamespace(audit=_Audit())

    check = await verification.probe_health_route(
        container,
        _principal(),
        _request(),
        loaded=loaded,
        definition=definition,
        settings_now=settings_now,
        base_url="https://api.openai.com/v1",
        credential="sk-secret",
        routes=routes_obj,
        operation="integration.verify",
        integration_id="openai",
        connection_id=None,
        event_type="integration.verified",
        target_type="integration",
        target_id="openai",
        failure_metadata=lambda error: {"errorCode": error.code},
        check=routes.check_endpoint,
    )

    assert check.status_code == 200
    assert calls[0]["headers"] == {"Authorization": "Bearer sk-secret"}

    error = ProviderUnavailableError("unreachable", provider_id="openai")

    async def failed(**kwargs) -> EndpointCheck:
        raise error

    monkeypatch.setattr(routes, "check_endpoint", failed)
    failure_container = SimpleNamespace(audit=_Audit())

    with pytest.raises(ProviderUnavailableError) as raised:
        await verification.probe_health_route(
            failure_container,
            _principal(),
            _request(),
            loaded=loaded,
            definition=definition,
            settings_now=settings_now,
            base_url="https://api.openai.com/v1",
            credential=None,
            routes=routes_obj,
            operation="integration.verify",
            integration_id="openai",
            connection_id=None,
            event_type="integration.verified",
            target_type="integration",
            target_id="openai",
            failure_metadata=lambda error: {"errorCode": error.code},
            check=routes.check_endpoint,
        )

    assert raised.value is error
    assert attached_occurrence(error) is not None
    event = failure_container.audit.events[0]
    assert event["eventType"] == "integration.verified"
    assert event["outcome"] == "failure"
    assert event["metadata"] == {"errorCode": "provider_unavailable"}
