"""Write-only runtime credential API, live rotation and host-facing behavior."""

from __future__ import annotations

import json
import logging
import threading
from collections.abc import Iterator
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import pytest

from inference.configuration.runtime import runtime_document, with_config_version
from inference.contracts.exceptions import MediaEngineNotFoundError
from inference.contracts.media import MediaRequest
from inference.main import create_app
from inference.media import (
    MediaEngineCatalog,
    media_catalog_and_availability,
    media_engine_availability,
)
from inference.media.credentials import media_credential_status
from inference.media.facts import shipped_media_catalog
from inference.storage.config import RuntimeConfigStore, remove_runtime_secrets
from inference.storage.credentials import CredentialResolver
from inference.storage.database import Database
from inference.storage.keys import ApiKeyStore, ApiScope
from inference.storage.vault import SecretVault
from inference.storage.verification import IntegrationVerificationStore
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings

_ENV_KEYS = (
    "OPENAI_API_KEY",
    "DEEPGRAM_API_KEY",
    "INFERENCE_INTEGRATIONS_OPENAI__API_KEY",
    "INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY",
    "INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN",
    "INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY",
    "INFERENCE_INTEGRATIONS_TOGETHER_IMAGES__API_KEY",
)


@pytest.fixture(autouse=True)
def _clear_credentials(monkeypatch: pytest.MonkeyPatch) -> None:
    for key in _ENV_KEYS:
        monkeypatch.delenv(key, raising=False)


def _database(tmp_path: Path) -> Database:
    database = Database(tmp_path / "inference.db")
    database.initialize()
    return database


def _auth(token: str) -> dict[str, str]:
    return {"Authorization": f"Bearer {token}"}


def _app(
    tmp_path: Path,
    *,
    providers: dict[str, bool] | None = None,
    endpoints: dict[str, str] | None = None,
):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, admin = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    _, reader = keys.create(name="reader", scopes=(ApiScope.READ,))
    settings = make_settings(
        database_path=str(tmp_path / "inference.db"),
        auth_enabled=True,
        providers=providers or {},
        integration_endpoints=endpoints or {},
    )
    document = runtime_document(settings)
    if endpoints:
        document["integration_endpoints"] = endpoints
    config.save(with_config_version(remove_runtime_secrets(document)))
    vault = SecretVault(tmp_path / "inference.db")
    verifications = IntegrationVerificationStore(database)
    app = create_app(
        settings,
        config_store=config,
        api_keys=keys,
        verifications=verifications,
        secret_store=vault,
    )
    return app, admin, reader, vault, tmp_path / "inference.db"


def test_credential_api_requires_admin_scope_and_valid_input(tmp_path: Path):
    app, admin, reader, vault, _ = _app(tmp_path)
    with TestClient(app) as client:
        anonymous = client.put(
            "/v1/admin/integrations/openai/credential",
            json={"api_key": "sk-anonymous"},
        )
        assert anonymous.status_code == 401

        read_only = client.put(
            "/v1/admin/integrations/openai/credential",
            headers=_auth(reader),
            json={"api_key": "sk-reader"},
        )
        assert read_only.status_code == 403
        assert vault.read("openai") is None

        invalid_bodies = [
            {"api_key": "sk-case", "extra": True},
            {"api_key": "   "},
            {},
            {"api_key": 42},
        ]
        for body in invalid_bodies:
            response = client.put(
                "/v1/admin/integrations/openai/credential",
                headers=_auth(admin),
                json=body,
            )
            assert response.status_code == 422
            assert "sk-case" not in response.text
        assert vault.read("openai") is None

        invalid_ids = [
            ("bad_id", 400),
            ("missing", 404),
            ("fake-image", 400),
        ]
        for integration_id, status in invalid_ids:
            response = client.put(
                f"/v1/admin/integrations/{integration_id}/credential",
                headers=_auth(admin),
                json={"api_key": "sk-invalid-id"},
            )
            assert response.status_code == status

        accepted = client.put(
            "/v1/admin/integrations/openai/credential",
            headers=_auth(admin),
            json={"api_key": "sk-accepted"},
        )
        assert accepted.status_code == 200
        assert vault.read("openai") == "sk-accepted"


