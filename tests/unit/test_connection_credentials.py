"""Vault-only credentials for user service connections."""

from __future__ import annotations

import logging
from pathlib import Path

import pytest

from inference.configuration.runtime import runtime_document, with_config_version
from inference.configuration.settings import check_environment
from inference.contracts.exceptions import ConfigurationError
from inference.main import create_app
from inference.storage.config import RuntimeConfigStore, remove_runtime_secrets
from inference.storage.connections import (
    ConnectionSecretMissingError,
    ConnectionSecretService,
    ConnectionSecretUnavailableError,
    connection_secret_ref,
    validate_connection_id,
)
from inference.storage.database import Database
from inference.storage.keys import ApiKeyStore, ApiScope
from inference.storage.vault import SecretVault
from inference.storage.verification import IntegrationVerificationStore
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings


def _auth(token: str) -> dict[str, str]:
    return {"Authorization": f"Bearer {token}"}


def _app(tmp_path: Path, *, with_vault: bool = True):
    database = Database(tmp_path / "inference.db")
    database.initialize()
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, admin = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    _, reader = keys.create(name="reader", scopes=(ApiScope.READ,))
    settings = make_settings(
        database_path=str(tmp_path / "inference.db"),
        auth_enabled=True,
    )
    config.save(
        with_config_version(remove_runtime_secrets(runtime_document(settings)))
    )
    vault = SecretVault(tmp_path / "inference.db") if with_vault else None
    app = create_app(
        settings,
        config_store=config,
        api_keys=keys,
        verifications=IntegrationVerificationStore(database),
        secret_store=vault,
    )
    return app, admin, reader, vault, tmp_path / "inference.db"


def test_connection_secret_ref_is_derived_and_validated() -> None:
    assert validate_connection_id("conn-one") == "conn-one"
    assert connection_secret_ref("conn-one") == "connection-conn-one"
    for invalid in ["", "Bad", "conn_one", "conn:one", " conn", "a" * 101]:
        with pytest.raises(ValueError):
            connection_secret_ref(invalid)


