from __future__ import annotations

from pathlib import Path

import pytest
from fastapi.testclient import TestClient

from inference.configuration.runtime import (
    load_runtime_settings,
    runtime_document,
    runtime_settings_from_document,
    with_config_version,
)
from inference.configuration.settings import ServiceSettings
from inference.contracts.exceptions import ConfigurationError
from inference.main import create_app
from inference.storage.config import REDACTED_SECRET, RuntimeConfigStore
from inference.storage.database import Database
from inference.storage.keys import ApiKeyStore, ApiScope
from tests.mocks.providers import MockProvider
from tests.support import make_settings


def _database(tmp_path: Path) -> Database:
    database = Database(tmp_path / "inference.db")
    database.initialize()
    return database


def _secure_settings(tmp_path: Path, **overrides) -> ServiceSettings:
    return make_settings(
        database_path=str(tmp_path / "inference.db"),
        auth_enabled=True,
        **overrides,
    )


def _auth(token: str) -> dict[str, str]:
    return {"Authorization": f"Bearer {token}"}


def _admin_client(
    tmp_path: Path, *, scopes: tuple[ApiScope, ...] = (ApiScope.ADMIN,)
) -> tuple[TestClient, str, ApiKeyStore, RuntimeConfigStore]:
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="test", scopes=scopes)
    settings = _secure_settings(tmp_path)
    config.save(with_config_version(runtime_document(settings)))
    app = create_app(
        settings,
        [MockProvider()],
        config_store=config,
        api_keys=keys,
    )
    return TestClient(app), token, keys, config