def test_credential_api_is_write_only_redacted_and_audited(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
):
    app, admin, _, vault, database_path = _app(tmp_path)
    secret = "sk-never-returned-or-logged"
    with caplog.at_level(logging.INFO, logger="inference.api.routes"):
        with TestClient(app) as client:
            updated = client.put(
                "/v1/admin/integrations/openai/credential",
                headers=_auth(admin),
                json={"api_key": secret},
            )
            body = client.get("/v1/admin/config", headers=_auth(admin)).json()
            removed = client.put(
                "/v1/admin/integrations/openai/credential",
                headers=_auth(admin),
                json={"api_key": None},
            )

    assert updated.status_code == 200
    assert secret not in updated.text
    assert updated.json() == {
        "api_key_set": True,
        "api_key_source": "managed",
        "restart_required": False,
        "warning": None,
    }
    assert secret not in json.dumps(body)
    assert secret not in removed.text
    assert removed.json()["api_key_set"] is False
    assert vault.read("openai") is None
    assert secret.encode() not in Path(database_path).read_bytes()
    assert secret.encode() not in (tmp_path / "secrets" / "vault.json").read_bytes()
    assert secret not in caplog.text
    assert all(secret not in repr(record.__dict__) for record in caplog.records)
    audit = [
        record
        for record in caplog.records
        if record.getMessage() == "Integration credential updated through the admin API"
    ]
    assert len(audit) == 2
    assert audit[0].integration_id == "openai"
    assert audit[0].credential_action == "set"
    assert audit[0].api_key_source == "managed"
    assert audit[1].credential_action == "removed"
    assert audit[1].api_key_source == "unset"


def test_runtime_credential_api_fails_closed_on_an_unreadable_vault(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
):
    env_secret = "env-must-not-be-used"
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_OPENAI__API_KEY", env_secret)
    app, admin, _, vault, _ = _app(tmp_path)
    vault.set("openai", "managed-before-corrupt")
    (tmp_path / "secrets" / "vault.json").write_text("{corrupt", encoding="utf-8")

    with TestClient(app) as client:
        read = client.get("/v1/admin/config", headers=_auth(admin))
        write = client.put(
            "/v1/admin/integrations/openai/credential",
            headers=_auth(admin),
            json={"api_key": "managed-new-secret"},
        )

    for response in (read, write):
        assert response.status_code == 500
        assert env_secret not in response.text
        assert "managed-before-corrupt" not in response.text
        assert "managed-new-secret" not in response.text
        assert response.json()["error"]["code"] == "secret_vault_error"
        assert "api_key_set" not in response.text


def test_managed_key_warns_and_removal_exposes_environment_fallback(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
):
    env_secret = "env-fallback-secret"
    managed_secret = "managed-priority-secret"
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_OPENAI__API_KEY", env_secret)
    app, admin, _, vault, _ = _app(tmp_path)

    with TestClient(app) as client:
        initial = client.get("/v1/admin/config", headers=_auth(admin))
        openai = {
            entry["definition_id"]: entry
            for entry in initial.json()["integrations"]
        }["openai"]
        assert openai["api_key_set"] is True
        assert openai["api_key_source"] == "environment"
        assert openai["restart_required"] is False
        assert openai["warning"] is None
        assert env_secret not in initial.text

        set_response = client.put(
            "/v1/admin/integrations/openai/credential",
            headers=_auth(admin),
            json={"api_key": managed_secret},
        )
        assert set_response.status_code == 200
        assert managed_secret not in set_response.text
        assert env_secret not in set_response.text
        assert set_response.json()["api_key_set"] is True
        assert set_response.json()["api_key_source"] == "managed"
        assert set_response.json()["restart_required"] is False
        assert "managed credential" in set_response.json()["warning"]
        assert "environment credential is ignored" in set_response.json()["warning"]

        managed_config = client.get("/v1/admin/config", headers=_auth(admin))
        openai = {
            entry["definition_id"]: entry
            for entry in managed_config.json()["integrations"]
        }["openai"]
        assert openai["api_key_set"] is True
        assert openai["api_key_source"] == "managed"
        assert openai["restart_required"] is False
        assert openai["warning"] == set_response.json()["warning"]
        assert managed_secret not in managed_config.text
        assert env_secret not in managed_config.text

        removed = client.put(
            "/v1/admin/integrations/openai/credential",
            headers=_auth(admin),
            json={"api_key": None},
        )
        assert removed.status_code == 200
        assert removed.json()["api_key_set"] is True
        assert removed.json()["api_key_source"] == "environment"
        assert removed.json()["restart_required"] is False
        assert "environment credential is now in use" in removed.json()["warning"]
        assert managed_secret not in removed.text
        assert env_secret not in removed.text

        fallback_config = client.get("/v1/admin/config", headers=_auth(admin))
        openai = {
            entry["definition_id"]: entry
            for entry in fallback_config.json()["integrations"]
        }["openai"]
        assert openai["api_key_set"] is True
        assert openai["api_key_source"] == "environment"
        assert openai["restart_required"] is False
        assert env_secret not in fallback_config.text

        # A change made by another process is not loaded in memory.
        external = SecretVault(tmp_path / "inference.db")
        external.set("openai", "external-process-secret")
        external_config = client.get("/v1/admin/config", headers=_auth(admin))
        openai = {
            entry["definition_id"]: entry
            for entry in external_config.json()["integrations"]
        }["openai"]
        assert openai["restart_required"] is True
        assert "external-process-secret" not in external_config.text
    assert vault.read("openai") is None


