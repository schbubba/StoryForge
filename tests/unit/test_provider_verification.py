"""Endpoint verification before a provider may be enabled.

The Python service owns the test: it sends the health route the definition
declares, with the credentials the adapter would send, and records a 200. The
admin API refuses to enable a definition whose endpoint has not passed, and it
refuses to move a keyed definition unless a pass used that key. A later endpoint
change makes an older pass stop matching.
"""

from __future__ import annotations

import json
import logging
import socket
import threading
from collections.abc import Iterator
from contextlib import contextmanager
from datetime import UTC, datetime, timedelta
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import pytest

from inference.configuration.runtime import runtime_document, with_config_version
from inference.configuration.settings import (
    OpenAISettings,
    ServiceSettings,
)
from inference.contracts.exceptions import ConfigurationError
from inference.integrations import (
    KNOWN_ADAPTERS,
    load_catalog,
    load_text,
    shipped_catalog,
)
from inference.main import create_app
from inference.providers.registration import resolve_provider_configs
from inference.services.provider_discovery import ProviderDiscoveryService
from inference.services.provider_verification import (
    endpoint_state,
    health_body_problem,
    probe_timeouts,
    routes_for,
    same_origin,
    startup_verification_problem,
)
from inference.storage.config import (
    REDACTED_SECRET,
    RuntimeConfigStore,
    remove_runtime_secrets,
)
from inference.storage.database import Database
from inference.storage.keys import ApiKeyStore, ApiScope
from inference.storage.verification import IntegrationVerificationStore
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings


class _Handler(BaseHTTPRequestHandler):
    """Answer every GET with the status and body the test set on the server."""

    def do_GET(self) -> None:  # noqa: N802 - the base class names it
        server = self.server
        server.seen.append(self.path)  # type: ignore[attr-defined]
        server.auth.append(self.headers.get("Authorization"))  # type: ignore[attr-defined]
        server.keys.append(self.headers.get("x-api-key"))  # type: ignore[attr-defined]
        body = (
            server.body  # type: ignore[attr-defined]
            if server.body is not None  # type: ignore[attr-defined]
            else json.dumps({"object": "list", "data": []}).encode()
        )
        self.send_response(server.status)  # type: ignore[attr-defined]
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args: object) -> None:
        """Keep the test output clean."""


@contextmanager
def _stub_endpoint(
    status: int = 200,
    *,
    keys: list[str | None] | None = None,
    body: bytes | None = None,
) -> Iterator[tuple[str, list[str], list[str | None]]]:
    server = ThreadingHTTPServer(("127.0.0.1", 0), _Handler)
    server.status = status  # type: ignore[attr-defined]
    server.body = body  # type: ignore[attr-defined]
    server.seen = []  # type: ignore[attr-defined]
    server.auth = []  # type: ignore[attr-defined]
    server.keys = keys if keys is not None else []  # type: ignore[attr-defined]
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        yield (
            f"http://127.0.0.1:{server.server_address[1]}/v1",
            server.seen,  # type: ignore[attr-defined]
            server.auth,  # type: ignore[attr-defined]
        )
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=2.0)


def _free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
        probe.bind(("127.0.0.1", 0))
        return probe.getsockname()[1]


def _auth(token: str) -> dict[str, str]:
    return {"Authorization": f"Bearer {token}"}


def _client(
    tmp_path: Path, **overrides
) -> tuple[TestClient, str, RuntimeConfigStore, IntegrationVerificationStore]:
    database = Database(tmp_path / "inference.db")
    database.initialize()
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    verifications = IntegrationVerificationStore(database)
    _, token = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    settings = make_settings(
        database_path=str(tmp_path / "inference.db"),
        auth_enabled=True,
        **overrides,
    )
    config.save(
        with_config_version(remove_runtime_secrets(runtime_document(settings)))
    )
    app = create_app(
        settings,
        config_store=config,
        api_keys=keys,
        verifications=verifications,
    )
    return TestClient(app), token, config, verifications


def test_same_origin_compares_scheme_host_and_port():
    assert same_origin(
        "https://api.example.com/v1", "https://API.example.com:443/models"
    )
    assert not same_origin("https://api.example.com/v1", "http://api.example.com/v1")
    assert not same_origin(
        "http://127.0.0.1:1234/v1", "http://127.0.0.1:5678/v1"
    )
    assert not same_origin("http://127.0.0.1:bad/v1", "http://127.0.0.1/v1")


