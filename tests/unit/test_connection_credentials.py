"""Vault-only credentials for user service connections."""

from __future__ import annotations

import logging
from pathlib import Path

import pytest

from inference.configuration.runtime import runtime_document, with_config_version
from inference.configuration.settings import check_environment
from inference.contracts.exceptions import (
    ConfigurationError,
    ProviderTimeoutError,
    ProviderUnavailableError,
)
from inference.main import create_app
from inference.providers.openai_compatible.verification import EndpointCheck
from inference.storage.config import RuntimeConfigStore, remove_runtime_secrets
from inference.storage.connections import (
    CalendarSecretService,
    ConnectionSecretMissingError,
    ConnectionSecretService,
    ConnectionSecretUnavailableError,
    IntegrationSecretService,
    calendar_secret_entry,
    calendar_secret_ref,
    connection_secret_ref,
    integration_secret_entry,
    integration_secret_ref,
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


def test_calendar_secret_uses_managed_vault_across_restart(tmp_path: Path) -> None:
    vault = SecretVault(tmp_path / "inference.db")
    service = CalendarSecretService(vault)
    secret = '{"accessToken":"calendar-secret-token","refreshToken":"calendar-refresh"}'
    entry = calendar_secret_entry("org-one", "conn-one")
    assert entry.startswith("calendar-")
    assert len(entry) <= 128
    assert calendar_secret_entry("org-one", "conn-two") != entry
    for org, conn in [("Bad", "conn-one"), ("org-one", "conn_one"), ("", "conn-one")]:
        with pytest.raises(ValueError):
            calendar_secret_entry(org, conn)

    status = service.set("org-one", "conn-one", secret)
    assert status.secret_set is True
    assert service.resolve("org-one", "conn-one") == secret
    assert vault.read(calendar_secret_ref("org-one", "conn-one")) == secret
    assert secret.encode() not in (tmp_path / "secrets" / "vault.json").read_bytes()

    restarted = SecretVault(tmp_path / "inference.db")
    restarted_service = CalendarSecretService(restarted)
    assert restarted_service.resolve("org-one", "conn-one") == secret
    removed = restarted_service.set("org-one", "conn-one", None)
    assert removed.secret_set is False
    with pytest.raises(ConnectionSecretMissingError):
        restarted_service.resolve("org-one", "conn-one")

    unavailable = CalendarSecretService(None)
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.set("org-one", "conn-one", secret)
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.resolve("org-one", "conn-one")


def test_calendar_secret_api_is_admin_only_and_never_logs_value(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    app, admin, reader, vault, _ = _app(tmp_path)
    assert vault is not None
    secret = '{"accessToken":"api-calendar-token","refreshToken":"api-refresh"}'
    base = "/v1/admin/calendar/connections/org-one/conn-one/secret"
    with caplog.at_level(logging.INFO, logger="inference.api.routes"):
        with TestClient(app) as client:
            anonymous = client.put(base, json={"secret": secret})
            assert anonymous.status_code == 401
            read_only = client.put(
                base, headers=_auth(reader), json={"secret": secret}
            )
            assert read_only.status_code == 403
            invalid = client.put(
                "/v1/admin/calendar/connections/Bad/conn-one/secret",
                headers=_auth(admin),
                json={"secret": secret},
            )
            assert invalid.status_code == 400
            assert secret not in invalid.text
            for body in [{"secret": "   "}, {}, {"secret": 42}]:
                response = client.put(base, headers=_auth(admin), json=body)
                assert response.status_code == 422
                assert secret not in response.text

            updated = client.put(
                base, headers=_auth(admin), json={"secret": secret}
            )
            assert updated.status_code == 200
            assert secret not in updated.text
            assert updated.json() == {
                "secret_set": True,
                "removed": False,
                "restart_required": False,
                "warning": None,
            }
            resolved = client.post(f"{base}/resolve", headers=_auth(admin))
            assert resolved.status_code == 200
            assert resolved.json() == {"secret": secret}
            assert (
                client.post(f"{base}/resolve", headers=_auth(reader)).status_code
                == 403
            )
            assert (
                client.post(
                    "/v1/admin/calendar/connections/org-one/missing/secret/resolve",
                    headers=_auth(admin),
                ).status_code
                == 404
            )
            removed = client.put(
                base, headers=_auth(admin), json={"secret": None}
            )
            assert removed.status_code == 200
            assert removed.json()["secret_set"] is False
            assert removed.json()["removed"] is True
            assert (
                client.post(f"{base}/resolve", headers=_auth(admin)).status_code
                == 404
            )
            missing_remove = client.put(
                base, headers=_auth(admin), json={"secret": None}
            )
            assert missing_remove.status_code == 200
            assert missing_remove.json()["removed"] is False
    assert secret not in caplog.text
    assert "api-calendar-token" not in caplog.text


def test_calendar_secret_api_fails_closed_when_vault_is_corrupt(
    tmp_path: Path,
) -> None:
    app, admin, _, vault, _ = _app(tmp_path)
    assert vault is not None
    base = "/v1/admin/calendar/connections/org-one/conn-one/secret"
    vault.set(calendar_secret_ref("org-one", "conn-one"), "before-corrupt-calendar")
    (tmp_path / "secrets" / "vault.json").write_text("{corrupt", encoding="utf-8")

    with TestClient(app) as client:
        for response in (
            client.put(base, headers=_auth(admin), json={"secret": "new-calendar"}),
            client.post(f"{base}/resolve", headers=_auth(admin)),
        ):
            assert response.status_code == 500
            assert "before-corrupt-calendar" not in response.text
            assert "new-calendar" not in response.text
            assert response.json()["error"]["code"] == "secret_vault_error"


def test_integration_secret_uses_managed_vault_across_restart_and_is_scoped(
    tmp_path: Path,
) -> None:
    vault = SecretVault(tmp_path / "inference.db")
    service = IntegrationSecretService(vault)
    secret = "integration-webhook-secret"
    entry = integration_secret_entry("org_a", "conn-one")
    assert entry.startswith("integration-")
    assert len(entry) <= 128
    assert integration_secret_entry("org_b", "conn-one") != entry
    assert integration_secret_entry("org_a", "conn-two") != entry
    for org, conn in [
        ("", "conn-one"),
        ("org/bad", "conn-one"),
        ("org_a", "conn/one"),
        ("org_a", "c" * 129),
    ]:
        with pytest.raises(ValueError):
            integration_secret_entry(org, conn)

    status = service.set("org_a", "conn-one", secret)
    assert status.secret_set is True
    assert service.resolve("org_a", "conn-one") == secret
    assert vault.read(integration_secret_ref("org_a", "conn-one")) == secret
    assert secret.encode() not in (tmp_path / "secrets" / "vault.json").read_bytes()

    restarted = IntegrationSecretService(
        SecretVault(tmp_path / "inference.db")
    )
    assert restarted.resolve("org_a", "conn-one") == secret
    with pytest.raises(ConnectionSecretMissingError):
        restarted.resolve("org_b", "conn-one")
    removed = restarted.set("org_a", "conn-one", None)
    assert removed.secret_set is False
    with pytest.raises(ConnectionSecretMissingError):
        restarted.resolve("org_a", "conn-one")

    unavailable = IntegrationSecretService(None)
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.set("org_a", "conn-one", secret)
    with pytest.raises(ConnectionSecretUnavailableError):
        unavailable.resolve("org_a", "conn-one")


def test_integration_secret_api_is_admin_only_scoped_and_never_logs_value(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    app, admin, reader, vault, _ = _app(tmp_path)
    assert vault is not None
    secret = "integration-never-returned-or-logged"
    rotated = "integration-rotated-secret-never-logged"
    base = "/v1/admin/integrations/connections/org_a/conn-one/secret"
    with caplog.at_level(logging.INFO, logger="inference.api.routes"):
        with TestClient(app) as client:
            assert client.put(base, json={"secret": secret}).status_code == 401
            read_only = client.put(
                base, headers=_auth(reader), json={"secret": secret}
            )
            assert read_only.status_code == 403
            assert vault.read(integration_secret_ref("org_a", "conn-one")) is None
            invalid = client.put(
                "/v1/admin/integrations/connections/org$bad/conn-one/secret",
                headers=_auth(admin),
                json={"secret": secret},
            )
            assert invalid.status_code == 400
            assert secret not in invalid.text
            for body in [{"secret": "   "}, {}, {"secret": 42}]:
                response = client.put(base, headers=_auth(admin), json=body)
                assert response.status_code == 422
                assert secret not in response.text

            updated = client.put(base, headers=_auth(admin), json={"secret": secret})
            assert updated.status_code == 200
            assert secret not in updated.text
            assert updated.json() == {
                "secret_set": True,
                "removed": False,
                "restart_required": False,
                "warning": None,
            }
            assert client.post(base + "/resolve", headers=_auth(admin)).json() == {
                "secret": secret
            }
            other_org = client.post(
                "/v1/admin/integrations/connections/org_b/conn-one/secret/resolve",
                headers=_auth(admin),
            )
            assert other_org.status_code == 404
            assert secret not in other_org.text

            rotated_response = client.put(
                base, headers=_auth(admin), json={"secret": rotated}
            )
            assert rotated_response.status_code == 200
            assert secret not in rotated_response.text
            assert client.post(base + "/resolve", headers=_auth(admin)).json() == {
                "secret": rotated
            }
            removed = client.put(base, headers=_auth(admin), json={"secret": None})
            assert removed.status_code == 200
            assert removed.json()["secret_set"] is False
            assert removed.json()["removed"] is True
            assert client.post(base + "/resolve", headers=_auth(admin)).status_code == 404
    assert secret not in caplog.text
    assert rotated not in caplog.text


def test_integration_secret_api_fails_closed_when_vault_is_corrupt(
    tmp_path: Path,
) -> None:
    app, admin, _, vault, _ = _app(tmp_path)
    assert vault is not None
    base = "/v1/admin/integrations/connections/org_a/conn-one/secret"
    vault.set(integration_secret_ref("org_a", "conn-one"), "before-corrupt")
    (tmp_path / "secrets" / "vault.json").write_text("{corrupt", encoding="utf-8")

    with TestClient(app) as client:
        for response in (
            client.put(base, headers=_auth(admin), json={"secret": "new-value"}),
            client.post(f"{base}/resolve", headers=_auth(admin)),
        ):
            assert response.status_code == 500
            assert "before-corrupt" not in response.text
            assert "new-value" not in response.text
            assert response.json()["error"]["code"] == "secret_vault_error"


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
            client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(admin),
                json={"service_kind": "inference:openai"},
            ),
        ):
            assert response.status_code == 500
            assert "managed-before-corrupt" not in response.text
            assert "managed-new-secret" not in response.text
            assert response.json()["error"]["code"] == "secret_vault_error"


def test_connection_verify_uses_vault_secret_and_returns_a_safe_summary(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    app, admin, reader, vault, _ = _app(tmp_path)
    assert vault is not None
    secret = "connection-verify-secret-value"
    vault.set("connection-conn-one", secret)
    calls: list[dict] = []

    async def fake_check_endpoint(**kwargs):
        calls.append(kwargs)
        return EndpointCheck(
            status_code=200,
            latency_ms=12.5,
            text='{"object": "list", "data": []}',
        )

    monkeypatch.setattr("inference.api.routes.check_endpoint", fake_check_endpoint)
    with caplog.at_level(logging.INFO, logger="inference.api.routes"):
        with TestClient(app) as client:
            anonymous = client.post(
                "/v1/admin/connections/conn-one/verify",
                json={"service_kind": "inference:openai"},
            )
            assert anonymous.status_code == 401
            read_only = client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(reader),
                json={"service_kind": "inference:openai"},
            )
            assert read_only.status_code == 403
            assert calls == []

            bad_id = client.post(
                "/v1/admin/connections/bad_id/verify",
                headers=_auth(admin),
                json={"service_kind": "inference:openai"},
            )
            assert bad_id.status_code == 400
            bad_kind = client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(admin),
                json={"service_kind": "other:openai"},
            )
            assert bad_kind.status_code == 422
            unknown = client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(admin),
                json={"service_kind": "inference:missing"},
            )
            assert unknown.status_code == 404
            assert secret not in unknown.text
            unsupported = client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(admin),
                json={"service_kind": "media:deepgram-aura-2"},
            )
            assert unsupported.status_code == 400
            assert unsupported.json()["error"]["message"] == (
                "This connection service kind has no declared health route to verify"
            )
            assert calls == []

            passed = client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(admin),
                json={"service_kind": "inference:openai"},
            )
            assert passed.status_code == 200
            assert secret not in passed.text
            assert passed.json()["service_kind"] == "inference:openai"
            assert passed.json()["passed"] is True
            assert passed.json()["status_code"] == 200
            assert passed.json()["latency_ms"] == 12.5
            assert passed.json()["detail"] == "Health route answered HTTP 200."
            assert passed.json()["checked_at"]
            assert len(calls) == 1
            assert calls[0]["headers"] == {"Authorization": f"Bearer {secret}"}
            assert calls[0]["routes"].health == "models"
            assert calls[0]["base_url"] == "https://api.openai.com/v1"
            assert calls[0]["provider_id"] == "openai"

            async def failing_check_endpoint(**kwargs):
                calls.append(kwargs)
                return EndpointCheck(status_code=401, latency_ms=3.5)

            monkeypatch.setattr(
                "inference.api.routes.check_endpoint", failing_check_endpoint
            )
            failed = client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(admin),
                json={"service_kind": "inference:openai"},
            )
            assert failed.status_code == 200
            assert secret not in failed.text
            assert failed.json()["passed"] is False
            assert failed.json()["status_code"] == 401
            assert failed.json()["detail"] == "Health route answered HTTP 401."

            async def timing_out_check_endpoint(**kwargs):
                raise ProviderTimeoutError("provider health timed out")

            monkeypatch.setattr(
                "inference.api.routes.check_endpoint", timing_out_check_endpoint
            )
            timed_out = client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(admin),
                json={"service_kind": "inference:openai"},
            )
            assert timed_out.status_code == 504
            assert timed_out.json()["error"]["code"] == "provider_timeout"
            assert secret not in timed_out.text

            async def unreachable_check_endpoint(**kwargs):
                raise ProviderUnavailableError("provider health unreachable")

            monkeypatch.setattr(
                "inference.api.routes.check_endpoint", unreachable_check_endpoint
            )
            unreachable = client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(admin),
                json={"service_kind": "inference:openai"},
            )
            assert unreachable.status_code == 503
            assert unreachable.json()["error"]["code"] == "provider_unavailable"
            assert secret not in unreachable.text

    assert secret not in caplog.text
    assert "Bearer " not in caplog.text
    audit = [
        record
        for record in caplog.records
        if record.getMessage() == "Connection verified through the admin API"
    ]
    assert len(audit) == 2
    assert audit[0].connection_id == "conn-one"
    assert audit[0].service_kind == "inference:openai"
    assert audit[0].passed is True
    assert audit[1].passed is False
    assert audit[1].status_code == 401
    assert all(secret not in repr(record.__dict__) for record in caplog.records)


