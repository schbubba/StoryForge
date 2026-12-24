from __future__ import annotations

import json
import logging
import threading

import pytest

from inference.configuration.runtime import (
    CONFIG_DOCUMENT_VERSION,
    load_runtime_settings,
    migrate_runtime_document,
    runtime_document,
    runtime_settings_from_document,
    with_config_version,
)
from inference.contracts.exceptions import ConfigurationError
from inference.main import create_app
from inference.storage.config import (
    REDACTED_SECRET,
    RuntimeConfigStore,
)
from inference.storage.keys import (
    ApiKeyStore,
    ApiScope,
)
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings
from tests.unit._m8_security_support import (
    _admin_client,
    _auth,
    _database,
    _secure_settings,
    _store_raw_config,
)


def test_config_store_round_trips_a_document(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    assert store.load() is None

    updated_at = store.save({"service_name": "stored"})

    assert store.load() == {"service_name": "stored"}
    assert store.updated_at() == updated_at


def test_config_store_strips_provider_keys_on_save_and_update(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    store.save(
        {"service_name": "stored", "openai": {"api_key": "saved-secret"}}
    )

    assert "api_key" not in store.load().get("openai", {})
    store.update(lambda _: ({"openai": {"api_key": "updated-secret"}}, None))
    stored = store.load()

    assert "api_key" not in stored.get("openai", {})
    assert "saved-secret" not in json.dumps(stored)
    assert "updated-secret" not in json.dumps(stored)


def test_two_updates_on_one_store_keep_both_changes(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    store.save({"providers": {}})
    barrier = threading.Barrier(2)

    def apply(name: str):
        def change(document):
            result = dict(document or {})
            providers = dict(result.get("providers") or {})
            providers[name] = True
            result["providers"] = providers
            return result, None

        return change

    def run(name: str) -> None:
        barrier.wait(timeout=5)
        store.update(apply(name))

    threads = [
        threading.Thread(target=run, args=(name,)) for name in ("one", "two")
    ]
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join(timeout=10)

    assert not any(thread.is_alive() for thread in threads)
    assert store.load()["providers"] == {"one": True, "two": True}


def test_a_failed_after_save_rolls_back_the_document(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    store.save({"service_name": "before"})

    def fail(connection, result) -> None:
        raise RuntimeError("after-save failure")

    with pytest.raises(RuntimeError):
        store.update(
            lambda document: ({"service_name": "after"}, None),
            after_save=fail,
        )

    assert store.load()["service_name"] == "before"


def test_the_admin_put_uses_the_transactional_update(tmp_path, monkeypatch):
    client, token, _, config = _admin_client(tmp_path)
    calls: list[bool] = []
    original = config.update

    def update(change, **kwargs):
        calls.append(True)
        return original(change, **kwargs)

    monkeypatch.setattr(config, "update", update)
    with client:
        response = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"service_name": "transactional"},
        )

    assert response.status_code == 200
    assert calls == [True]


def test_environment_seeds_the_store_and_stored_values_win(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    base = make_settings(service_name="from-environment", database_path=str(tmp_path / "x"))

    seeded, document = load_runtime_settings(base, store)
    assert seeded.service_name == "from-environment"
    assert document["service_name"] == "from-environment"
    assert document["config_version"] == CONFIG_DOCUMENT_VERSION
    assert store.load()["service_name"] == "from-environment"
    assert store.load()["config_version"] == CONFIG_DOCUMENT_VERSION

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
    assert stored["config_version"] == CONFIG_DOCUMENT_VERSION
    assert "auto_load_models" not in stored


@pytest.mark.parametrize("version", [None, 1, 2])
def test_a_stored_airllm_section_is_dropped_on_read(tmp_path, version):
    store = RuntimeConfigStore(_database(tmp_path))
    document = {
        "service_name": "stored",
        "airllm": {"enabled": False, "hf_token": "hf-secret"},
    }
    if version is not None:
        document["config_version"] = version
    store.save(document)

    load_runtime_settings(make_settings(database_path=str(tmp_path / "x")), store)

    # The provider is gone, so its stored section must not fail validation.
    stored = store.load()
    assert "airllm" not in stored
    assert stored["config_version"] == CONFIG_DOCUMENT_VERSION


def test_a_current_document_still_rejects_an_airllm_section(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    store.save(
        {"config_version": CONFIG_DOCUMENT_VERSION, "airllm": {"enabled": False}}
    )

    with pytest.raises(ConfigurationError) as excinfo:
        load_runtime_settings(make_settings(database_path=str(tmp_path / "x")), store)

    # The migration ran once; a later write must not look saved.
    assert excinfo.value.details["setting"] == "airllm"


def test_version_4_returns_seeded_identity_values_to_the_definition(tmp_path):
    database = _database(tmp_path)
    store = RuntimeConfigStore(database)
    _store_raw_config(
        database,
        {
            "config_version": 3,
            "openai": {
                "base_url": "https://api.openai.com/v1",
                "display_name": "OpenAI",
                "locality": "cloud",
                "api_key": "sk-kept",
            },
        }
    )

    load_runtime_settings(make_settings(database_path=str(tmp_path / "x")), store)

    stored = store.load()
    assert stored["config_version"] == CONFIG_DOCUMENT_VERSION
    for name in ("base_url", "display_name", "locality"):
        assert name not in stored["openai"]
    # Stored provider keys are removed by version 6; the environment is the
    # only credential source.
    assert "api_key" not in stored["openai"]


def test_version_7_drops_a_retired_provider_section(tmp_path):
    database = _database(tmp_path)
    store = RuntimeConfigStore(database)
    _store_raw_config(
        database,
        {
            "config_version": 6,
            "service_name": "stored",
            "retired_provider": {"enabled": True},
        },
    )

    load_runtime_settings(make_settings(database_path=str(tmp_path / "x")), store)

    stored = store.load()
    assert stored["config_version"] == CONFIG_DOCUMENT_VERSION
    assert stored["service_name"] == "stored"
    assert "retired_provider" not in stored


def test_version_7_keeps_a_custom_section_while_dropping_a_retired_one(tmp_path):
    database = _database(tmp_path)
    store = RuntimeConfigStore(database)
    _store_raw_config(
        database,
        {
            "config_version": 4,
            "openai": {
                "max_tokens_field": "max_completion_tokens",
                "json_schema_supported": True,
                "degraded_on_503": False,
                "per_model_capabilities": False,
                "verify_tls": False,
            },
            "retired_provider": {"enabled": True},
        },
    )

    load_runtime_settings(make_settings(database_path=str(tmp_path / "x")), store)

    stored = store.load()
    assert stored["config_version"] == CONFIG_DOCUMENT_VERSION
    assert stored["openai"] == {"verify_tls": False}
    assert "retired_provider" not in stored


def test_version_5_returns_seeded_tuning_values_to_the_definition(tmp_path):
    database = _database(tmp_path)
    store = RuntimeConfigStore(database)
    _store_raw_config(
        database,
        {
            "config_version": 4,
            "openai": {
                "max_tokens_field": "max_completion_tokens",
                "json_schema_supported": True,
                "degraded_on_503": False,
                "per_model_capabilities": False,
                "excluded_model_patterns": [
                    "*embedding*",
                    "*moderation*",
                    "*whisper*",
                    "*transcribe*",
                    "*tts*",
                    "*dall-e*",
                    "*gpt-image*",
                    "*realtime*",
                    "*computer-use*",
                    "*sora*",
                    "*diarize*",
                    "*codex*",
                    "*deep-research*",
                    "*-pro",
                    "gpt-*instruct*",
                    "davinci*",
                    "babbage*",
                ],
                "api_key": "sk-kept",
            },
        }
    )

    load_runtime_settings(make_settings(database_path=str(tmp_path / "x")), store)

    stored = store.load()
    assert stored["config_version"] == CONFIG_DOCUMENT_VERSION
    for name in (
        "max_tokens_field",
        "json_schema_supported",
        "degraded_on_503",
        "per_model_capabilities",
        "excluded_model_patterns",
    ):
        assert name not in stored["openai"]
    assert "api_key" not in stored["openai"]


def test_version_4_keeps_a_custom_identity_value(tmp_path):
    store = RuntimeConfigStore(_database(tmp_path))
    store.save(
        {
            "config_version": 3,
            "openai": {"display_name": "Custom gateway"},
        }
    )

    load_runtime_settings(make_settings(database_path=str(tmp_path / "x")), store)

    assert store.load()["openai"]["display_name"] == "Custom gateway"


def test_migration_prunes_seeded_defaults_and_keeps_custom_values():
    migrated = migrate_runtime_document(
        {
            "config_version": 3,
            "openai": {
                "display_name": "OpenAI",
                "base_url": "https://gateway.example.test/v1",
            },
        }
    )

    assert migrated["openai"] == {"base_url": "https://gateway.example.test/v1"}
    assert migrated["config_version"] == CONFIG_DOCUMENT_VERSION


def test_migration_removes_a_section_that_held_only_seeded_defaults():
    migrated = migrate_runtime_document(
        {
            "config_version": 4,
            "openai": {"max_tokens_field": "max_completion_tokens"},
        }
    )

    assert "openai" not in migrated
    assert migrated["config_version"] == CONFIG_DOCUMENT_VERSION


def test_an_explicit_setting_can_still_opt_in_for_a_legacy_document(tmp_path):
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
    assert stored["config_version"] == CONFIG_DOCUMENT_VERSION
    assert stored["auto_load_models"] is True

    with TestClient(
        create_app(settings, [MockProvider()], enable_database=True)
    ) as restarted:
        assert restarted.app.state.settings.auto_load_models is True


def test_config_read_redacts_secrets(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["openai"]["api_key"] = "provider-secret"
    _store_raw_config(_database(tmp_path), document)

    with client:
        response = client.get("/v1/admin/config", headers=_auth(token))

    body = response.json()
    assert response.status_code == 200
    assert body["config"]["openai"]["api_key"] == REDACTED_SECRET
    assert set(body["redacted_fields"]) == {"openai.api_key"}
    assert "provider-secret" not in response.text


def test_config_update_survives_restart_and_drops_a_legacy_stored_secret(tmp_path):
    database = _database(tmp_path)
    config = RuntimeConfigStore(database)
    keys = ApiKeyStore(database)
    _, token = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    settings = _secure_settings(tmp_path)
    _store_raw_config(
        database,
        {
            "service_name": "python-inference",
            "openai": {"api_key": "keep-me"},
        },
    )

    with TestClient(
        create_app(settings, [MockProvider()], enable_database=True)
    ) as client:
        current = client.get("/v1/admin/config", headers=_auth(token)).json()["config"]
        current["service_name"] = "renamed"
        updated = client.put("/v1/admin/config", headers=_auth(token), json=current)

    assert updated.status_code == 200
    assert updated.json()["restart_required"] is True
    stored = config.load()
    assert stored["service_name"] == "renamed"
    assert "api_key" not in stored.get("openai", {})
    assert "keep-me" not in str(stored)

    with TestClient(
        create_app(settings, [MockProvider()], enable_database=True)
    ) as restarted:
        health = restarted.get("/v1/health")

    assert health.json()["service"] == "renamed"


def test_managed_provider_enablement_round_trips_through_the_admin_config(tmp_path):
    client, token, _, config = _admin_client(tmp_path)

    with client:
        payload = client.get("/v1/admin/config", headers=_auth(token)).json()["config"]
        payload["providers"] = {"lmstudio": True, "llamacpp": True}
        first = client.put("/v1/admin/config", headers=_auth(token), json=payload)
        # A second partial update sends the map alone. The map is replaced whole,
        # so the entry left out is removed, as the docs state.
        second = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"providers": {"lmstudio": False}},
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert first.status_code == 200
    assert second.status_code == 200
    assert after["config"]["providers"] == {"lmstudio": False}
    assert config.load()["providers"] == {"lmstudio": False}


def test_invalid_config_update_does_not_overwrite_the_store(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    before = config.load()

    with client:
        payload = client.get("/v1/admin/config", headers=_auth(token)).json()["config"]
        payload["openai"]["request_timeout_seconds"] = -1
        response = client.put("/v1/admin/config", headers=_auth(token), json=payload)

    assert response.status_code == 422
    assert response.json()["error"]["code"] == "invalid_request"
    assert config.load() == before


def test_a_partial_config_update_keeps_every_other_setting(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["openai"]["request_timeout_seconds"] = 123.0
    config.save(document)

    with client:
        updated = client.put(
            "/v1/admin/config", headers=_auth(token), json={"service_name": "renamed"}
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert updated.status_code == 200
    stored = config.load()
    assert stored["service_name"] == "renamed"
    assert stored["openai"]["request_timeout_seconds"] == 123.0
    assert after["config"]["openai"]["request_timeout_seconds"] == 123.0


def test_admin_config_update_logs_the_acting_key(tmp_path, caplog):
    client, token, _, _ = _admin_client(tmp_path)
    caplog.set_level(logging.INFO, logger="inference.api.routes")

    with client:
        response = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"service_name": "renamed"},
        )

    assert response.status_code == 200
    record = next(
        item
        for item in caplog.records
        if item.getMessage() == "Runtime configuration updated through the admin API"
    )
    assert record.actor_name == "test"
    assert record.actor_key_id
    assert record.actor_anonymous is False
    assert record.changed_settings == ["service_name"]


def test_an_authentication_failure_logs_the_peer_not_the_token(tmp_path, caplog):
    client, _, _, _ = _admin_client(tmp_path)
    caplog.set_level(logging.WARNING, logger="inference.api.dependencies")

    with client:
        response = client.get(
            "/v1/providers",
            headers={"Authorization": "Bearer not-a-real-token"},
        )

    assert response.status_code == 401
    record = next(
        item
        for item in caplog.records
        if item.getMessage() == "API key authentication failed"
    )
    assert record.peer
    assert "not-a-real-token" not in caplog.text


def test_a_nested_config_update_logs_the_exact_setting(tmp_path, caplog):
    client, token, _, _ = _admin_client(tmp_path)
    caplog.set_level(logging.INFO, logger="inference.api.routes")

    with client:
        response = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"openai": {"display_name": "Renamed"}},
        )

    assert response.status_code == 200
    record = next(
        item
        for item in caplog.records
        if item.getMessage() == "Runtime configuration updated through the admin API"
    )
    assert record.changed_settings == ["openai.display_name"]


def test_admin_key_revocation_logs_the_acting_key(tmp_path, caplog):
    client, token, keys, _ = _admin_client(tmp_path)
    record, _ = keys.create(name="reader", scopes=(ApiScope.READ,))
    caplog.set_level(logging.INFO, logger="inference.api.routes")

    with client:
        response = client.delete(f"/v1/admin/keys/{record.key_id}", headers=_auth(token))

    assert response.status_code == 204
    log = next(
        item for item in caplog.records if item.getMessage() == "API key revoked"
    )
    assert log.actor_name == "test"
    assert log.target_key_id == record.key_id


def test_admin_key_creation_logs_the_acting_key(tmp_path, caplog):
    client, token, _, _ = _admin_client(tmp_path)
    caplog.set_level(logging.INFO, logger="inference.api.routes")

    with client:
        response = client.post(
            "/v1/admin/keys",
            headers=_auth(token),
            json={"name": "reader", "scopes": ["read"]},
        )

    assert response.status_code == 201
    record = next(
        item
        for item in caplog.records
        if item.getMessage() == "API key created"
    )
    assert record.actor_name == "test"
    assert record.target_key_id == response.json()["key_id"]