def test_a_200_on_the_declared_health_route_is_recorded(tmp_path):
    client, token, _, verifications = _client(tmp_path)
    with _stub_endpoint(200) as (base_url, seen, _):
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 200
    body = response.json()
    assert body["definition_id"] == "lmstudio"
    assert body["base_url"] == base_url
    assert body["health_method"] == "GET"
    assert body["health_path"] == "models"
    assert body["status_code"] == 200
    # The LM Studio definition lists models on the health route.
    assert seen == ["/v1/models"]
    record = verifications.get("lmstudio")
    assert record is not None and record.base_url == base_url


def test_verification_logs_the_acting_key_and_endpoint(tmp_path, caplog):
    client, token, _, _ = _client(tmp_path)
    caplog.set_level(logging.INFO, logger="inference.api.routes")

    with _stub_endpoint(200) as (base_url, _, _):
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 200
    record = next(
        item
        for item in caplog.records
        if item.getMessage() == "Integration endpoint verified"
    )
    assert record.actor_name == "admin"
    assert record.actor_key_id
    assert record.base_url == base_url


def test_an_anthropic_test_sends_its_key_header(tmp_path, monkeypatch):
    """The test sends the headers the adapter sends, not a bearer token."""
    client, token, config, verifications = _client(tmp_path)
    keys: list[str | None] = []
    with _stub_endpoint(200, keys=keys) as (base_url, seen, _):
        root = base_url.removesuffix("/v1")
        document = config.load()
        document["integration_endpoints"] = {"anthropic": root}
        config.save(with_config_version(document))
        monkeypatch.setenv(
            "INFERENCE_INTEGRATIONS_ANTHROPIC__API_KEY", "sk-ant-test"
        )
        with client:
            response = client.post(
                "/v1/admin/integrations/anthropic/verify",
                headers=_auth(token),
            )

    assert response.status_code == 200
    assert seen == ["/v1/models"]
    assert keys == ["sk-ant-test"]
    record = verifications.get("anthropic")
    assert record is not None and record.base_url == root


def test_an_anthropic_key_is_not_sent_to_another_host(tmp_path, monkeypatch):
    """A candidate on another host must not receive the stored key."""
    client, token, _, verifications = _client(tmp_path)
    keys: list[str | None] = []
    with _stub_endpoint(200, keys=keys) as (base_url, _, _):
        root = base_url.removesuffix("/v1")
        monkeypatch.setenv(
            "INFERENCE_INTEGRATIONS_ANTHROPIC__API_KEY", "sk-ant-test"
        )
        with client:
            response = client.post(
                "/v1/admin/integrations/anthropic/verify",
                headers=_auth(token),
                json={"base_url": root},
            )

    assert response.status_code == 200
    # The configured endpoint is api.anthropic.com, so this host gets no key.
    assert keys == [None]
    assert verifications.get("anthropic") is not None


def test_a_changed_health_route_makes_an_older_pass_stale(tmp_path):
    database = Database(tmp_path / "inference.db")
    database.initialize()
    verifications = IntegrationVerificationStore(database)
    verifications.record(
        "probe",
        base_url="http://127.0.0.1:1234/v1",
        health_method="GET",
        health_path="models",
    )
    settings = make_settings(
        integration_endpoints={"probe": "http://127.0.0.1:1234/v1"}
    )
    document = """
    schemaVersion: 2
    kind: inference
    id: probe
    name: Probe
    description: A provider whose health route moved.
    version: \"1.0\"
    adapter: openai-compatible
    protocol: sse
    endpoint: {default: \"https://probe.test/v1\"}
    auth: {schemes: [none]}
    capabilities:
      - {id: chat, method: POST, path: chat/completions}
      - {id: list_models, method: GET, path: models}
      - {id: health, method: GET, path: status}
    """
    loaded = load_text(document, source="probe.yaml", adapters=KNOWN_ADAPTERS)

    state = endpoint_state(loaded, settings, verifications)

    assert state.verification is None
    assert state.stale is True


def test_a_pass_survives_a_restart_of_the_store(tmp_path):
    client, token, _, _ = _client(tmp_path)
    with _stub_endpoint(200) as (base_url, _, _):
        with client:
            client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    reopened = IntegrationVerificationStore(Database(tmp_path / "inference.db"))
    record = reopened.get("lmstudio")
    assert record is not None and record.base_url == base_url


