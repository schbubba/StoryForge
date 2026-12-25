"""Security audit producer, contract and failure-policy tests."""

from __future__ import annotations

import json
import time
from pathlib import Path

import httpx
import pytest
from pydantic import ValidationError

from inference.audit import (
    CONTRACT_SERVICE,
    SCHEMA_VERSION,
    AuditEmitter,
    build_event,
    delegation_from_request,
)
from inference.configuration.runtime import runtime_document, with_config_version
from inference.configuration.settings import ServiceSettings, check_environment
from inference.contracts.exceptions import AuditUnavailableError
from inference.main import create_app
from inference.providers.openai_compatible.verification import EndpointCheck
from inference.storage.config import RuntimeConfigStore, remove_runtime_secrets
from inference.storage.database import Database
from inference.storage.keys import ApiKeyStore, ApiScope
from inference.storage.vault import SecretVault
from inference.storage.verification import IntegrationVerificationStore
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings


def _auth(token: str) -> dict[str, str]:
    return {"Authorization": f"Bearer {token}"}


def _event() -> dict:
    return build_event(
        "config.updated",
        "administration",
        "update",
        actor={"type": "service", "id": "key-1", "name": "admin"},
        target_type="runtime_config",
        target_id="runtime",
        metadata={"changedSettings": ["service_name"]},
    )


def _wait_for(predicate, timeout: float = 2.0) -> None:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.01)
    assert predicate()


def test_audit_settings_are_infrastructure_only_and_need_both_values():
    settings = make_settings(
        audit_service_url="http://127.0.0.1:5555/v1/",
        audit_service_token="runtime-secret",
    )

    assert settings.audit_service_url == "http://127.0.0.1:5555/v1"
    document = runtime_document(settings)
    assert "audit_service_url" not in document
    assert "audit_service_token" not in document
    assert "runtime-secret" not in json.dumps(document)

    check_environment(
        {
            "INFERENCE_AUDIT_SERVICE_URL": "http://127.0.0.1:5555/v1",
            "INFERENCE_AUDIT_SERVICE_TOKEN": "runtime-secret",
        }
    )
    with pytest.raises(ValidationError):
        ServiceSettings(
            _env_file=None,
            audit_service_url="http://127.0.0.1:5555/v1",
        )
    with pytest.raises(ValidationError):
        ServiceSettings(
            _env_file=None,
            audit_service_url="http://audit.example.test/v1",
            audit_service_token="runtime-secret",
        )


def test_audit_tls_ca_file_is_validated_and_infrastructure_only(tmp_path):
    ca_file = tmp_path / "ca.crt"
    ca_file.write_text("test-ca", encoding="utf-8")
    settings = make_settings(
        audit_service_url="https://audit.example.test/v1/",
        audit_service_token="runtime-secret",
        audit_service_ca_file=str(ca_file),
    )
    assert settings.audit_service_ca_file == str(ca_file)
    document = runtime_document(settings)
    assert "audit_service_ca_file" not in document
    with pytest.raises(ValidationError):
        ServiceSettings(
            _env_file=None,
            audit_service_url="https://audit.example.test/v1",
            audit_service_token="runtime-secret",
            audit_service_ca_file=str(tmp_path / "missing.crt"),
        )


def test_delegated_actor_header_becomes_safe_audit_delegation():
    import base64

    payload = json.dumps(
        {"type": "human", "id": "u_owner", "name": "Owner"}
    ).encode("utf-8")
    header = base64.urlsafe_b64encode(payload).decode("ascii").rstrip("=")

    class Request:
        headers = {"x-storyforge-delegated-actor": header}

    delegation = delegation_from_request(Request())
    event = build_event(
        "config.updated",
        "administration",
        "update",
        delegation=delegation,
    )

    assert delegation == [{"type": "human", "id": "u_owner", "name": "Owner"}]
    assert event["delegation"] == delegation

    class Spoofed:
        headers = {"x-storyforge-delegated-actor": "not-base64!"}

    assert delegation_from_request(Spoofed()) == []


