from __future__ import annotations

import json
import logging

import pytest

from inference.configuration.runtime import (
    CONFIG_DOCUMENT_VERSION,
    load_runtime_settings,
    runtime_document,
    with_config_version,
)
from inference.configuration.settings import OpenAISettings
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


def test_an_environment_only_secret_is_masked_but_never_persisted_by_a_round_trip(
    tmp_path,
):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    base_settings = _secure_settings(tmp_path)
    stored = runtime_document(base_settings)
    del stored["openai"]
    config.save(with_config_version(stored))
    settings = _secure_settings(
        tmp_path,
        openai=OpenAISettings(_env_file=None, enabled=True, api_key="env-only-secret"),
    )
    app = create_app(settings, [MockProvider()], config_store=config, api_keys=keys)

    with TestClient(app) as client:
        before = client.get("/v1/admin/config", headers=_auth(token)).json()
        echoed = before["config"]
        updated = client.put(
            "/v1/admin/config", headers=_auth(token), json=echoed
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert before["config"]["openai"]["api_key"] == REDACTED_SECRET
    assert "openai.api_key" not in before["redacted_fields"]
    assert not after["redacted_fields"]
    assert updated.status_code == 200
    assert after["config"]["openai"]["api_key"] == REDACTED_SECRET
    stored = config.load()
    assert "api_key" not in stored.get("openai", {})
    assert "env-only-secret" not in str(stored)
    effective, _ = load_runtime_settings(settings, config)
    assert effective.openai.api_key == "env-only-secret"


def test_the_first_runtime_document_does_not_seed_environment_secrets(tmp_path):
    database = _database(tmp_path)
    config = RuntimeConfigStore(database)
    settings = _secure_settings(
        tmp_path,
        openai=OpenAISettings(_env_file=None, enabled=True, api_key="env-only-secret"),
    )

    effective, _ = load_runtime_settings(settings, config)

    assert effective.openai.api_key == "env-only-secret"
    assert "api_key" not in config.load().get("openai", {})
    assert "env-only-secret" not in str(config.load())


def test_the_first_runtime_document_is_validated_before_save(tmp_path, monkeypatch):
    database = _database(tmp_path)
    config = RuntimeConfigStore(database)
    settings = _secure_settings(tmp_path)

    def fail(*args, **kwargs):
        raise ConfigurationError("invalid seed", details={"setting": "probe"})

    monkeypatch.setattr(
        "inference.configuration.runtime.runtime_settings_from_document", fail
    )

    with pytest.raises(ConfigurationError):
        load_runtime_settings(settings, config)

    assert config.load() is None


def test_a_stored_provider_key_is_dropped_on_load_and_the_environment_key_wins(
    tmp_path, caplog
):
    database = _database(tmp_path)
    config = RuntimeConfigStore(database)
    caplog.set_level(logging.INFO, logger="inference.configuration.runtime")
    _store_raw_config(
        database,
        {
            "config_version": 5,
            "openai": {"api_key": "stored-openai-key"},
        },
    )
    settings = _secure_settings(
        tmp_path,
        openai=OpenAISettings(_env_file=None, enabled=True, api_key="env-key"),
    )

    effective, document = load_runtime_settings(settings, config)

    stored = config.load()
    assert document == stored
    assert stored["config_version"] == CONFIG_DOCUMENT_VERSION
    assert "api_key" not in stored["openai"]
    assert "stored-openai-key" not in str(stored)
    assert "stored-openai-key" not in caplog.text
    assert effective.openai.api_key == "env-key"


def test_a_current_document_with_a_stray_provider_key_is_sanitized_on_load(tmp_path):
    database = _database(tmp_path)
    config = RuntimeConfigStore(database)
    _store_raw_config(
        database,
        {
            "config_version": CONFIG_DOCUMENT_VERSION,
            "service_name": "stored",
            "openai": {"api_key": "stray-secret"},
        },
    )

    effective, document = load_runtime_settings(
        make_settings(database_path=str(tmp_path / "inference.db")), config
    )

    stored = config.load()
    assert document == stored
    assert stored["service_name"] == "stored"
    assert "api_key" not in stored.get("openai", {})
    assert "stray-secret" not in str(stored)
    assert effective.openai.api_key is None


def test_a_non_lifespan_stray_key_is_ignored_and_removed_on_update(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["openai"]["api_key"] = "stray-secret"
    _store_raw_config(_database(tmp_path), document)

    with client:
        before = client.get("/v1/admin/config", headers=_auth(token)).json()
        updated = client.put(
            "/v1/admin/config", headers=_auth(token), json={}
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert before["config"]["openai"]["api_key"] == REDACTED_SECRET
    assert before["redacted_fields"] == ["openai.api_key"]
    assert before["restart_required"] is False
    assert "stray-secret" not in json.dumps(before)
    assert updated.status_code == 200
    assert updated.json()["restart_required"] is False
    stored = config.load()
    assert "api_key" not in stored.get("openai", {})
    assert "stray-secret" not in json.dumps(stored)
    assert after["config"]["openai"]["api_key"] is None
    assert after["redacted_fields"] == []


def test_an_invalid_environment_variable_does_not_seed_runtime_config(
    tmp_path, monkeypatch
):
    database_path = tmp_path / "inference.db"
    settings = make_settings(
        database_path=str(database_path),
        openai=OpenAISettings(_env_file=None, api_key="env-secret"),
    )
    monkeypatch.setenv("INFERENCE_AUTO_LOAD_MODELS", "true")
    app = create_app(settings, [MockProvider()], enable_database=True)

    with pytest.raises(ConfigurationError) as excinfo:
        with TestClient(app):
            pass

    assert excinfo.value.details["setting"] == "INFERENCE_AUTO_LOAD_MODELS"
    assert not database_path.exists()
    assert "env-secret" not in str(excinfo.value.details)


def test_non_placeholder_provider_keys_are_rejected_without_being_logged(
    tmp_path, caplog
):
    client, token, _, config = _admin_client(tmp_path)
    before = config.load()
    caplog.set_level(logging.INFO, logger="inference.api.routes")

    with client:
        response = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"openai": {"api_key": "sk-new-secret"}},
        )

    assert response.status_code == 400
    body = response.json()
    assert body["error"]["code"] == "invalid_request"
    assert body["error"]["details"]["setting"] == "openai.api_key"
    assert "sk-new-secret" not in response.text
    assert "sk-new-secret" not in caplog.text
    assert config.load() == before


def test_a_null_secret_update_removes_a_legacy_stored_secret(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["openai"]["api_key"] = "stored-secret"
    _store_raw_config(_database(tmp_path), document)

    with client:
        before = client.get("/v1/admin/config", headers=_auth(token)).json()
        updated = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"openai": {"api_key": None}},
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert before["config"]["openai"]["api_key"] == REDACTED_SECRET
    assert "openai.api_key" in before["redacted_fields"]
    assert updated.status_code == 200
    stored = config.load()
    assert "api_key" not in stored["openai"]
    assert "stored-secret" not in str(stored)
    assert after["config"]["openai"]["api_key"] is None
    assert "openai.api_key" not in after["redacted_fields"]


def test_a_partial_config_update_removes_a_legacy_stored_secret(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["openai"]["api_key"] = "keep-me"
    _store_raw_config(_database(tmp_path), document)

    with client:
        client.put(
            "/v1/admin/config", headers=_auth(token), json={"service_name": "renamed"}
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    stored = config.load()
    assert "api_key" not in stored["openai"]
    assert "keep-me" not in str(stored)
    assert after["config"]["openai"]["api_key"] is None


def test_a_partial_config_update_rejects_an_unknown_setting(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    before = config.load()

    with client:
        response = client.put(
            "/v1/admin/config", headers=_auth(token), json={"service_nam": "typo"}
        )

    assert response.status_code == 422
    assert config.load() == before


def test_a_partial_section_update_keeps_the_other_fields_of_that_section(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["openai"].update(
        {
            "api_key": "keep-me",
            "base_url": "http://127.0.0.1:8000",
            "display_name": "Custom",
            "enabled": False,
        }
    )
    _store_raw_config(_database(tmp_path), document)

    with client:
        updated = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"openai": {"display_name": "Renamed"}},
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert updated.status_code == 200
    stored = config.load()["openai"]
    assert stored["display_name"] == "Renamed"
    # One supplied field must not reset its siblings or keep a legacy secret.
    assert "api_key" not in stored
    assert "keep-me" not in str(stored)
    assert stored["base_url"] == "http://127.0.0.1:8000"
    assert stored["enabled"] is False
    assert after["config"]["openai"]["api_key"] is None


def test_a_price_book_entry_is_removed_by_sending_the_map_without_it(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["pricing"]["models"] = {
        "openai:a": {"input_per_million_tokens": 1.0},
        "openai:b": {"input_per_million_tokens": 2.0},
    }
    config.save(document)

    with client:
        updated = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"pricing": {"models": {"openai:a": {"input_per_million_tokens": 1.0}}}},
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert updated.status_code == 200
    # A free-form map is replaced whole, so the entry that was left out is gone.
    assert set(config.load()["pricing"]["models"]) == {"openai:a"}
    assert set(after["config"]["pricing"]["models"]) == {"openai:a"}


def test_an_unknown_key_in_a_price_entry_is_rejected(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    before = config.load()

    with client:
        response = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={
                "pricing": {
                    "models": {"openai:x": {"input_per_milliion_tokens": 9.0}}
                }
            },
        )

    # A typo must not rewrite the entry from defaults, which would read as free.
    assert response.status_code == 422
    assert "pricing.models[openai:x].input_per_milliion_tokens" in response.text
    assert config.load() == before


def test_a_price_entry_is_replaced_as_sent(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["pricing"]["models"] = {
        "openai:x": {"input_per_million_tokens": 1.0, "output_per_million_tokens": 2.0}
    }
    config.save(document)

    with client:
        updated = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"pricing": {"models": {"openai:x": {"input_per_million_tokens": 3.0}}}},
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert updated.status_code == 200
    # The map is replaced whole, so the entry is what was sent: the unset price is
    # its default rather than the previous value, which is stated in the docs.
    entry = config.load()["pricing"]["models"]["openai:x"]
    assert entry == {"input_per_million_tokens": 3.0, "output_per_million_tokens": 0.0}
    assert after["config"]["pricing"]["models"]["openai:x"] == entry


def test_a_partial_section_update_keeps_the_environment_value_it_never_stored(tmp_path):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    settings = _secure_settings(tmp_path)
    stored = runtime_document(settings)
    del stored["openai"]
    config.save(with_config_version(stored))
    app = create_app(settings, [MockProvider()], config_store=config, api_keys=keys)

    with TestClient(app) as client:
        updated = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"openai": {"request_timeout_seconds": 12.5}},
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert updated.status_code == 200
    # The section was never stored, so its other fields still come from the env.
    assert after["config"]["openai"]["enabled"] is False
    assert after["config"]["openai"]["request_timeout_seconds"] == 12.5


def test_an_unknown_nested_setting_is_rejected(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    before = config.load()

    with client:
        response = client.put(
            "/v1/admin/config", headers=_auth(token), json={"openai": {"nope": 1}}
        )

    # A typo inside a provider section must not look like a successful save.
    assert response.status_code == 422
    assert "openai.nope" in response.text
    assert config.load() == before


def test_clearing_a_setting_with_null_persists_and_the_environment_cannot_restore_it(
    tmp_path,
):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="admin", scopes=(ApiScope.ADMIN,))
    settings = _secure_settings(
        tmp_path,
        openai=OpenAISettings(
            _env_file=None, enabled=False, base_url="http://127.0.0.1:8000"
        ),
    )
    config.save(with_config_version(runtime_document(settings)))
    app = create_app(settings, [MockProvider()], config_store=config, api_keys=keys)

    with TestClient(app) as client:
        before = client.get("/v1/admin/config", headers=_auth(token)).json()
        updated = client.put(
            "/v1/admin/config",
            headers=_auth(token),
            json={"openai": {"base_url": None}},
        )
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert before["config"]["openai"]["base_url"] == "http://127.0.0.1:8000"
    assert before["restart_required"] is False
    assert updated.status_code == 200
    # The environment must not put back a setting the stored document cleared.
    assert config.load()["openai"]["base_url"] is None
    assert after["config"]["openai"]["base_url"] is None
    assert after["restart_required"] is True


def test_an_update_that_changes_nothing_is_not_a_pending_restart(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    before = config.load()

    with client:
        response = client.put("/v1/admin/config", headers=_auth(token), json={})

    assert response.status_code == 200
    assert response.json()["restart_required"] is False
    assert config.load() == before


def test_a_stored_document_the_api_schema_rejects_is_an_invalid_request(tmp_path):
    client, token, _, config = _admin_client(tmp_path)
    document = config.load()
    document["service_name"] = ""
    config.save(document)

    with client:
        response = client.get("/v1/admin/config", headers=_auth(token))

    assert response.status_code == 400
    assert response.json()["error"]["code"] == "invalid_request"
    assert response.json()["error"]["details"]["setting"] == "service_name"


def test_the_admin_config_shows_each_definition_and_never_a_key(
    tmp_path, monkeypatch
):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="test", scopes=(ApiScope.ADMIN,))
    settings = _secure_settings(
        tmp_path, providers={"openai": True}
    )
    config.save(with_config_version(runtime_document(settings)))
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_OPENAI__API_KEY", "sk-definition-secret")
    # No providers are injected, so the app registers them from the catalog.
    app = create_app(settings, config_store=config, api_keys=keys)

    with TestClient(app) as client:
        body = client.get("/v1/admin/config", headers=_auth(token)).json()
        rejected = client.put(
            "/v1/admin/config", headers=_auth(token), json={"integrations": []}
        )

    integrations = {entry["definition_id"]: entry for entry in body["integrations"]}
    # Every inference definition is listed, not only the enabled ones.
    assert {"llamacpp", "openai", "lmstudio"} <= set(integrations)
    assert integrations["openai"]["enabled"] is True
    assert integrations["openai"]["adapter"] == "openai-compatible"
    assert integrations["openai"]["display_name"] == "OpenAI"
    assert integrations["openai"]["locality"] == "cloud"
    assert integrations["openai"]["base_url"] == "https://api.openai.com/v1"
    assert integrations["openai"]["api_key_set"] is True
    # A disabled definition is still part of the report, with its state.
    assert integrations["lmstudio"]["enabled"] is False
    # The value is never returned, only the fact that one is set.
    assert "sk-definition-secret" not in str(body)
    # Read-only: the section is not in the writable document.
    assert "integrations" not in body["config"]
    assert rejected.status_code == 422


def test_the_admin_config_reports_media_credentials_without_a_key(
    tmp_path, monkeypatch
):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="test", scopes=(ApiScope.ADMIN,))
    settings = _secure_settings(tmp_path)
    config.save(with_config_version(runtime_document(settings)))
    monkeypatch.delenv("DEEPGRAM_API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN", raising=False)
    monkeypatch.setenv(
        "INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", "dg-definition-secret"
    )
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY", "images-secret")
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_TOGETHER_IMAGES__API_KEY", raising=False)
    app = create_app(settings, config_store=config, api_keys=keys)

    with TestClient(app) as client:
        body = client.get("/v1/admin/config", headers=_auth(token)).json()

    media = {entry["definition_id"]: entry for entry in body["media_integrations"]}
    assert media["deepgram-aura-2"] == {
        "definition_id": "deepgram-aura-2",
        "adapter": "built-in-media",
        "display_name": "Deepgram Aura-2 (hosted)",
        "api_key_set": True,
        "api_key_source": "environment",
        "restart_required": False,
        "warning": None,
        "public_config": [],
    }
    assert media["openai-images"]["api_key_set"] is True
    assert media["openai-images"]["api_key_source"] == "environment"
    assert media["together-images"]["api_key_set"] is False
    assert media["together-images"]["api_key_source"] == "unset"
    # Unkeyed media definitions are not part of the credential report.
    assert "fake-image" not in media
    assert "dg-definition-secret" not in str(body)
    assert "images-secret" not in str(body)
    assert "media_integrations" not in body["config"]


def test_the_admin_config_ignores_the_removed_deepgram_fallback(tmp_path, monkeypatch):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="test", scopes=(ApiScope.ADMIN,))
    settings = _secure_settings(tmp_path)
    config.save(with_config_version(runtime_document(settings)))
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN", raising=False)
    monkeypatch.setenv("DEEPGRAM_API_KEY", "old-deepgram-secret")
    app = create_app(settings, config_store=config, api_keys=keys)

    with TestClient(app) as client:
        body = client.get("/v1/admin/config", headers=_auth(token)).json()

    media = {entry["definition_id"]: entry for entry in body["media_integrations"]}
    assert media["deepgram-aura-2"]["api_key_set"] is False
    assert media["deepgram-aura-2"]["api_key_source"] == "unset"
    assert "old-deepgram-secret" not in str(body)


def test_the_admin_config_says_when_no_definition_was_resolved(tmp_path):
    # Injected providers bypass the catalog, so there are no definition settings
    # to report. Null says so; an empty list would look like "no definitions".
    client, token, _, _ = _admin_client(tmp_path)

    with client:
        body = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert body["integrations"] is None


def test_an_unchanged_round_trip_leaves_no_restart_pending(tmp_path):
    client, token, _, _ = _admin_client(tmp_path)

    with client:
        current = client.get("/v1/admin/config", headers=_auth(token)).json()["config"]
        client.put("/v1/admin/config", headers=_auth(token), json=current)
        after = client.get("/v1/admin/config", headers=_auth(token)).json()

    assert after["config"] == current
    assert after["restart_required"] is False