def test_media_credential_api_reports_managed_and_environment_sources(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
):
    env_secret = "env-deepgram-secret"
    managed_secret = "managed-deepgram-secret"
    monkeypatch.setenv(
        "INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", env_secret
    )
    app, admin, _, vault, _ = _app(tmp_path)

    with TestClient(app) as client:
        updated = client.put(
            "/v1/admin/integrations/deepgram-aura-2/credential",
            headers=_auth(admin),
            json={"api_key": managed_secret},
        )
        assert updated.status_code == 200
        assert updated.json()["api_key_source"] == "managed"
        assert updated.json()["restart_required"] is False
        assert "environment credential is ignored" in updated.json()["warning"]
        assert managed_secret not in updated.text
        assert env_secret not in updated.text

        config_body = client.get("/v1/admin/config", headers=_auth(admin))
        media = {
            entry["definition_id"]: entry
            for entry in config_body.json()["media_integrations"]
        }
        assert media["deepgram-aura-2"]["api_key_set"] is True
        assert media["deepgram-aura-2"]["api_key_source"] == "managed"
        assert media["deepgram-aura-2"]["restart_required"] is False
        assert (
            media["deepgram-aura-2"]["warning"]
            == updated.json()["warning"]
        )
        assert managed_secret not in config_body.text
        assert env_secret not in config_body.text

        removed = client.put(
            "/v1/admin/integrations/deepgram-aura-2/credential",
            headers=_auth(admin),
            json={"api_key": None},
        )
        assert removed.status_code == 200
        assert removed.json()["api_key_set"] is True
        assert removed.json()["api_key_source"] == "environment"
        assert removed.json()["restart_required"] is False
        assert "environment credential is now in use" in removed.json()["warning"]
        assert managed_secret not in removed.text
        assert env_secret not in removed.text

        before_images = {
            row.engine_id: row
            for row in app.state.container.media.availability()
        }
        assert before_images["openai-images"].available is False
        images = client.put(
            "/v1/admin/integrations/openai-images/credential",
            headers=_auth(admin),
            json={"api_key": "managed-image-secret"},
        )
        assert images.status_code == 200
        assert images.json()["api_key_source"] == "managed"
        assert images.json()["warning"] is None
        after_images = {
            row.engine_id: row
            for row in app.state.container.media.availability()
        }
        assert after_images["openai-images"].available is True
        cleared = client.put(
            "/v1/admin/integrations/openai-images/credential",
            headers=_auth(admin),
            json={"api_key": None},
        )
        assert cleared.status_code == 200
        assert cleared.json() == {
            "api_key_set": False,
            "api_key_source": "unset",
            "restart_required": False,
            "warning": None,
        }
        cleared_images = {
            row.engine_id: row
            for row in app.state.container.media.availability()
        }
        assert cleared_images["openai-images"].available is False
    assert vault.read("deepgram-aura-2") is None
    assert vault.read("openai-images") is None