@pytest.mark.asyncio
async def test_mandatory_event_sends_contract_and_bearer_token():
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        if request.method == "GET":
            return httpx.Response(200, json={"status": "healthy"})
        if request.url.path.endswith("/events/preflight"):
            return httpx.Response(204)
        return httpx.Response(201, json={"sequence": 1})

    emitter = AuditEmitter(
        "http://127.0.0.1:5555/v1/",
        "runtime-secret",
        transport=httpx.MockTransport(handler),
    )
    await emitter.start()
    try:
        await emitter.preflight(_event())
        await emitter.emit_mandatory(_event())
    finally:
        await emitter.aclose()

    assert [request.url.path for request in seen] == [
        "/v1/events/preflight",
        "/v1/events",
    ]
    assert seen[0].headers["authorization"] == "Bearer runtime-secret"
    posted = seen[1]
    assert posted.headers["authorization"] == "Bearer runtime-secret"
    body = json.loads(posted.content)
    assert body["schemaVersion"] == SCHEMA_VERSION
    assert body["eventType"] == "config.updated"
    assert body["source"]["service"] == CONTRACT_SERVICE
    assert body["eventId"].startswith("aud_")
    assert body["outcome"] == "success"
    assert body["actor"] == {"type": "service", "id": "key-1", "name": "admin"}


@pytest.mark.asyncio
async def test_mandatory_event_retries_and_fails_closed_when_unavailable():
    attempts = 0

    def flaky(request: httpx.Request) -> httpx.Response:
        nonlocal attempts
        if request.method == "POST":
            attempts += 1
            if attempts < 3:
                return httpx.Response(503)
        return httpx.Response(201)

    emitter = AuditEmitter(
        "http://127.0.0.1:5555/v1",
        "token",
        transport=httpx.MockTransport(flaky),
    )
    try:
        await emitter.emit_mandatory(_event())
    finally:
        await emitter.aclose()
    assert attempts == 3

    unavailable = AuditEmitter(
        "http://127.0.0.1:5555/v1",
        "token",
        transport=httpx.MockTransport(
            lambda request: httpx.Response(503)
            if request.method == "GET"
            else httpx.Response(503)
        ),
    )
    try:
        with pytest.raises(AuditUnavailableError):
            await unavailable.preflight(_event())
        with pytest.raises(AuditUnavailableError):
            await unavailable.emit_mandatory(_event())
    finally:
        await unavailable.aclose()


@pytest.mark.asyncio
async def test_best_effort_queue_retries_without_blocking():
    attempts = 0

    def flaky(request: httpx.Request) -> httpx.Response:
        nonlocal attempts
        attempts += 1
        return httpx.Response(503) if attempts == 1 else httpx.Response(201)

    emitter = AuditEmitter(
        "http://127.0.0.1:5555/v1",
        "token",
        transport=httpx.MockTransport(flaky),
    )
    await emitter.start()
    try:
        await emitter.enqueue(_event())
        await emitter.flush()
    finally:
        await emitter.aclose()
    assert attempts == 2


def _audited_app(tmp_path: Path):
    database = Database(tmp_path / "inference.db")
    database.initialize()
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    verifications = IntegrationVerificationStore(database)
    _, admin = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    _, reader = keys.create(name="reader", scopes=(ApiScope.READ,))
    settings = make_settings(
        database_path=str(tmp_path / "inference.db"),
        auth_enabled=True,
    )
    config.save(
        with_config_version(remove_runtime_secrets(runtime_document(settings)))
    )
    events: list[dict] = []
    mode = {"unavailable": False, "event_failure": False}

    def handler(request: httpx.Request) -> httpx.Response:
        if request.method == "GET":
            return httpx.Response(503 if mode["unavailable"] else 200)
        if mode["unavailable"]:
            return httpx.Response(503)
        payload = json.loads(request.content)
        if request.url.path.endswith("/events/preflight"):
            return httpx.Response(204)
        if mode["event_failure"]:
            return httpx.Response(503)
        events.append(payload)
        return httpx.Response(201, json={"sequence": len(events)})

    emitter = AuditEmitter(
        "http://127.0.0.1:5555/v1",
        "runtime-token",
        transport=httpx.MockTransport(handler),
    )
    app = create_app(
        settings,
        [MockProvider()],
        config_store=config,
        api_keys=keys,
        verifications=verifications,
        secret_store=SecretVault(tmp_path / "inference.db"),
        audit_emitter=emitter,
    )
    return app, admin, reader, config, keys, events, mode