def test_a_non_200_answer_is_not_a_pass(tmp_path):
    client, token, _, verifications = _client(tmp_path)
    with _stub_endpoint(500) as (base_url, _, _):
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 502
    assert response.json()["error"]["code"] == "provider_error"
    assert verifications.get("lmstudio") is None


def test_a_rejected_key_keeps_its_authentication_mapping(tmp_path):
    client, token, _, verifications = _client(tmp_path)
    with _stub_endpoint(401) as (base_url, _, _):
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 502
    assert response.json()["error"]["code"] == "provider_authentication_failed"
    assert verifications.get("lmstudio") is None


def test_a_loading_engine_is_not_a_pass(tmp_path):
    """A 503 is a real answer, but it does not prove the endpoint is ready."""
    client, token, _, verifications = _client(tmp_path)
    with _stub_endpoint(503) as (base_url, _, _):
        with client:
            response = client.post(
                "/v1/admin/integrations/llamacpp/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 502
    assert verifications.get("llamacpp") is None


def test_an_unreachable_endpoint_is_a_provider_error(tmp_path):
    client, token, _, verifications = _client(tmp_path)
    with client:
        response = client.post(
            "/v1/admin/integrations/lmstudio/verify",
            headers=_auth(token),
            json={"base_url": f"http://127.0.0.1:{_free_port()}/v1"},
        )

    assert response.status_code == 503
    assert response.json()["error"]["code"] == "provider_unavailable"
    assert verifications.get("lmstudio") is None


def test_an_unknown_or_unsaveable_endpoint_is_refused(tmp_path):
    client, token, _, _ = _client(tmp_path)
    with client:
        unknown = client.post(
            "/v1/admin/integrations/not-a-provider/verify", headers=_auth(token)
        )
        bad_url = client.post(
            "/v1/admin/integrations/lmstudio/verify",
            headers=_auth(token),
            json={"base_url": "ftp://127.0.0.1/models"},
        )

    assert unknown.status_code == 404
    assert bad_url.status_code == 400
    assert bad_url.json()["error"]["code"] == "invalid_request"


def test_the_stored_key_reaches_the_configured_origin(tmp_path, monkeypatch):
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY", "super-secret")
    with _stub_endpoint(200) as (base_url, _, auth):
        client, token, _, _ = _client(
            tmp_path, integration_endpoints={"lmstudio": base_url}
        )
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
            )

    assert response.status_code == 200
    assert auth == ["Bearer super-secret"]


def test_a_candidate_on_another_port_receives_no_stored_key(tmp_path, monkeypatch):
    """A different port is a different origin, so the configured key stays home."""
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY", "super-secret")
    client, token, _, _ = _client(
        tmp_path,
        integration_endpoints={"lmstudio": f"http://127.0.0.1:{_free_port()}/v1"},
    )
    with _stub_endpoint(200) as (base_url, _, auth):
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 200
    assert auth == [None]


def test_a_keyed_provider_cannot_move_after_a_keyless_verification(
    tmp_path, monkeypatch, caplog
):
    """The save-then-verify path must not move a key to the tested candidate."""
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY", "super-secret")
    client, token, config, _ = _client(tmp_path)
    with _stub_endpoint(200) as (base_url, _, auth):
        with client:
            tested = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )
            moved = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"integration_endpoints": {"lmstudio": base_url}},
            )

    assert tested.status_code == 200
    assert auth == [None]
    assert moved.status_code == 400
    assert moved.json()["error"]["code"] == "invalid_request"
    assert "used its credential" in caplog.text
    assert (
        config.load().get("integration_endpoints", {}).get("lmstudio") is None
    )