class _CredentialHandler(BaseHTTPRequestHandler):
    def do_GET(self) -> None:  # noqa: N802 - the base class names it
        self.server.auth.append(self.headers.get("Authorization"))  # type: ignore[attr-defined]
        self.server.keys.append(self.headers.get("x-api-key"))  # type: ignore[attr-defined]
        body = json.dumps({"object": "list", "data": []}).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args: object) -> None:
        """Keep the test output clean."""


@contextmanager
def _stub_endpoint() -> Iterator[
    tuple[str, list[str | None], list[str | None]]
]:
    server = ThreadingHTTPServer(("127.0.0.1", 0), _CredentialHandler)
    server.auth = []  # type: ignore[attr-defined]
    server.keys = []  # type: ignore[attr-defined]
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        yield (
            f"http://127.0.0.1:{server.server_address[1]}/v1",
            server.auth,  # type: ignore[attr-defined]
            server.keys,  # type: ignore[attr-defined]
        )
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=2.0)


def test_live_credential_rotation_is_used_by_verification_without_a_probe(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
):
    env_secret = "env-startup-secret"
    managed_secret = "managed-live-secret"
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_OPENAI__API_KEY", env_secret)
    with _stub_endpoint() as (base_url, auth_headers, _api_keys):
        app, admin, _, vault, _ = _app(
            tmp_path,
            providers={"openai": True},
            endpoints={"openai": base_url},
        )
        with TestClient(app) as client:
            before = client.post(
                "/v1/admin/integrations/openai/verify",
                headers=_auth(admin),
                json={},
            )
            assert before.status_code == 200
            assert auth_headers[-1] == f"Bearer {env_secret}"
            before_entry = next(
                entry
                for entry in client.get(
                    "/v1/admin/config", headers=_auth(admin)
                ).json()["integrations"]
                if entry["definition_id"] == "openai"
            )
            assert before_entry["verified"] is True

            count_before_put = len(auth_headers)
            updated = client.put(
                "/v1/admin/integrations/openai/credential",
                headers=_auth(admin),
                json={"api_key": managed_secret},
            )
            assert updated.status_code == 200
            assert updated.json()["restart_required"] is False
            assert len(auth_headers) == count_before_put
            after_put_entry = next(
                entry
                for entry in client.get(
                    "/v1/admin/config", headers=_auth(admin)
                ).json()["integrations"]
                if entry["definition_id"] == "openai"
            )
            assert after_put_entry["verified"] is False

            after = client.post(
                "/v1/admin/integrations/openai/verify",
                headers=_auth(admin),
                json={},
            )
            assert after.status_code == 200
            assert auth_headers[-1] == f"Bearer {managed_secret}"
            assert len(auth_headers) == count_before_put + 1

            removed = client.put(
                "/v1/admin/integrations/openai/credential",
                headers=_auth(admin),
                json={"api_key": None},
            )
            assert removed.status_code == 200
            assert removed.json()["api_key_source"] == "environment"
            assert removed.json()["restart_required"] is False
            after_remove_entry = next(
                entry
                for entry in client.get(
                    "/v1/admin/config", headers=_auth(admin)
                ).json()["integrations"]
                if entry["definition_id"] == "openai"
            )
            assert after_remove_entry["verified"] is False

            fallback = client.post(
                "/v1/admin/integrations/openai/verify",
                headers=_auth(admin),
                json={},
            )
            assert fallback.status_code == 200
            assert auth_headers[-1] == f"Bearer {env_secret}"
        assert vault.read("openai") is None