def test_runtime_service_lifecycle_events_are_optional_and_safe(tmp_path: Path):
    app, _, _, _, _, events, _ = _audited_app(tmp_path)
    with TestClient(app) as client:
        assert client.get("/v1/health").status_code == 200
    _wait_for(
        lambda: {"service.started", "service.stopped"}
        <= {event["eventType"] for event in events}
    )
    by_type = {event["eventType"]: event for event in events}
    for event_type in ("service.started", "service.stopped"):
        event = by_type[event_type]
        assert event["category"] == "system"
        assert event["actor"]["type"] == "service"
        assert event["target"] == {
            "type": "service",
            "id": CONTRACT_SERVICE,
        }
        assert event["metadata"] == {"service": CONTRACT_SERVICE}


def test_route_mutations_are_audited_without_secrets(tmp_path: Path):
    app, admin, _, _, _, events, _ = _audited_app(tmp_path)
    secret = "sk-audit-must-not-leak"
    with TestClient(app) as client:
        updated = client.put(
            "/v1/admin/config",
            headers=_auth(admin),
            json={"service_name": "audited"},
        )
        created = client.post(
            "/v1/admin/keys",
            headers=_auth(admin),
            json={"name": "ci", "scopes": ["read"]},
        )
        created_body = created.json()
        revoked = client.delete(
            f"/v1/admin/keys/{created_body['key_id']}",
            headers=_auth(admin),
        )
        credential = client.put(
            "/v1/admin/integrations/openai/credential",
            headers=_auth(admin),
            json={"api_key": secret},
        )

    assert updated.status_code == 200
    assert created.status_code == 201
    assert revoked.status_code == 204
    assert credential.status_code == 200

    by_type = {event["eventType"]: event for event in events}
    assert {
        "config.updated",
        "api_key.created",
        "api_key.revoked",
        "integration.credential.updated",
    } <= set(by_type)
    assert by_type["config.updated"]["metadata"]["changedSettings"] == [
        "service_name"
    ]
    assert by_type["config.updated"]["actor"]["name"] == "admin"
    assert by_type["config.updated"]["source"]["service"] == CONTRACT_SERVICE
    assert "requestId" in by_type["config.updated"]["source"]
    assert by_type["api_key.created"]["target"]["type"] == "api_key"
    assert by_type["api_key.revoked"]["action"] == "revoke"
    assert by_type["integration.credential.updated"]["action"] == "set"
    serialized = json.dumps(events)
    assert secret not in serialized
    assert created_body["token"] not in serialized


def test_denied_auth_is_recorded_and_never_reveals_scope_access(tmp_path: Path):
    app, _, reader, _, _, events, _ = _audited_app(tmp_path)
    with TestClient(app) as client:
        anonymous = client.get("/v1/admin/config")
        forbidden = client.get("/v1/admin/config", headers=_auth(reader))
        _wait_for(lambda: len(events) >= 2)

    assert anonymous.status_code == 401
    assert forbidden.status_code == 403
    denied = [event for event in events if event["eventType"] == "auth.api.denied"]
    assert len(denied) == 2
    assert denied[0]["category"] == "authentication"
    assert denied[1]["category"] == "authorization"
    assert denied[0]["outcome"] == "denied"
    assert denied[0]["actor"]["type"] == "anonymous"
    assert denied[0]["metadata"]["requiredScope"] == "admin"
    assert "authorization" not in denied[0]["reason"].lower()
    assert denied[1]["actor"]["type"] == "service"
    assert denied[1]["actor"]["name"] == "reader"
    assert denied[1]["actor"]["id"]