def test_moving_and_rotating_an_environment_key_needs_an_environment_change(
    tmp_path,
):
    """The supported move: unset the environment key, restart, move, then rotate."""
    with _stub_endpoint(200) as (target, _, auth):
        client, token, config, verifications = _client(
            tmp_path,
            openai=OpenAISettings(
                _env_file=None,
                base_url="http://127.0.0.1:1234/v1",
                api_key="old-key",
            ),
        )
        with client:
            refused = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"base_url": target}},
            )
            cleared = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"api_key": None}},
            )
            still_refused = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"base_url": target}},
            )
            rejected = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"api_key": "new-key"}},
            )

        assert refused.status_code == 400
        assert cleared.status_code == 200
        assert still_refused.status_code == 400
        assert rejected.status_code == 400
        assert rejected.json()["error"]["details"]["setting"] == "openai.api_key"
        stored = config.load()
        assert "api_key" not in stored.get("openai", {})
        assert "old-key" not in json.dumps(stored)

        keys = ApiKeyStore(Database(tmp_path / "inference.db"))
        unkeyed = make_settings(
            database_path=str(tmp_path / "inference.db"),
            auth_enabled=True,
            openai=OpenAISettings(
                _env_file=None, base_url="http://127.0.0.1:1234/v1"
            ),
        )
        with TestClient(
            create_app(
                unkeyed,
                config_store=config,
                api_keys=keys,
                verifications=verifications,
            )
        ) as moved_client:
            moved = moved_client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"base_url": target}},
            )

        assert moved.status_code == 200
        assert config.load()["openai"]["base_url"] == target

        rotated = make_settings(
            database_path=str(tmp_path / "inference.db"),
            auth_enabled=True,
            openai=OpenAISettings(
                _env_file=None,
                base_url="http://127.0.0.1:1234/v1",
                api_key="new-key",
            ),
        )
        with TestClient(
            create_app(
                rotated,
                config_store=config,
                api_keys=keys,
                verifications=verifications,
            )
        ) as rotated_client:
            tested = rotated_client.post(
                "/v1/admin/integrations/openai/verify", headers=_auth(token)
            )
            enabled = rotated_client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"enabled": True}},
            )

    assert tested.status_code == 200
    assert enabled.status_code == 200
    assert auth == ["Bearer new-key"]


def test_enabling_a_keyed_provider_needs_a_credential_bearing_pass(tmp_path, caplog):
    """A pass that never sent the key cannot turn a keyed provider on."""
    with _stub_endpoint(200) as (target, _, auth):
        client, token, _, verifications = _client(
            tmp_path,
            openai=OpenAISettings(
                _env_file=None,
                base_url=target,
                api_key="secret",
            ),
        )
        verifications.record(
            "openai",
            base_url=target,
            health_method="GET",
            health_path="models",
            credential_sent=False,
        )
        with client:
            refused = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"enabled": True}},
            )
            tested = client.post(
                "/v1/admin/integrations/openai/verify", headers=_auth(token)
            )
            enabled = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"enabled": True}},
            )

    assert refused.status_code == 400
    assert "used its credential" in caplog.text
    assert tested.status_code == 200
    assert enabled.status_code == 200
    assert auth == ["Bearer secret"]


def test_a_candidate_on_another_host_receives_no_stored_key(tmp_path, monkeypatch):
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY", "super-secret")
    client, token, _, _ = _client(
        tmp_path, integration_endpoints={"lmstudio": "http://127.0.0.2:1234/v1"}
    )
    with _stub_endpoint(200) as (base_url, _, auth):
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 200
    assert auth == [None]


def test_enablement_needs_a_pass_on_the_configured_endpoint(tmp_path):
    client, token, config, _ = _client(tmp_path)
    with _stub_endpoint(200) as (base_url, _, _):
        with client:
            refused = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"providers": {"lmstudio": True}},
            )
            assert refused.status_code == 400
            assert refused.json()["error"]["code"] == "invalid_request"

            tested = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )
            assert tested.status_code == 200

            saved = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"integration_endpoints": {"lmstudio": base_url}},
            )
            assert saved.status_code == 200

            enabled = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"providers": {"lmstudio": True}},
            )

    assert enabled.status_code == 200
    stored = config.load()
    assert stored["providers"] == {"lmstudio": True}
    assert stored["integration_endpoints"]["lmstudio"] == base_url


def test_a_legacy_group_enable_is_gated_and_an_endpoint_move_after_it_is_refused(
    tmp_path,
):
    with _stub_endpoint(200) as (base_url, _, _):
        client, token, config, _ = _client(
            tmp_path, openai=OpenAISettings(_env_file=None, base_url=base_url)
        )
        with client:
            refused = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"enabled": True}},
            )
            assert refused.status_code == 400

            tested = client.post(
                "/v1/admin/integrations/openai/verify", headers=_auth(token)
            )
            assert tested.status_code == 200

            enabled = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"enabled": True}},
            )
            assert enabled.status_code == 200

            moved = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"base_url": "http://127.0.0.1:4321/v1"}},
            )

    assert moved.status_code == 400
    assert config.load()["openai"]["base_url"] == base_url