def test_connection_verify_reports_an_incompatible_200_body(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    app, admin, _, vault, _ = _app(tmp_path)
    assert vault is not None
    vault.set("connection-conn-one", "connection-secret-value")

    async def incompatible_check_endpoint(**kwargs):
        return EndpointCheck(
            status_code=200,
            latency_ms=4.5,
            text="<html>not json</html>",
        )

    monkeypatch.setattr(
        "inference.api.routes.check_endpoint", incompatible_check_endpoint
    )
    with caplog.at_level(logging.WARNING):
        with TestClient(app) as client:
            response = client.post(
                "/v1/admin/connections/conn-one/verify",
                headers=_auth(admin),
                json={"service_kind": "inference:openai"},
            )

    assert response.status_code == 200
    body = response.json()
    assert body["passed"] is False
    assert body["status_code"] == 200
    assert body["detail"] == (
        "Health route answered HTTP 200 but the response body was not "
        "compatible: the response body is not valid JSON"
    )
    assert "connection-secret-value" not in response.text
    warning = next(
        record
        for record in caplog.records
        if getattr(record, "diagnostic_code", None)
        == "integration.verification-failed"
    )
    assert warning.response_problem == "the response body is not valid JSON"


def test_connection_verify_missing_secret_and_unavailable_vault_are_safe(
    tmp_path: Path,
) -> None:
    app, admin, _, _, _ = _app(tmp_path)
    with TestClient(app) as client:
        missing = client.post(
            "/v1/admin/connections/conn-one/verify",
            headers=_auth(admin),
            json={"service_kind": "inference:openai"},
        )
    assert missing.status_code == 404
    assert missing.json()["error"]["code"] == "connection_secret_missing"
    assert missing.json()["error"]["message"] == (
        "The connection credential is missing from the managed vault"
    )
    assert "connection-conn-one" not in missing.text

    no_vault = tmp_path / "no-vault"
    no_vault.mkdir()
    app, admin, _, _, _ = _app(no_vault, with_vault=False)
    with TestClient(app) as client:
        unavailable = client.post(
            "/v1/admin/connections/conn-one/verify",
            headers=_auth(admin),
            json={"service_kind": "inference:openai"},
        )
    assert unavailable.status_code == 503
    assert unavailable.json()["error"]["code"] == "connection_secret_unavailable"
    assert unavailable.json()["error"]["message"] == (
        "The credential vault is not available"
    )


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
    assert integrations["openai"]["public_config"] == [
        {"name": "organization", "type": "string", "allowed": None},
        {"name": "project", "type": "string", "allowed": None},
        {
            "name": "service_tier",
            "type": "string",
            "allowed": ["auto", "default", "flex", "priority"],
        },
    ]
    assert integrations["ollama"]["accepts_api_key"] is False
    media = {
        entry["definition_id"]: entry
        for entry in response.json()["media_integrations"]
    }
    assert [field["name"] for field in media["openai-images"]["public_config"]] == [
        "organization",
        "project",
    ]
    assert "sk-" not in response.text