def test_mandatory_mutations_fail_closed_when_audit_is_unavailable(tmp_path: Path):
    app, admin, _, config, keys, events, mode = _audited_app(tmp_path)
    mode["unavailable"] = True
    before_config = config.load()
    before_keys = keys.count()
    with TestClient(app) as client:
        config_response = client.put(
            "/v1/admin/config",
            headers=_auth(admin),
            json={"service_name": "must-not-save"},
        )
        key_response = client.post(
            "/v1/admin/keys",
            headers=_auth(admin),
            json={"name": "must-not-create", "scopes": ["read"]},
        )

    assert config_response.status_code == 503
    assert config_response.json()["error"]["code"] == "audit_unavailable"
    assert config.load() == before_config
    assert key_response.status_code == 503
    assert key_response.json()["error"]["code"] == "audit_unavailable"
    assert keys.count() == before_keys
    assert events == []


def test_mandatory_mutation_rolls_back_when_event_write_fails(tmp_path: Path):
    app, admin, _, config, keys, events, mode = _audited_app(tmp_path)
    mode["event_failure"] = True
    before_config = config.load()
    existing, existing_token = keys.create(name="existing", scopes=(ApiScope.READ,))
    before_keys = keys.count()
    with TestClient(app) as client:
        config_response = client.put(
            "/v1/admin/config",
            headers=_auth(admin),
            json={"service_name": "must-be-rolled-back"},
        )
        create_response = client.post(
            "/v1/admin/keys",
            headers=_auth(admin),
            json={"name": "must-be-rolled-back", "scopes": ["read"]},
        )
        revoke_response = client.delete(
            f"/v1/admin/keys/{existing.key_id}",
            headers=_auth(admin),
        )
        credential_response = client.put(
            "/v1/admin/integrations/openai/credential",
            headers=_auth(admin),
            json={"api_key": "sk-must-be-rolled-back"},
        )
        connection_response = client.put(
            "/v1/admin/connections/conn-one/credential",
            headers=_auth(admin),
            json={"api_key": "connection-must-be-rolled-back"},
        )

    assert config_response.status_code == 503
    assert create_response.status_code == 503
    assert revoke_response.status_code == 503
    assert credential_response.status_code == 503
    assert connection_response.status_code == 503
    assert config.load() == before_config
    assert keys.count() == before_keys
    assert keys.authenticate(existing_token) is not None
    vault = SecretVault(tmp_path / "inference.db")
    assert vault.read("openai") is None
    assert vault.read("connection-conn-one") is None
    assert events == []


def test_integration_verification_failures_are_audited_and_roll_back(
    tmp_path: Path, monkeypatch
):
    import inference.api.routes as routes

    app, admin, _, _, _, events, mode = _audited_app(tmp_path)
    verifications = IntegrationVerificationStore(Database(tmp_path / "inference.db"))
    previous = verifications.record(
        "openai",
        base_url="https://api.openai.com/v1",
        health_method="GET",
        health_path="models",
    )

    async def failed(**_kwargs) -> EndpointCheck:
        return EndpointCheck(status_code=503, latency_ms=1.0)

    monkeypatch.setattr(routes, "check_endpoint", failed)
    with TestClient(app) as client:
        response = client.post(
            "/v1/admin/integrations/openai/verify",
            headers=_auth(admin),
            json={"base_url": "https://api.openai.com/v1"},
        )
        assert response.status_code == 502
        failed_event = next(
            event for event in events if event["eventType"] == "integration.verified"
        )
        assert failed_event["outcome"] == "failure"
        assert failed_event["metadata"]["statusCode"] == 503

        async def healthy(**_kwargs) -> EndpointCheck:
            return EndpointCheck(
                status_code=200,
                latency_ms=1.0,
                text='{"object": "list", "data": []}',
            )

        monkeypatch.setattr(routes, "check_endpoint", healthy)
        mode["event_failure"] = True
        rolled_back = client.post(
            "/v1/admin/integrations/openai/verify",
            headers=_auth(admin),
            json={"base_url": "https://api.openai.com/v1"},
        )

    assert rolled_back.status_code == 503
    assert verifications.get("openai") == previous