def test_connection_secret_resolves_from_vault_only(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    vault = SecretVault(tmp_path / "inference.db")
    service = ConnectionSecretService(vault)
    secret = "connection-managed-secret"
    monkeypatch.setenv("INFERENCE_CONNECTIONS_CONN-ONE__API_KEY", "environment-secret")

    status = service.set("conn-one", secret)
    assert status.secret_ref == "connection-conn-one"
    assert status.secret_set is True
    assert status.warning is None
    assert service.resolve("conn-one") == secret
    assert service.status("conn-one").secret_set is True

    removed = service.set("conn-one", None)
    assert removed.secret_set is False
    with pytest.raises(ConnectionSecretMissingError) as missing:
        service.resolve("conn-one")
    assert "environment-secret" not in str(missing.value)
    assert "connection-conn-one" not in str(missing.value)

    unavailable = ConnectionSecretService(None)
    status = unavailable.status("conn-one")
    assert status.secret_set is False
    assert status.warning is not None
    assert "no environment fallback" in status.warning
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.resolve("conn-one")
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.set("conn-one", "unused-secret")
    with pytest.raises(ConfigurationError):
        check_environment(
            environ={"INFERENCE_CONNECTIONS_CONN-ONE__API_KEY": "environment-secret"}
        )


def test_multiple_connections_for_one_service_use_distinct_vault_entries(
    tmp_path: Path,
) -> None:
    vault = SecretVault(tmp_path / "inference.db")
    service = ConnectionSecretService(vault)
    service.set("conn-a", "secret-a")
    service.set("conn-b", "secret-b")

    assert service.resolve("conn-a") == "secret-a"
    assert service.resolve("conn-b") == "secret-b"
    assert vault.read(connection_secret_ref("conn-a")) == "secret-a"
    assert vault.read(connection_secret_ref("conn-b")) == "secret-b"

    service.set("conn-a", None)
    assert service.status("conn-a").secret_set is False
    assert service.status("conn-b").secret_set is True
    assert service.resolve("conn-b") == "secret-b"


def test_connection_credential_api_is_admin_only_redacted_and_audited(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    app, admin, reader, vault, database_path = _app(tmp_path)
    assert vault is not None
    secret = "connection-never-returned-or-logged"

    with caplog.at_level(logging.INFO, logger="inference.api.routes"):
        with TestClient(app) as client:
            anonymous = client.put(
                "/v1/admin/connections/conn-one/credential",
                json={"api_key": secret},
            )
            assert anonymous.status_code == 401

            read_only = client.put(
                "/v1/admin/connections/conn-one/credential",
                headers=_auth(reader),
                json={"api_key": secret},
            )
            assert read_only.status_code == 403
            assert vault.read("connection-conn-one") is None

            for bad_id in ["bad_id", "a" * 101]:
                response = client.put(
                    f"/v1/admin/connections/{bad_id}/credential",
                    headers=_auth(admin),
                    json={"api_key": secret},
                )
                assert response.status_code == 400
                assert secret not in response.text

            for body in [
                {"api_key": secret, "extra": True},
                {"api_key": "   "},
                {},
                {"api_key": 42},
            ]:
                response = client.put(
                    "/v1/admin/connections/conn-one/credential",
                    headers=_auth(admin),
                    json=body,
                )
                assert response.status_code == 422
                assert secret not in response.text
            assert vault.read("connection-conn-one") is None

            updated = client.put(
                "/v1/admin/connections/conn-one/credential",
                headers=_auth(admin),
                json={"api_key": secret},
            )
            status = client.get(
                "/v1/admin/connections/conn-one/credential",
                headers=_auth(admin),
            )
            assert updated.status_code == 200
            assert secret not in updated.text
            assert updated.json() == {
                "api_key_set": True,
                "api_key_source": "managed",
                "restart_required": False,
                "warning": None,
            }
            assert status.status_code == 200
            assert status.json() == updated.json()
            assert secret not in status.text
            assert vault.read("connection-conn-one") == secret
            assert secret.encode() not in Path(database_path).read_bytes()
            assert secret.encode() not in (
                tmp_path / "secrets" / "vault.json"
            ).read_bytes()

            external = SecretVault(database_path)
            external.set("connection-conn-one", "external-secret")
            external_status = client.get(
                "/v1/admin/connections/conn-one/credential",
                headers=_auth(admin),
            )
            assert external_status.status_code == 200
            assert external_status.json()["restart_required"] is True
            assert external_status.json()["api_key_set"] is True
            assert "external-secret" not in external_status.text

            removed = client.put(
                "/v1/admin/connections/conn-one/credential",
                headers=_auth(admin),
                json={"api_key": None},
            )
            assert removed.status_code == 200
            assert removed.json()["api_key_set"] is False
            assert removed.json()["api_key_source"] == "unset"
            assert vault.read("connection-conn-one") is None

    assert secret not in caplog.text
    audit = [
        record
        for record in caplog.records
        if record.getMessage() == "Connection credential updated through the admin API"
    ]
    assert len(audit) == 2
    assert audit[0].connection_id == "conn-one"
    assert audit[0].secret_ref == "connection-conn-one"
    assert audit[0].credential_action == "set"
    assert audit[1].credential_action == "removed"
    assert all(secret not in repr(record.__dict__) for record in caplog.records)


def test_connection_credential_api_without_a_vault_has_no_environment_fallback(
    tmp_path: Path,
) -> None:
    app, admin, _, vault, _ = _app(tmp_path, with_vault=False)
    assert vault is None
    with TestClient(app) as client:
        status = client.get(
            "/v1/admin/connections/conn-one/credential",
            headers=_auth(admin),
        )
        update = client.put(
            "/v1/admin/connections/conn-one/credential",
            headers=_auth(admin),
            json={"api_key": "vault-secret"},
        )
    assert status.status_code == 200
    assert status.json()["api_key_set"] is False
    assert status.json()["api_key_source"] == "unset"
    assert "vault is not available" in status.json()["warning"]
    assert update.status_code == 503
    assert "vault-secret" not in update.text


def test_connection_credential_api_fails_closed_when_vault_is_corrupt(
    tmp_path: Path,
) -> None:
    app, admin, _, vault, _ = _app(tmp_path)
    assert vault is not None
    vault.set("connection-conn-one", "managed-before-corrupt")
    (tmp_path / "secrets" / "vault.json").write_text("{corrupt", encoding="utf-8")

    with TestClient(app) as client:
        for response in (
            client.get(
                "/v1/admin/connections/conn-one/credential",
                headers=_auth(admin),
            ),
            client.put(
                "/v1/admin/connections/conn-one/credential",
                headers=_auth(admin),
                json={"api_key": "managed-new-secret"},
            ),
        ):
            assert response.status_code == 500
            assert "managed-before-corrupt" not in response.text
            assert "managed-new-secret" not in response.text
            assert response.json()["error"]["code"] == "secret_vault_error"


def test_config_reports_whether_an_inference_definition_accepts_a_key(
    tmp_path: Path,
) -> None:
    app, admin, _, _, _ = _app(tmp_path)
    with TestClient(app) as client:
        response = client.get("/v1/admin/config", headers=_auth(admin))
    assert response.status_code == 200
    integrations = {
        entry["definition_id"]: entry for entry in response.json()["integrations"]
    }
    assert integrations["openai"]["accepts_api_key"] is True
    assert integrations["ollama"]["accepts_api_key"] is False
    assert "sk-" not in response.text
