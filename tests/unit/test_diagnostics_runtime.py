"""Focused tests for runtime diagnostics, correlation, persistence and logs."""

from __future__ import annotations

import asyncio
import json
import logging
import os
import time
from datetime import UTC, datetime, timedelta
from pathlib import Path

import pytest
from pydantic import SecretStr

from inference.configuration.runtime import migrate_runtime_document
from inference.configuration.settings import ServiceSettings
from inference.contracts.diagnostics import (
    DiagnosticCategory,
    DiagnosticSeverity,
    DiagnosticSourceBoundary,
    create_event,
)
from inference.contracts.exceptions import (
    ProviderExecutionError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from inference.main import create_app
from inference.monitoring.diagnostics import build_occurrence
from inference.monitoring.logging import (
    JsonlFileHandler,
    configure_logging,
    log_write_failure_count,
    reset_log_write_failure_count,
)
from inference.providers.registry import ProviderRegistry
from inference.services.model_registry import ModelRegistry
from inference.services.provider_discovery import ProviderDiscoveryService
from inference.storage.credentials import CredentialResolver
from inference.storage.database import Database
from inference.storage.diagnostics import (
    DiagnosticOccurrenceQuery,
    DiagnosticOccurrenceStore,
)
from inference.workflow.artifacts import WorkflowArtifactStore
from inference.workflow.contracts import WorkflowStepRequest
from inference.workflow.service import WorkflowStepService
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient, make_settings


def test_provider_lifecycle_and_model_discovery_failures_persist(tmp_path: Path) -> None:
    async def scenario() -> None:
        store = DiagnosticOccurrenceStore(_database(tmp_path))

        class FailingProvider(MockProvider):
            async def startup(self) -> None:
                raise RuntimeError("startup boom")

            async def shutdown(self) -> None:
                raise RuntimeError("shutdown boom")

            async def discover_models(self):
                raise ProviderUnavailableError(
                    "provider down", provider_id=self.provider_id
                )

        registry = ProviderRegistry(occurrence_store=store)
        registry.register(FailingProvider())
        await registry.startup_all()
        await registry.shutdown_all()
        models = ModelRegistry(registry, occurrence_store=store)
        await models.refresh_all()
        codes = [item.code for item in store.query(DiagnosticOccurrenceQuery()).items]
        assert codes.count("provider.execution-failed") == 2
        assert "provider.health-degraded" in codes

    asyncio.run(scenario())


def _database(tmp_path: Path) -> Database:
    database = Database(tmp_path / "inference.db")
    database.initialize()
    return database


def _step_request(**overrides) -> WorkflowStepRequest:
    values = {
        "run_id": "run_1",
        "workflow_id": "workflow_1",
        "workflow_version": "1.0.0",
        "step_id": "write",
        "type_id": "text.generate",
        "type_version": "1.0.0",
        "configuration": {"template": "x", "format": "text"},
        "inputs": {},
        "output_name": "text",
        "provider": "mock",
        "model": "mock-7b",
        "attempt": 2,
        "project_id": "project_1",
        "trace_id": "trace-step-1",
    }
    values.update(overrides)
    return WorkflowStepRequest(**values)


def test_request_correlation_and_direct_runtime_occurrence(tmp_path: Path) -> None:
    database_path = tmp_path / "inference.db"
    provider = MockProvider(
        fail_with=ProviderExecutionError(
            "Provider failed opening /srv/private/weights.bin with sk-secret1234567890",
            provider_id="mock",
            model_id="mock-7b",
        )
    )
    settings = make_settings(database_path=str(database_path))
    app = create_app(settings, [provider], enable_database=True)
    with LoopbackTestClient(app) as client:
        response = client.post(
            "/v1/inference",
            headers={"x-request-id": "trace-http-1"},
            json={"messages": [{"role": "user", "content": "hi"}]},
        )
        assert response.status_code == 502
        assert response.headers["x-request-id"] == "trace-http-1"
        body = response.json()
        assert body["diagnostic_events"]
        event = body["diagnostic_events"][0]
        assert event["code"] == "provider.execution-failed"
        assert event["trace_id"] == "trace-http-1"
        assert event["source_boundary"] == "inference.service"
        assert "/srv/private" not in event["message"]
        assert "sk-secret" not in response.text

        store = client.app.state.container.diagnostic_occurrences
        assert store is not None
        page = store.query(DiagnosticOccurrenceQuery(trace_id="trace-http-1"))
        assert page.total == 1
        stored = page.items[0]
        assert stored.occurrence_id == event["occurrence_id"]
        assert stored.trace_id == "trace-http-1"
        assert stored.provider_id == "mock"
        assert "/srv/private" not in stored.message
        assert "sk-secret" not in stored.message

        with database_path.open("rb") as handle:
            assert handle.read(16) == b"SQLite format 3\x00"


def test_workflow_step_occurrences_are_returned_not_persisted(tmp_path: Path) -> None:
    database_path = tmp_path / "inference.db"
    settings = make_settings(database_path=str(database_path))
    app = create_app(settings, [MockProvider()], enable_database=True)
    with LoopbackTestClient(app) as client:
        request = {
            "run_id": "run_1",
            "workflow_id": "workflow_1",
            "workflow_version": "1.0.0",
            "step_id": "step_1",
            "type_id": "missing.type",
            "type_version": "1.0.0",
            "configuration": {},
            "inputs": {},
            "output_name": "result",
        }
        response = client.post(
            "/v1/workflow/steps/execute",
            headers={"x-request-id": "trace-workflow-1"},
            json=request,
        )
        assert response.status_code == 200
        payload = response.json()
        assert payload["status"] == "failed"
        assert payload["diagnostics"]
        assert payload["diagnostic_events"]
        event = payload["diagnostic_events"][0]
        assert event["trace_id"] == "trace-workflow-1"
        assert event["source_boundary"] == "workflow.runtime"

        invalid = client.post(
            "/v1/workflow/steps/execute",
            headers={"x-request-id": "trace-workflow-2"},
            json={**request, "configuration": {"x": "y" * 100_001}},
        )
        assert invalid.status_code == 422
        invalid_events = invalid.json()["diagnostic_events"]
        assert invalid_events
        assert invalid_events[0]["trace_id"] == "trace-workflow-2"

        store = client.app.state.container.diagnostic_occurrences
        assert store is not None
        assert store.query(DiagnosticOccurrenceQuery()).total == 0


def test_admin_runtime_occurrences_filters_redacts_and_requires_admin(
    tmp_path: Path,
) -> None:
    database_path = tmp_path / "inference.db"
    settings = ServiceSettings(
        _env_file=None,
        integrations_path="",
        database_path=str(database_path),
        auth_enabled=True,
        auth_bootstrap_token=SecretStr("bootstrap-token-1234567890"),
        log_level="WARNING",
        model_cache_ttl_seconds=0.0,
        provider_health_cache_seconds=0.0,
    )
    app = create_app(settings, [MockProvider()], enable_database=True)
    with LoopbackTestClient(app) as client:
        admin_headers = {"Authorization": "Bearer bootstrap-token-1234567890"}
        created = client.post(
            "/v1/admin/keys",
            headers=admin_headers,
            json={"name": "reader", "scopes": ["read"]},
        )
        assert created.status_code == 201
        reader_token = created.json()["token"]
        denied = client.get(
            "/v1/admin/diagnostics/occurrences",
            headers={"Authorization": f"Bearer {reader_token}"},
        )
        assert denied.status_code == 403

        store = client.app.state.container.diagnostic_occurrences
        assert store is not None
        first = build_occurrence(
            severity="error",
            code="provider.unavailable",
            operation="inference.chat",
            message="upstream failed at /home/alice/private/file with token=abc123",
            source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
            trace_id="trace-1",
            run_id="run-9",
            step_id="step-9",
            attempt=2,
            project_id="project-9",
            workflow_id="workflow-9",
            workflow_version="1.0.0",
            provider_id="mock",
            connection_id="conn-9",
            details={"attempt": 2, "unknown": "drop"},
        )
        second = build_occurrence(
            severity="warning",
            code="provider.health-degraded",
            operation="provider.health",
            message="degraded",
            source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
            provider_id="mock",
        )
        assert store.record(first)
        assert store.record(second)
        with pytest.raises(ValueError):
            create_event(
                severity="debug",
                category=DiagnosticCategory.RUNTIME,
                source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
                operation="debug",
                message="debug only",
            ).to_occurrence()

        response = client.get(
            "/v1/admin/diagnostics/occurrences",
            headers=admin_headers,
            params={
                "severity": "error",
                "code": "provider.unavailable",
                "run": "run-9",
                "step": "step-9",
                "attempt": 2,
                "project": "project-9",
                "workflow": "workflow-9@1.0.0",
                "provider": "mock",
                "connection": "conn-9",
                "trace": "trace-1",
                "limit": 10,
            },
        )
        assert response.status_code == 200, response.text
        body = response.json()
        assert body["total"] == 1
        assert body["items"][0]["occurrence_id"] == first.occurrence_id
        item = body["items"][0]
        assert "sk-" not in json.dumps(item)
        assert "abc123" not in json.dumps(item)
        assert "/home/alice" not in item["message"]
        assert item["details"] == {"attempt": 2}

        warning = client.get(
            "/v1/admin/diagnostics/occurrences",
            headers=admin_headers,
            params={"severity": "warning", "limit": 1, "offset": 0},
        )
        assert warning.json()["total"] == 1
        assert warning.json()["items"][0]["severity"] == "warning"

        too_wide = client.get(
            "/v1/admin/diagnostics/occurrences",
            headers=admin_headers,
            params={
                "since": (datetime.now(UTC) - timedelta(days=31)).isoformat(),
            },
        )
        assert too_wide.status_code == 400

        detail = client.get(
            f"/v1/admin/diagnostics/occurrences/{first.occurrence_id}",
            headers=admin_headers,
        )
        assert detail.status_code == 200
        assert detail.json()["occurrence_id"] == first.occurrence_id
        missing = client.get(
            "/v1/admin/diagnostics/occurrences/occ_rt_missing",
            headers=admin_headers,
        )
        assert missing.status_code == 404


def test_admin_runtime_fingerprints_aggregate_and_exclude_ids(tmp_path: Path) -> None:
    database_path = tmp_path / "inference.db"
    settings = ServiceSettings(
        _env_file=None,
        integrations_path="",
        database_path=str(database_path),
        log_level="WARNING",
        model_cache_ttl_seconds=0.0,
        provider_health_cache_seconds=0.0,
    )
    app = create_app(settings, [MockProvider()], enable_database=True)
    now = datetime.now(UTC)
    with LoopbackTestClient(app) as client:
        store = client.app.state.container.diagnostic_occurrences
        assert store is not None
        earliest = build_occurrence(
            severity="error",
            code="provider.unavailable",
            operation="inference.chat",
            message="first upstream failed",
            source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
            provider_id="mock",
            timestamp=now - timedelta(hours=3),
        )
        middle = build_occurrence(
            severity="error",
            code="provider.unavailable",
            operation="inference.chat",
            message="second upstream failed",
            source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
            provider_id="mock",
            timestamp=now - timedelta(hours=2),
        )
        other = build_occurrence(
            severity="warning",
            code="provider.health-degraded",
            operation="provider.health",
            message="health degraded",
            source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
            provider_id="mock",
            timestamp=now - timedelta(hours=1),
        )
        assert store.record(earliest)
        assert store.record(middle)
        assert store.record(other)

        ids = client.get("/v1/admin/diagnostics/occurrence-ids")
        assert ids.status_code == 200, ids.text
        assert ids.json()["total"] == 3
        assert set(ids.json()["items"]) == {
            earliest.occurrence_id,
            middle.occurrence_id,
            other.occurrence_id,
        }

        grouped = client.post(
            "/v1/admin/diagnostics/fingerprints/query",
            json={"limit": 50},
        )
        assert grouped.status_code == 200, grouped.text
        items = grouped.json()["items"]
        assert len(items) == 2
        top = next(item for item in items if item["code"] == "provider.unavailable")
        assert top["count"] == 2
        assert top["fingerprint"] == earliest.fingerprint
        assert (
            datetime.fromisoformat(top["first_seen_at"].replace("Z", "+00:00"))
            == earliest.timestamp
        )
        assert (
            datetime.fromisoformat(top["last_seen_at"].replace("Z", "+00:00"))
            == middle.timestamp
        )

        excluded = client.post(
            "/v1/admin/diagnostics/fingerprints/query",
            json={
                "limit": 50,
                "exclude_occurrence_ids": [earliest.occurrence_id],
            },
        )
        assert excluded.status_code == 200, excluded.text
        excluded_top = next(
            item
            for item in excluded.json()["items"]
            if item["code"] == "provider.unavailable"
        )
        assert excluded_top["count"] == 1
        assert excluded_top["first_seen_at"] == excluded_top["last_seen_at"]


def test_retry_lifecycle_warning_parent_error_and_single_owner_logs(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    class AlwaysBusy:
        def __init__(self) -> None:
            self.calls = 0

        async def infer(self, request):
            self.calls += 1
            raise ResourceExhaustedError(
                "busy sk-secret1234567890 at /home/alice/model",
                provider_id="mock",
                model_id="mock-7b",
                retry_after_seconds=0,
            )

    inference = AlwaysBusy()
    service = WorkflowStepService(
        inference=inference,
        media=None,
        artifacts=WorkflowArtifactStore(tmp_path / "artifacts"),
    )
    caplog.set_level(logging.WARNING, logger="inference.workflow.text_handlers")
    result = asyncio.run(service.execute(_step_request()))

    assert result.status == "failed"
    assert inference.calls == 4
    events = result.diagnostic_events
    assert len(events) == 4
    warnings = [event for event in events if event.severity is DiagnosticSeverity.WARNING]
    errors = [event for event in events if event.severity is DiagnosticSeverity.ERROR]
    assert len(warnings) == 3
    assert len(errors) == 1
    assert all(event.code == "workflow.provider-retry" for event in warnings)
    assert errors[0].code == "provider.resource-exhausted"
    assert errors[0].parent_occurrence_id == warnings[-1].occurrence_id
    assert errors[0].run_id == "run_1"
    assert errors[0].step_id == "write"
    assert errors[0].attempt == 2
    assert errors[0].project_id == "project_1"
    assert errors[0].workflow_id == "workflow_1"
    assert errors[0].trace_id == "trace-step-1"
    assert all(event.details == {"attempt": index} for index, event in enumerate(events, 1))
    assert "sk-secret" not in result.model_dump_json()
    assert "/home/alice" not in result.model_dump_json()

    owner_records = [
        record
        for record in caplog.records
        if record.name == "inference.workflow.text_handlers"
        and record.levelno >= logging.WARNING
    ]
    assert len(owner_records) == 4
    assert sum(record.diagnostic_code == "workflow.provider-retry" for record in owner_records) == 3


def test_retry_then_success_keeps_warning_without_error(tmp_path: Path) -> None:
    class Flaky:
        def __init__(self) -> None:
            self.calls = 0

        async def infer(self, request):
            self.calls += 1
            if self.calls == 1:
                raise ProviderUnavailableError(
                    "temporary", provider_id="mock", model_id="mock-7b", retry_after_seconds=0
                )
            return create_response()

    def create_response():
        from inference.contracts.models import FinishReason, Usage
        from inference.contracts.responses import InferenceOutput, InferenceResponse

        return InferenceResponse(
            request_id="req-1",
            provider_id="mock",
            model_id="mock-7b",
            output=InferenceOutput(text="ok"),
            finish_reason=FinishReason.STOP,
            usage=Usage(),
        )

    service = WorkflowStepService(
        inference=Flaky(),
        media=None,
        artifacts=WorkflowArtifactStore(tmp_path / "artifacts"),
    )
    result = asyncio.run(service.execute(_step_request()))

    assert result.status == "succeeded"
    assert result.outputs == {"text": "ok"}
    assert len(result.diagnostic_events) == 1
    event = result.diagnostic_events[0]
    assert event.severity is DiagnosticSeverity.WARNING
    assert event.code == "workflow.provider-retry"
    assert event.parent_occurrence_id is None


def test_lower_inference_service_does_not_duplicate_workflow_warning(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    from inference.services.container import build_container

    async def run() -> None:
        container = await build_container(
            make_settings(),
            [MockProvider(fail_with=ProviderUnavailableError("busy", retry_after_seconds=0))],
            media_engines=[],
        )
        try:
            service = WorkflowStepService(
                inference=container.inference,
                media=None,
                artifacts=WorkflowArtifactStore(tmp_path / "artifacts"),
            )
            caplog.set_level(logging.WARNING)
            result = await service.execute(_step_request())
            assert result.status == "failed"
            assert result.diagnostic_events
        finally:
            await container.aclose()

    asyncio.run(run())
    records = [
        record
        for record in caplog.records
        if record.levelno >= logging.WARNING and record.name.startswith("inference.")
    ]
    assert records
    assert all(record.name == "inference.workflow.text_handlers" for record in records)
    assert not any(
        record.name == "inference.services.inference_service" for record in records
    )


def test_credential_and_migration_warnings_are_deduplicated(tmp_path: Path) -> None:
    store = DiagnosticOccurrenceStore(_database(tmp_path))
    secret_store = type(
        "StubSecretStore",
        (),
        {
            "read": staticmethod(lambda definition_id: "managed"),
            "revision": 1,
            "stored_revision": staticmethod(lambda: 1),
        },
    )()
    resolver = CredentialResolver(secret_store, occurrence_store=store)
    assert resolver.resolve("openai", "environment-secret").source == "managed"
    # A repeated resolution keeps the single warning occurrence.
    resolver.resolve("openai", "environment-secret")
    page = store.query(DiagnosticOccurrenceQuery(code="configuration.credential-both-sources"))
    assert page.total == 1
    assert page.items[0].severity is DiagnosticSeverity.WARNING
    assert "environment-secret" not in page.items[0].message
    assert "managed" not in page.items[0].message

    migrate_runtime_document(
        {"config_version": 1, "auto_load_models": True}, occurrence_store=store
    )
    migrated = store.query(DiagnosticOccurrenceQuery(code="configuration.migration-warning"))
    assert migrated.total == 1


def test_provider_health_and_integration_verification_occurrences(tmp_path: Path) -> None:
    store = DiagnosticOccurrenceStore(_database(tmp_path))
    discovery = ProviderDiscoveryService(
        make_settings(provider_health_cache_seconds=0.0),
        secret_store=None,
        credential_resolver=None,
        occurrence_store=store,
    )

    async def check_health() -> None:
        provider = MockProvider(healthy=False, health_message="mock provider is unhealthy")
        await discovery.health(provider)
        # Repeated probes for the same degraded state do not duplicate.
        await discovery.health(provider)

    asyncio.run(check_health())
    health = store.query(DiagnosticOccurrenceQuery(code="provider.health-degraded"))
    assert health.total == 1
    assert health.items[0].category is DiagnosticCategory.PROVIDER
    assert health.items[0].severity is DiagnosticSeverity.WARNING

    database_path = tmp_path / "verify.db"
    settings = make_settings(database_path=str(database_path))
    app = create_app(settings, [MockProvider()], enable_database=True)

    async def failing_endpoint(**kwargs):
        raise ProviderUnavailableError("unreachable", provider_id="lmstudio")

    import inference.api.routes as routes

    original = routes.check_endpoint
    routes.check_endpoint = failing_endpoint
    try:
        with LoopbackTestClient(app) as client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                json={},
            )
            assert response.status_code == 503
            events = response.json()["diagnostic_events"]
            assert events
            assert events[0]["code"] == "integration.verification-failed"
            verify_store = client.app.state.container.diagnostic_occurrences
            assert verify_store is not None
            page = verify_store.query(
                DiagnosticOccurrenceQuery(code="integration.verification-failed")
            )
            assert page.total == 1
            assert page.items[0].severity is DiagnosticSeverity.ERROR
    finally:
        routes.check_endpoint = original


def test_catalog_warning_and_failed_load_are_persisted(tmp_path: Path) -> None:
    absent = tmp_path / "absent"
    database_path = tmp_path / "inference.db"
    settings = make_settings(
        database_path=str(database_path), integrations_path=str(absent)
    )
    app = create_app(settings, [MockProvider()], enable_database=True)
    with LoopbackTestClient(app) as client:
        store = client.app.state.container.diagnostic_occurrences
        assert store is not None
        page = store.query(DiagnosticOccurrenceQuery(code="integration.override-missing"))
        assert page.total == 1
        assert page.items[0].severity is DiagnosticSeverity.WARNING
        assert str(absent) not in page.items[0].message


def test_runtime_jsonl_log_sink_redacts_rotates_retains_and_never_breaks(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    root = logging.getLogger()
    old_handlers = list(root.handlers)
    old_level = root.level
    log_dir = tmp_path / "logs"
    log_dir.mkdir()
    old_log = log_dir / "runtime-20200101.jsonl"
    old_log.write_text('{"message":"old"}\n', encoding="utf-8")
    old_time = time.time() - 20 * 86400
    os.utime(old_log, (old_time, old_time))
    reset_log_write_failure_count()
    try:
        configure_logging(
            "INFO",
            False,
            log_dir=str(log_dir),
            retention_days=14,
            max_bytes=1024,
            backup_count=2,
        )
        logger = logging.getLogger("inference.test.sink")
        for index in range(12):
            logger.info(
                "secret sk-test1234567890 at /home/alice/private/file %d",
                index,
                extra={"authorization": "Bearer secret-token"},
            )
        files = sorted(log_dir.glob("runtime-*"))
        assert files
        assert any(path.name.endswith(".1") for path in files)
        assert not old_log.exists()
        content = "".join(path.read_text(encoding="utf-8") for path in files)
        assert "sk-test1234567890" not in content
        assert "secret-token" not in content
        assert "/home/alice" not in content
        lines = [line for line in content.splitlines() if line.strip()]
        assert all(json.loads(line)["message"] for line in lines[:1])
    finally:
        configure_logging("INFO", False)
        for handler in list(root.handlers):
            if handler not in old_handlers:
                root.removeHandler(handler)
        root.setLevel(old_level)

    # A bad target path must never raise to the caller; it increments failures.
    reset_log_write_failure_count()
    bad_target = tmp_path / "not-a-directory"
    bad_target.write_text("x", encoding="utf-8")
    handler = JsonlFileHandler(path=bad_target / "runtime.jsonl", retention_days=14)
    handler.addFilter(lambda record: True)
    handler.setFormatter(logging.Formatter("%(message)s"))
    record = logging.LogRecord("x", logging.INFO, __file__, 1, "hi", None, None)
    handler.emit(record)
    assert log_write_failure_count() == 1


def test_database_schema_v3_creates_occurrence_table(tmp_path: Path) -> None:
    database = _database(tmp_path)
    with database.connect() as connection:
        version = connection.execute("PRAGMA user_version").fetchone()[0]
        table = connection.execute(
            "SELECT name FROM sqlite_master WHERE type='table' AND name='diagnostic_occurrences'"
        ).fetchone()
    assert version == 3
    assert table is not None


def test_occurrence_write_failure_never_breaks_operation(tmp_path: Path) -> None:
    store = DiagnosticOccurrenceStore(_database(tmp_path))
    occurrence = build_occurrence(
        severity="error",
        code="storage.write-failed",
        operation="inference.chat",
        message="failed",
        source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
    )

    class BrokenDatabase:
        def connect(self):
            raise OSError("disk unavailable")

    store._database = BrokenDatabase()  # type: ignore[assignment]
    assert store.record(occurrence) is False
    assert store.write_failure_count == 1
    assert store.get(occurrence.occurrence_id) is None

    class BrokenConnectionDatabase:
        def connect(self):
            raise RuntimeError("read failed")

    store._database = BrokenConnectionDatabase()  # type: ignore[assignment]
    assert store.query(DiagnosticOccurrenceQuery()).total == 0


def test_store_retention_enforces_age_and_row_limits(tmp_path: Path) -> None:
    now = datetime(2026, 12, 18, 12, 0, tzinfo=UTC)
    store = DiagnosticOccurrenceStore(_database(tmp_path), max_rows=2, now=now)
    old = build_occurrence(
        severity="warning",
        code="provider.health-degraded",
        operation="provider.health",
        message="old",
        source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
        timestamp=now - timedelta(days=31),
    )
    first = build_occurrence(
        severity="warning",
        code="provider.health-degraded",
        operation="provider.health",
        message="first",
        source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
        timestamp=now - timedelta(minutes=2),
    )
    second = build_occurrence(
        severity="warning",
        code="provider.health-degraded",
        operation="provider.health",
        message="second",
        source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
        timestamp=now - timedelta(minutes=1),
    )
    third = build_occurrence(
        severity="warning",
        code="provider.health-degraded",
        operation="provider.health",
        message="third",
        source_boundary=DiagnosticSourceBoundary.INFERENCE_SERVICE,
        timestamp=now,
    )
    for item in (old, first, second, third):
        assert store.record(item)
    store.cleanup(now=now)
    page = store.query(DiagnosticOccurrenceQuery(limit=100))
    assert page.total == 2
    assert {item.occurrence_id for item in page.items} == {
        second.occurrence_id,
        third.occurrence_id,
    }


def test_provider_error_codes_and_deprecated_environment_warning(tmp_path: Path) -> None:
    from inference.contracts.exceptions import (
        ProviderAuthenticationError,
        ProviderProtocolError,
        ProviderTimeoutError,
    )
    from inference.monitoring.diagnostics import build_error_occurrence

    cases = (
        (ProviderAuthenticationError("auth"), "provider.authentication-failed"),
        (ProviderTimeoutError("slow"), "inference.provider-timeout"),
        (ProviderProtocolError("bad"), "provider.protocol-error"),
        (ProviderUnavailableError("down"), "provider.unavailable"),
    )
    for error, expected in cases:
        occurrence = build_error_occurrence(
            error,
            operation="inference.chat",
            source_boundary="inference.service",
        )
        assert occurrence.code == expected
        assert occurrence.severity is DiagnosticSeverity.ERROR

    store = DiagnosticOccurrenceStore(_database(tmp_path))
    resolver = CredentialResolver(None, occurrence_store=store)
    resolved = resolver.resolve("anthropic", "environment-only")
    assert resolved.source == "environment"
    page = store.query(DiagnosticOccurrenceQuery(code="configuration.credential-deprecated"))
    assert page.total == 1
    assert page.items[0].severity is DiagnosticSeverity.WARNING
    assert "environment-only" not in page.items[0].message