def test_config_rollback_restores_invalidated_verification(tmp_path: Path):
    app, admin, _, config, _, events, mode = _audited_app(tmp_path)
    verifications = IntegrationVerificationStore(Database(tmp_path / "inference.db"))
    previous = verifications.record(
        "lmstudio",
        base_url="http://localhost:1234/v1",
        health_method="GET",
        health_path="models",
    )
    before_config = config.load()
    mode["event_failure"] = True
    with TestClient(app) as client:
        response = client.put(
            "/v1/admin/config",
            headers=_auth(admin),
            json={"integration_endpoints": {"lmstudio": "http://localhost:5678/v1"}},
        )

    assert response.status_code == 503
    assert config.load() == before_config
    assert verifications.get("lmstudio") == previous
    assert events == []


def test_integration_credential_rollback_restores_verification(tmp_path: Path):
    app, admin, _, _, _, events, mode = _audited_app(tmp_path)
    verifications = IntegrationVerificationStore(Database(tmp_path / "inference.db"))
    previous = verifications.record(
        "openai",
        base_url="https://api.openai.com/v1",
        health_method="GET",
        health_path="models",
        credential_sent=True,
    )
    mode["event_failure"] = True
    with TestClient(app) as client:
        response = client.put(
            "/v1/admin/integrations/openai/credential",
            headers=_auth(admin),
            json={"api_key": "sk-rolled-back-with-verification"},
        )

    assert response.status_code == 503
    assert verifications.get("openai") == previous
    assert SecretVault(tmp_path / "inference.db").read("openai") is None
    assert events == []


def test_connection_verification_exception_is_audited(tmp_path: Path, monkeypatch):
    import inference.api.routes as routes
    from inference.contracts.exceptions import ProviderTimeoutError

    app, admin, _, _, _, events, _ = _audited_app(tmp_path)

    async def timed_out(**_kwargs):
        raise ProviderTimeoutError("provider health timed out")

    monkeypatch.setattr(routes, "check_endpoint", timed_out)
    with TestClient(app) as client:
        app.state.container.secret_store.set("connection-conn-one", "conn-secret")
        response = client.post(
            "/v1/admin/connections/conn-one/verify",
            headers=_auth(admin),
            json={"service_kind": "inference:openai"},
        )

    assert response.status_code == 504
    failed = next(
        event for event in events if event["eventType"] == "connection.verified"
    )
    assert failed["outcome"] == "failure"
    assert failed["metadata"]["errorCode"] == "provider_timeout"
    assert "conn-secret" not in json.dumps(events)


def test_workflow_step_execution_records_no_prompt_or_content(tmp_path: Path):
    app, admin, _, _, _, events, _ = _audited_app(tmp_path)
    prompt_secret = "a-private-prompt-that-must-not-be-audited"
    body = {
        "run_id": "run_audit",
        "workflow_id": "demo",
        "workflow_version": "1.0.0",
        "step_id": "step_render",
        "type_id": "template.render",
        "type_version": "1.0.0",
        "configuration": {"template": prompt_secret},
        "inputs": {"name": prompt_secret},
        "output_name": "rendered",
    }
    with TestClient(app) as client:
        response = client.post(
            "/v1/workflow/steps/execute",
            headers=_auth(admin),
            json=body,
        )
        _wait_for(
            lambda: any(
                event["eventType"] == "workflow.step.executed" for event in events
            )
        )

    assert response.status_code == 200
    assert response.json()["status"] == "succeeded"
    event = next(
        item for item in events if item["eventType"] == "workflow.step.executed"
    )
    assert event["category"] == "workflows"
    assert event["target"] == {"type": "run", "id": "run_audit"}
    assert event["metadata"]["stepId"] == "step_render"
    assert event["metadata"]["status"] == "succeeded"
    assert "configuration" not in event["metadata"]
    assert "inputs" not in event["metadata"]
    assert prompt_secret not in json.dumps(event)