def test_the_config_view_reports_the_endpoint_and_its_pass(tmp_path):
    client, token, _, _ = _client(tmp_path)
    with _stub_endpoint(200) as (base_url, _, _):
        with client:
            client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )
            client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"integration_endpoints": {"lmstudio": base_url}},
            )
            response = client.get("/v1/admin/config", headers=_auth(token))

    entry = next(
        item
        for item in response.json()["integrations"]
        if item["definition_id"] == "lmstudio"
    )
    assert entry["base_url"] == base_url
    assert entry["endpoint_configurable"] is True
    assert entry["health_route"] == "GET models"
    assert entry["verified"] is True
    assert entry["verified_at"] is not None


def test_the_config_view_follows_a_saved_enable_and_environment_key(
    tmp_path, monkeypatch
):
    monkeypatch.setenv("INFERENCE_OPENAI_API_KEY", "sk-test")
    client, token, _, _ = _client(tmp_path)
    with _stub_endpoint(200) as (base_url, _, _):
        with client:
            client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )
            client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"integration_endpoints": {"lmstudio": base_url}},
            )
            enabled = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"providers": {"lmstudio": True}},
            )
            rejected = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"openai": {"api_key": "sk-test-other"}},
            )
            response = client.get("/v1/admin/config", headers=_auth(token))

    assert enabled.status_code == 200
    assert rejected.status_code == 400
    assert "sk-test" not in response.text
    entries = {
        item["definition_id"]: item for item in response.json()["integrations"]
    }
    assert entries["lmstudio"]["enabled"] is True
    assert entries["openai"]["api_key_set"] is True
    assert response.json()["config"]["openai"]["api_key"] == REDACTED_SECRET


def test_a_group_less_definition_resolves_its_timeout_reference():
    document = """
    schemaVersion: 2
    kind: inference
    id: probe
    name: Probe
    description: A provider whose timeout is a reference.
    version: '1.0'
    adapter: openai-compatible
    protocol: sse
    endpoint: {default: 'https://probe.test/v1'}
    auth: {schemes: [none]}
    config:
      - {name: health_timeout_seconds, default: '${settings.openai.health_timeout_seconds}'}
      - {name: connect_timeout_seconds, default: '${settings.openai.connect_timeout_seconds}'}
      - {name: verify_tls, default: '${settings.openai.verify_tls}'}
    capabilities:
      - {id: chat, method: POST, path: chat/completions}
      - {id: list_models, method: GET, path: models}
      - {id: health, method: GET, path: status}
    """
    loaded = load_text(document, source="probe.yaml", adapters=KNOWN_ADAPTERS)
    settings = make_settings(
        openai=OpenAISettings(
            _env_file=None,
            health_timeout_seconds=12.5,
            connect_timeout_seconds=7.5,
            verify_tls=False,
        )
    )

    timeouts = probe_timeouts(loaded, settings, {})

    assert timeouts == {
        "health_timeout": 12.5,
        "connect_timeout": 7.5,
        "verify_tls": False,
    }


def test_changing_the_endpoint_of_an_enabled_provider_is_refused(tmp_path):
    client, token, _, verifications = _client(tmp_path)
    with _stub_endpoint(200) as (base_url, _, _):
        with client:
            client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )
            client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"integration_endpoints": {"lmstudio": base_url}},
            )
            client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"providers": {"lmstudio": True}},
            )
            moved = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={
                    "integration_endpoints": {"lmstudio": "http://127.0.0.1:4321/v1"}
                },
            )

    assert moved.status_code == 400
    assert moved.json()["error"]["code"] == "invalid_request"
    # The refused request must not erase the pass it could not replace.
    record = verifications.get("lmstudio")
    assert record is not None and record.base_url == base_url


def test_a_disabled_provider_can_move_and_keeps_no_stale_pass(tmp_path):
    client, token, config, verifications = _client(tmp_path)
    with _stub_endpoint(200) as (base_url, _, _):
        with client:
            client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )
            client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"integration_endpoints": {"lmstudio": base_url}},
            )
            moved = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={
                    "integration_endpoints": {"lmstudio": "http://127.0.0.1:4321/v1"}
                },
            )

    assert moved.status_code == 200
    assert (
        config.load()["integration_endpoints"]["lmstudio"] == "http://127.0.0.1:4321/v1"
    )
    assert verifications.get("lmstudio") is None