def test_live_anthropic_rotation_uses_the_live_x_api_key_header(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
):
    env_secret = "env-anthropic-secret"
    managed_secret = "managed-anthropic-secret"
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_ANTHROPIC__API_KEY", env_secret)
    with _stub_endpoint() as (base_url, auth_headers, api_keys):
        root = base_url.removesuffix("/v1")
        app, admin, _, vault, _ = _app(
            tmp_path,
            providers={"anthropic": True},
            endpoints={"anthropic": root},
        )
        with TestClient(app) as client:
            before = client.post(
                "/v1/admin/integrations/anthropic/verify",
                headers=_auth(admin),
                json={},
            )
            assert before.status_code == 200
            assert api_keys[-1] == env_secret
            assert auth_headers[-1] is None

            count_before_put = len(api_keys)
            updated = client.put(
                "/v1/admin/integrations/anthropic/credential",
                headers=_auth(admin),
                json={"api_key": managed_secret},
            )
            assert updated.status_code == 200
            assert updated.json()["restart_required"] is False
            assert len(api_keys) == count_before_put

            after = client.post(
                "/v1/admin/integrations/anthropic/verify",
                headers=_auth(admin),
                json={},
            )
            assert after.status_code == 200
            assert api_keys[-1] == managed_secret

            removed = client.put(
                "/v1/admin/integrations/anthropic/credential",
                headers=_auth(admin),
                json={"api_key": None},
            )
            assert removed.status_code == 200
            assert removed.json()["api_key_source"] == "environment"
            assert removed.json()["restart_required"] is False

            fallback = client.post(
                "/v1/admin/integrations/anthropic/verify",
                headers=_auth(admin),
                json={},
            )
            assert fallback.status_code == 200
            assert api_keys[-1] == env_secret
        assert vault.read("anthropic") is None


def test_explicit_environment_does_not_leak_ambient_deepgram_key(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
):
    monkeypatch.setenv("DEEPGRAM_API_KEY", "ambient-legacy-secret")
    monkeypatch.setenv(
        "INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", "ambient-current-secret"
    )
    vault = SecretVault(tmp_path / "inference.db")
    resolver = CredentialResolver(vault)
    engines, availability = media_catalog_and_availability(
        include_kokoro=False,
        include_ace_step=False,
        environ={},
        credential_resolver=resolver,
        live_credentials=True,
    )
    by_id = {engine.engine_id: engine for engine in engines}
    assert by_id["deepgram-aura-2"]._current_api_key() == ""
    rows = {
        row.engine_id: row
        for row in media_engine_availability(
            engines,
            environ={},
            credential_resolver=resolver,
            base=availability,
        )
    }
    assert rows["deepgram-aura-2"].available is False
    assert "ambient-legacy-secret" not in str(rows)
    assert "ambient-current-secret" not in str(rows)


def test_live_media_engines_and_availability_resolve_the_vault_per_request(
    tmp_path: Path,
):
    vault = SecretVault(tmp_path / "inference.db")
    resolver = CredentialResolver(vault)
    engines, availability = media_catalog_and_availability(
        include_kokoro=False,
        include_ace_step=False,
        credential_resolver=resolver,
        live_credentials=True,
    )
    initial = {
        row.engine_id: row
        for row in media_engine_availability(
            engines, credential_resolver=resolver, base=availability
        )
    }
    assert initial["deepgram-aura-2"].available is False
    assert initial["openai-images"].available is False

    vault.set("deepgram-aura-2", "managed-deepgram-secret")
    vault.set("openai-images", "managed-image-secret")
    refreshed = {
        row.engine_id: row
        for row in media_engine_availability(
            engines, credential_resolver=resolver, base=availability
        )
    }
    assert refreshed["deepgram-aura-2"].available is True
    assert refreshed["openai-images"].available is True
    assert "managed-deepgram-secret" not in str(refreshed)
    assert "managed-image-secret" not in str(refreshed)

    by_id = {engine.engine_id: engine for engine in engines}
    assert by_id["deepgram-aura-2"]._current_api_key() == "managed-deepgram-secret"
    assert by_id["openai-images"]._current_api_key() == "managed-image-secret"

    catalog = MediaEngineCatalog(engines)
    with pytest.raises(MediaEngineNotFoundError):
        request = MediaRequest.model_construct(
            modality="speech", prompt="hello", inputs=[], engine="deepgram-aura-2"
        )
        catalog.resolve(request, unavailable=frozenset({"deepgram-aura-2"}))

    vault.delete("openai-images")
    after_delete = {
        row.engine_id: row
        for row in media_engine_availability(
            engines, credential_resolver=resolver, base=availability
        )
    }
    assert after_delete["openai-images"].available is False
    assert by_id["openai-images"]._current_api_key() is None
    loaded_rest = shipped_media_catalog().get("media", "openai-images")
    assert loaded_rest is not None
    assert (
        media_credential_status(
            loaded_rest.definition, credential_resolver=resolver
        ).api_key_source
        == "unset"
    )