def test_config_store_round_trips_a_document(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    assert store.load() is None

    updated_at = store.save({"service_name": "stored"})

    assert store.load() == {"service_name": "stored"}
    assert store.updated_at() == updated_at


def test_environment_seeds_the_store_and_stored_values_win(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    base = make_settings(service_name="from-environment", database_path=str(tmp_path / "x"))

    seeded, document = load_runtime_settings(base, store)
    assert seeded.service_name == "from-environment"
    assert document["service_name"] == "from-environment"
    assert document["config_version"] == 2
    assert store.load()["service_name"] == "from-environment"
    assert store.load()["config_version"] == 2

    store.save(store.load() | {"service_name": "from-database"})
    effective, _ = load_runtime_settings(base, store)

    assert effective.service_name == "from-database"
    # Infrastructure stays with the process, never the stored document.
    assert effective.port == base.port
    assert effective.database_path == base.database_path


def test_invalid_stored_document_names_the_setting(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    store.save({"admission_queue_depth": -1})

    with pytest.raises(ConfigurationError) as excinfo:
        load_runtime_settings(make_settings(database_path=str(tmp_path / "x")), store)

    assert excinfo.value.details["setting"] == "admission_queue_depth"


def test_runtime_document_rejects_unknown_settings():
    base = make_settings()

    with pytest.raises(ConfigurationError) as excinfo:
        runtime_settings_from_document(base, {"not_a_setting": True})

    assert excinfo.value.details["setting"] == "not_a_setting"


def test_legacy_document_cannot_keep_on_demand_model_loading(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    # Documents written before the setting became opt-in carry the old default,
    # which was not an operator decision.
    store.save({"service_name": "stored", "auto_load_models": True})

    effective, _ = load_runtime_settings(
        make_settings(database_path=str(tmp_path / "x")), store
    )

    assert effective.auto_load_models is False
    # The upgrade is written back once, so the old value cannot return.
    stored = store.load()
    assert stored["config_version"] == 2
    assert "auto_load_models" not in stored


def test_environment_can_still_opt_in_for_a_legacy_document(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    store.save({"auto_load_models": True})

    effective, _ = load_runtime_settings(
        make_settings(database_path=str(tmp_path / "x"), auto_load_models=True), store
    )

    assert effective.auto_load_models is True


def test_versioned_document_keeps_an_explicit_opt_in(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    base = make_settings(database_path=str(tmp_path / "x"))
    store.save(
        with_config_version(
            runtime_document(base.model_copy(update={"auto_load_models": True}))
        )
    )

    effective, _ = load_runtime_settings(base, store)

    assert effective.auto_load_models is True


def test_a_failed_start_does_not_rewrite_the_stored_document(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    legacy = {"admission_queue_depth": -1, "auto_load_models": True}
    store.save(legacy)

    with pytest.raises(ConfigurationError):
        load_runtime_settings(
            make_settings(database_path=str(tmp_path / "x")), store
        )

    assert store.load() == legacy


def test_admin_opt_in_survives_a_restart_and_a_settled_config_is_quiet(tmp_path):
    config = RuntimeConfigStore(_database(tmp_path))
    keys = ApiKeyStore(_database(tmp_path))
    _, token = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    settings = _secure_settings(tmp_path)
    config.save(with_config_version(runtime_document(settings)))

    with TestClient(
        create_app(settings, [MockProvider()], enable_database=True)
    ) as client:
        current = client.get("/v1/admin/config", headers=_auth(token)).json()
        # An unchanged document must not read as a pending restart.
        assert current["restart_required"] is False
        payload = current["config"]
        payload["auto_load_models"] = True
        updated = client.put("/v1/admin/config", headers=_auth(token), json=payload)
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    # The running process still has the startup value, so it must say so.
    assert after["restart_required"] is True

    assert updated.status_code == 200
    stored = config.load()
    assert stored["config_version"] == 2
    assert stored["auto_load_models"] is True

    with TestClient(
        create_app(settings, [MockProvider()], enable_database=True)
    ) as restarted:
        assert restarted.app.state.settings.auto_load_models is True


def test_health_stays_public_when_auth_is_enabled(tmp_path):
    client, _, _, _ = _admin_client(tmp_path)
    with client:
        response = client.get("/v1/health")

    assert response.status_code == 200


def test_missing_and_malformed_tokens_are_unauthorized(tmp_path):
    client, _, _, _ = _admin_client(tmp_path)
    with client:
        missing = client.get("/v1/providers")
        malformed = client.get("/v1/providers", headers=_auth("not-a-real-token"))

    assert missing.status_code == 401
    assert missing.headers["www-authenticate"] == "Bearer"
    assert missing.json()["error"]["code"] == "unauthorized"
    assert malformed.status_code == 401


def test_read_scope_cannot_run_inference(tmp_path):
    client, token, _, _ = _admin_client(tmp_path, scopes=(ApiScope.READ,))
    with client:
        assert client.get("/v1/providers", headers=_auth(token)).status_code == 200
        denied = client.post(
            "/v1/inference",
            headers=_auth(token),
            json={"messages": [{"role": "user", "content": "hi"}]},
        )

    assert denied.status_code == 403
    assert denied.json()["error"]["code"] == "forbidden"


def test_inference_scope_can_run_inference_but_not_manage_keys(tmp_path):
    client, token, _, _ = _admin_client(tmp_path, scopes=(ApiScope.INFERENCE,))
    with client:
        response = client.post(
            "/v1/inference",
            headers=_auth(token),
            json={"messages": [{"role": "user", "content": "hi"}]},
        )
        denied = client.get("/v1/admin/keys", headers=_auth(token))

    assert response.status_code == 200
    assert response.json()["output"]["text"] == "mock[mock-7b]: hi"
    assert denied.status_code == 403


def test_whoami_reports_the_key_without_the_token(tmp_path):
    client, token, keys, _ = _admin_client(tmp_path)
    with client:
        response = client.get("/v1/auth/me", headers=_auth(token))
        key_id = keys.list()[0].key_id

    body = response.json()
    assert response.status_code == 200
    assert body["name"] == "test"
    assert body["scopes"] == ["admin"]
    assert token not in response.text
    assert body["key_id"] == key_id


def test_revoking_a_key_takes_effect_on_the_next_request(tmp_path):
    client, token, keys, _ = _admin_client(tmp_path)
    key_id = keys.list()[0].key_id

    with client:
        assert client.get("/v1/providers", headers=_auth(token)).status_code == 200
        revoked = client.delete(f"/v1/admin/keys/{key_id}", headers=_auth(token))
        after = client.get("/v1/providers", headers=_auth(token))

    assert revoked.status_code == 204
    assert after.status_code == 401


def test_admin_can_create_a_key_that_works_immediately(tmp_path):
    client, token, _, _ = _admin_client(tmp_path)
    with client:
        created = client.post(
            "/v1/admin/keys",
            headers=_auth(token),
            json={"name": "reader", "scopes": ["read"]},
        )
        body = created.json()
        used = client.get("/v1/providers", headers=_auth(body["token"]))
        listing = client.get("/v1/admin/keys", headers=_auth(token)).json()

    assert created.status_code == 201
    assert used.status_code == 200
    assert body["token"].startswith("sfk_")
    assert {key["name"] for key in listing["keys"]} == {"test", "reader"}
    assert all("token" not in key for key in listing["keys"])


def test_config_read_redacts_secrets(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["colibri"]["api_key"] = "provider-secret"
    document["airllm"]["hf_token"] = "hf-secret"
    config.save(document)

    with client:
        response = client.get("/v1/admin/config", headers=_auth(token))

    body = response.json()
    assert response.status_code == 200
    assert body["config"]["colibri"]["api_key"] == REDACTED_SECRET
    assert body["config"]["airllm"]["hf_token"] == REDACTED_SECRET
    assert set(body["redacted_fields"]) == {"colibri.api_key", "airllm.hf_token"}
    assert "provider-secret" not in response.text
    assert "hf-secret" not in response.text


def test_config_update_survives_restart_and_preserves_redacted_secrets(tmp_path):
    config = RuntimeConfigStore(_database(tmp_path))
    database = Database(tmp_path / "inference.db")
    keys = ApiKeyStore(database)
    _, token = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    settings = _secure_settings(tmp_path)
    config.save(
        {
            "service_name": "python-inference",
            "colibri": {"api_key": "keep-me"},
        }
    )

    with TestClient(
        create_app(settings, [MockProvider()], enable_database=True)
    ) as client:
        current = client.get("/v1/admin/config", headers=_auth(token)).json()["config"]
        current["service_name"] = "renamed"
        updated = client.put("/v1/admin/config", headers=_auth(token), json=current)

    assert updated.status_code == 200
    assert updated.json()["restart_required"] is True
    assert config.load()["service_name"] == "renamed"
    assert config.load()["colibri"]["api_key"] == "keep-me"

    with TestClient(
        create_app(settings, [MockProvider()], enable_database=True)
    ) as restarted:
        health = restarted.get("/v1/health")

    assert health.json()["service"] == "renamed"


def test_invalid_config_update_does_not_overwrite_the_store(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    before = config.load()

    with client:
        payload = client.get("/v1/admin/config", headers=_auth(token)).json()["config"]
        payload["airllm"]["models"] = [
            {"model_id": "same", "reference": "org/a"},
            {"model_id": "same", "reference": "org/b"},
        ]
        response = client.put("/v1/admin/config", headers=_auth(token), json=payload)

    assert response.status_code == 422
    assert response.json()["error"]["code"] == "invalid_request"
    assert config.load() == before


def test_database_startup_bootstraps_one_admin_key(tmp_path):
    settings = _secure_settings(tmp_path, auth_bootstrap_token="bootstrap-secret-token")
    app = create_app(settings, [MockProvider()], enable_database=True)

    with TestClient(app) as client:
        assert client.get("/v1/health").status_code == 200
        assert client.get("/v1/providers").status_code == 401
        authorized = client.get(
            "/v1/providers", headers=_auth("bootstrap-secret-token")
        )
        keys = client.app.state.container.api_keys.list()

    assert authorized.status_code == 200
    assert len(keys) == 1
    assert keys[0].name == "bootstrap"
    assert {scope.value for scope in keys[0].scopes} == {"read", "inference", "admin"}


def test_auth_enabled_without_a_key_fails_startup_with_guidance(tmp_path):
    settings = _secure_settings(tmp_path)
    app = create_app(settings, [MockProvider()], enable_database=True)

    with pytest.raises(ConfigurationError) as excinfo:
        with TestClient(app):
            pass

    assert excinfo.value.details["setting"] == "auth_bootstrap_token"
    assert "INFERENCE_AUTH_BOOTSTRAP_TOKEN" in excinfo.value.message


def test_bootstrap_is_ignored_once_a_key_exists(tmp_path):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    first, _ = keys.create(name="operator", scopes=(ApiScope.ADMIN,))

    settings = _secure_settings(tmp_path, auth_bootstrap_token="another-bootstrap-token")
    app = create_app(settings, [MockProvider()], enable_database=True)

    with TestClient(app):
        pass

    records = keys.list()
    assert [record.key_id for record in records] == [first.key_id]
    assert records[0].name == "operator"


def test_keys_are_stored_as_hashes_only(tmp_path):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    _, token = keys.create(name="reader", scopes=(ApiScope.READ,))

    with database.connect() as connection:
        row = connection.execute("SELECT token_hash FROM api_keys").fetchone()

    assert row["token_hash"] != token
    assert len(row["token_hash"]) == 64


def test_empty_database_path_keeps_environment_only_mode():
    settings = make_settings(database_path="")
    app = create_app(settings, [MockProvider()], enable_database=True)

    with TestClient(app) as client:
        assert client.get("/v1/providers").status_code == 200
        assert client.get("/v1/admin/config").status_code == 503


def test_auth_disabled_keeps_anonymous_access(tmp_path):
    settings = make_settings()
    app = create_app(settings, [MockProvider()], enable_database=False)

    with TestClient(app) as client:
        assert client.get("/v1/providers").status_code == 200
        me = client.get("/v1/auth/me").json()

    assert me["anonymous"] is True
    assert me["key_id"] is None