def test_the_configured_endpoint_reaches_registration(tmp_path):
    settings = make_settings(
        providers={"lmstudio": True},
        integration_endpoints={"lmstudio": "http://127.0.0.1:9999/v1"},
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    configs = resolve_provider_configs(settings, catalog, environ={})
    config = next(item for item in configs if item.definition_id == "lmstudio")

    assert config.base_url == "http://127.0.0.1:9999/v1"


def test_an_endpoint_entry_must_name_a_definition(tmp_path):
    settings = make_settings(
        integration_endpoints={"not-a-provider": "http://127.0.0.1:1/v1"}
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(settings, catalog, environ={})

    assert caught.value.details["setting"] == "integration_endpoints.not-a-provider"


def test_a_bad_endpoint_is_refused_when_the_document_is_validated(tmp_path):
    with pytest.raises(Exception) as caught:
        ServiceSettings(
            _env_file=None,
            integration_endpoints={"lmstudio": "ftp://127.0.0.1/v1"},
        )

    assert "http" in str(caught.value)


def test_a_200_with_a_non_json_body_is_not_a_pass(tmp_path):
    client, token, _, verifications = _client(tmp_path)
    with _stub_endpoint(200, body=b"<html>ok</html>") as (base_url, _, _):
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 502
    assert response.json()["error"]["code"] == "provider_protocol_error"
    assert verifications.get("lmstudio") is None


def test_a_model_list_without_a_data_array_is_not_a_pass(tmp_path):
    client, token, _, verifications = _client(tmp_path)
    body = json.dumps({"object": "list"}).encode()
    with _stub_endpoint(200, body=body) as (base_url, _, _):
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 502
    assert response.json()["error"]["code"] == "provider_protocol_error"
    assert verifications.get("lmstudio") is None


def test_a_model_list_entry_that_is_not_an_object_is_not_a_pass(tmp_path):
    client, token, _, verifications = _client(tmp_path)
    body = json.dumps({"data": ["not-an-object"]}).encode()
    with _stub_endpoint(200, body=body) as (base_url, _, _):
        with client:
            response = client.post(
                "/v1/admin/integrations/lmstudio/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )

    assert response.status_code == 502
    assert verifications.get("lmstudio") is None


def test_a_dedicated_health_route_requires_status_ok(tmp_path):
    client, token, _, verifications = _client(tmp_path)
    with _stub_endpoint(200, body=json.dumps({"status": "ok"}).encode()) as (
        base_url,
        _,
        _,
    ):
        with client:
            passed = client.post(
                "/v1/admin/integrations/llamacpp/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )
    assert passed.status_code == 200
    assert verifications.get("llamacpp") is not None

    with _stub_endpoint(200, body=json.dumps({"status": "loading"}).encode()) as (
        base_url,
        _,
        _,
    ):
        with client:
            refused = client.post(
                "/v1/admin/integrations/llamacpp/verify",
                headers=_auth(token),
                json={"base_url": base_url},
            )
    assert refused.status_code == 502
    assert refused.json()["error"]["code"] == "provider_protocol_error"


def test_health_body_problem_explains_each_bad_shape():
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    lmstudio = catalog.get("inference", "lmstudio")
    llamacpp = catalog.get("inference", "llamacpp")

    assert (
        health_body_problem(
            lmstudio.definition,
            text="",
            routes=routes_for(lmstudio.definition),
        )
        == "the response body is empty"
    )
    assert (
        health_body_problem(
            lmstudio.definition,
            text="not-json",
            routes=routes_for(lmstudio.definition),
        )
        == "the response body is not valid JSON"
    )
    assert (
        health_body_problem(
            lmstudio.definition,
            text="[]",
            routes=routes_for(lmstudio.definition),
        )
        == "the response body is not a JSON object"
    )
    assert (
        health_body_problem(
            llamacpp.definition,
            text=json.dumps({"status": "ok"}),
            routes=routes_for(llamacpp.definition),
        )
        is None
    )


def test_an_expired_pass_is_stale_and_cannot_enable(tmp_path):
    client, token, config, verifications = _client(tmp_path)
    with _stub_endpoint(200) as (base_url, _, _):
        old = datetime.now(UTC) - timedelta(hours=25)
        verifications.record(
            "lmstudio",
            base_url=base_url,
            health_method="GET",
            health_path="models",
            verified_at=old,
        )
        config.save(
            with_config_version(
                {**config.load(), "integration_endpoints": {"lmstudio": base_url}}
            )
        )
        with client:
            refused = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"providers": {"lmstudio": True}},
            )
            view = client.get("/v1/admin/config", headers=_auth(token))
            saved = client.put(
                "/v1/admin/config",
                headers=_auth(token),
                json={"integration_endpoints": {"lmstudio": base_url}},
            )

    assert refused.status_code == 400
    assert refused.json()["error"]["code"] == "invalid_request"
    entry = next(
        item for item in view.json()["integrations"] if item["definition_id"] == "lmstudio"
    )
    assert entry["verified"] is False
    assert saved.status_code == 200
    assert verifications.get("lmstudio") is None


def test_startup_gate_skips_enabled_provider_without_a_fresh_matching_pass(tmp_path):
    database = Database(tmp_path / "inference.db")
    database.initialize()
    verifications = IntegrationVerificationStore(database)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    settings = make_settings(providers={"lmstudio": True})
    base_url = "http://127.0.0.1:1234/v1"

    def build():
        return ProviderDiscoveryService(
            settings, verifications=verifications
        ).build(catalog, environ={})

    assert build() == []

    verifications.record(
        "lmstudio",
        base_url=base_url,
        health_method="GET",
        health_path="models",
    )
    assert [provider.provider_id for provider in build()] == ["lmstudio"]

    verifications.record(
        "lmstudio",
        base_url=base_url,
        health_method="GET",
        health_path="models",
        verified_at=datetime.now(UTC) - timedelta(hours=25),
    )
    assert build() == []

    verifications.record(
        "lmstudio",
        base_url=base_url,
        health_method="GET",
        health_path="health",
    )
    assert build() == []


def test_startup_gate_requires_a_credential_bearing_pass_for_keyed_provider(tmp_path):
    database = Database(tmp_path / "inference.db")
    database.initialize()
    verifications = IntegrationVerificationStore(database)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    settings = make_settings(
        providers={"lmstudio": True},
        integration_endpoints={"lmstudio": "http://127.0.0.1:1234/v1"},
    )
    environ = {"INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY": "super-secret"}

    def build():
        return ProviderDiscoveryService(
            settings, verifications=verifications
        ).build(catalog, environ=environ)

    verifications.record(
        "lmstudio",
        base_url="http://127.0.0.1:1234/v1",
        health_method="GET",
        health_path="models",
        credential_sent=False,
    )
    assert build() == []

    verifications.record(
        "lmstudio",
        base_url="http://127.0.0.1:1234/v1",
        health_method="GET",
        health_path="models",
        credential_sent=True,
    )
    assert [provider.provider_id for provider in build()] == ["lmstudio"]


def test_startup_verification_problem_reports_route_changes(tmp_path):
    database = Database(tmp_path / "inference.db")
    database.initialize()
    verifications = IntegrationVerificationStore(database)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    loaded = catalog.get("inference", "lmstudio")
    settings = make_settings(
        integration_endpoints={"lmstudio": "http://127.0.0.1:1234/v1"}
    )
    verifications.record(
        "lmstudio",
        base_url="http://127.0.0.1:1234/v1",
        health_method="GET",
        health_path="old-models",
    )

    problem = startup_verification_problem(loaded, settings, verifications, {})

    assert problem is not None and "health route" in problem


def test_app_startup_skips_enabled_provider_with_an_expired_pass(tmp_path):
    client, token, _, verifications = _client(
        tmp_path,
        providers={"lmstudio": True},
        integration_endpoints={"lmstudio": "http://127.0.0.1:1234/v1"},
    )
    verifications.record(
        "lmstudio",
        base_url="http://127.0.0.1:1234/v1",
        health_method="GET",
        health_path="models",
        verified_at=datetime.now(UTC) - timedelta(hours=25),
    )

    with client:
        providers = client.get("/v1/providers", headers=_auth(token))
        config = client.get("/v1/admin/config", headers=_auth(token))

    assert config.status_code == 200
    assert providers.status_code == 200
    assert [
        entry["provider_id"] for entry in providers.json()["providers"]
    ] == []


def test_startup_gate_does_not_hide_an_unknown_adapter(tmp_path):
    database = Database(tmp_path / "inference.db")
    database.initialize()
    verifications = IntegrationVerificationStore(database)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    settings = make_settings(providers={"lmstudio": True})

    with pytest.raises(ConfigurationError, match="no registered factory"):
        ProviderDiscoveryService(
            settings, adapter_factories={}, verifications=verifications
        ).build(catalog, environ={})
