from __future__ import annotations

import json
import logging
import re
import shutil
import socket
import subprocess
import threading
import time
from pathlib import Path

import httpx
import pytest
from fastapi.routing import APIRoute
from starlette.routing import Route

from inference.configuration.runtime import (
    CONFIG_DOCUMENT_VERSION,
    load_runtime_settings,
    migrate_runtime_document,
    runtime_document,
    runtime_settings_from_document,
    with_config_version,
)
from inference.configuration.settings import OpenAISettings, ServiceSettings
from inference.contracts.exceptions import ConfigurationError
from inference.main import (
    _host_header_is_loopback,
    _is_loopback_bind,
    _is_loopback_peer,
    _require_authenticated_bind,
    create_app,
)
from inference.storage.config import (
    REDACTED_SECRET,
    RuntimeConfigStore,
    remove_runtime_secrets,
)
from inference.storage.database import Database
from inference.storage.keys import (
    ApiKeyStore,
    ApiScope,
    hash_token,
    key_id_for_hash,
)
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient as TestClient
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


def _store_raw_config(database: Database, document: dict) -> None:
    """Write a legacy row directly, bypassing the store's secret stripping."""
    with database.connect() as connection:
        connection.execute(
            """
            INSERT INTO runtime_config (id, document, updated_at)
            VALUES (1, ?, '2026-01-01T00:00:00+00:00')
            ON CONFLICT (id) DO UPDATE SET
                document = excluded.document,
                updated_at = excluded.updated_at
            """,
            (json.dumps(document, separators=(",", ":"), sort_keys=True),),
        )
        connection.commit()


def _admin_client(
    tmp_path: Path, *, scopes: tuple[ApiScope, ...] = (ApiScope.ADMIN,)
) -> tuple[TestClient, str, ApiKeyStore, RuntimeConfigStore]:
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="test", scopes=scopes)
    settings = _secure_settings(tmp_path)
    config.save(
        with_config_version(remove_runtime_secrets(runtime_document(settings)))
    )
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


def test_non_loopback_bind_without_authentication_is_refused():
    settings = make_settings(host="0.0.0.0")
    app = create_app(settings, [MockProvider()], enable_database=False)

    with pytest.raises(ConfigurationError) as excinfo:
        with TestClient(app):
            pass

    assert excinfo.value.details["setting"] == "host"
    assert excinfo.value.details["environment_variable"] == "INFERENCE_AUTH_ENABLED"
    assert "INFERENCE_AUTH_ENABLED" in excinfo.value.message


def test_a_hostname_bind_without_authentication_is_refused():
    settings = make_settings(host="desktop-pc55ngl")
    app = create_app(settings, [MockProvider()], enable_database=False)

    with pytest.raises(ConfigurationError) as excinfo:
        with TestClient(app):
            pass

    assert excinfo.value.details["setting"] == "host"


def test_main_passes_configured_tls_to_uvicorn(monkeypatch, tmp_path):
    cert = tmp_path / "cert.pem"
    key = tmp_path / "key.pem"
    cert.write_text("certificate", encoding="utf-8")
    key.write_text("key", encoding="utf-8")
    settings = _secure_settings(tmp_path, tls_certfile=cert, tls_keyfile=key)
    captured: dict[str, object] = {}

    monkeypatch.setattr("inference.main.ServiceSettings", lambda: settings)
    monkeypatch.setattr(
        "uvicorn.run", lambda *args, **kwargs: captured.update(kwargs)
    )

    from inference.main import main

    main()

    assert captured["ssl_certfile"] == str(cert)
    assert captured["ssl_keyfile"] == str(key)


def test_tls_serves_https_and_rejects_plain_http(tmp_path):
    import uvicorn

    openssl = shutil.which("openssl")
    if openssl is None:
        pytest.skip("openssl is required to generate a test certificate")
    cert = tmp_path / "cert.pem"
    key = tmp_path / "key.pem"
    subprocess.run(
        [
            openssl,
            "req",
            "-x509",
            "-newkey",
            "rsa:2048",
            "-nodes",
            "-keyout",
            str(key),
            "-out",
            str(cert),
            "-days",
            "1",
            "-subj",
            "/CN=127.0.0.1",
        ],
        check=True,
        capture_output=True,
        text=True,
    )
    settings = _secure_settings(
        tmp_path,
        tls_certfile=cert,
        tls_keyfile=key,
        auth_bootstrap_token="bootstrap-token-1234",
    )
    app = create_app(settings, [MockProvider()], enable_database=True)
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]
    server = uvicorn.Server(
        uvicorn.Config(
            app,
            host="127.0.0.1",
            port=port,
            log_level="error",
            ssl_certfile=str(cert),
            ssl_keyfile=str(key),
        )
    )
    thread = threading.Thread(target=server.run, daemon=True)
    thread.start()
    try:
        deadline = time.monotonic() + 10
        while not server.started and time.monotonic() < deadline:
            time.sleep(0.05)
        assert server.started

        secure = httpx.get(
            f"https://127.0.0.1:{port}/v1/health",
            verify=False,
            timeout=5,
        )
        assert secure.status_code == 200
        with pytest.raises(httpx.HTTPError):
            httpx.get(f"http://127.0.0.1:{port}/v1/health", timeout=2)
    finally:
        server.should_exit = True
        thread.join(timeout=10)
        assert not thread.is_alive()


def test_non_loopback_tls_bind_is_accepted(tmp_path):
    cert = tmp_path / "cert.pem"
    key = tmp_path / "key.pem"
    cert.write_text("certificate", encoding="utf-8")
    key.write_text("key", encoding="utf-8")
    settings = _secure_settings(
        tmp_path, host="0.0.0.0", tls_certfile=cert, tls_keyfile=key
    )

    _require_authenticated_bind(settings)


def test_non_loopback_bind_without_tls_is_refused(tmp_path):
    settings = _secure_settings(
        tmp_path, host="0.0.0.0", auth_bootstrap_token="bootstrap-token-1234"
    )
    app = create_app(settings, [MockProvider()], enable_database=True)

    with pytest.raises(ConfigurationError) as excinfo:
        with TestClient(app):
            pass

    assert "TLS" in excinfo.value.message
    assert excinfo.value.details["environment_variable"] == "INFERENCE_TLS_CERTFILE"


def test_non_loopback_bind_with_authentication_starts_and_requires_a_key(tmp_path):
    settings = _secure_settings(
        tmp_path,
        host="0.0.0.0",
        auth_bootstrap_token="bootstrap-token-1234",
        trust_proxy_tls=True,
    )
    app = create_app(settings, [MockProvider()], enable_database=True)

    with TestClient(app) as client:
        assert client.get("/v1/providers").status_code == 401
        authorized = client.get("/v1/providers", headers=_auth("bootstrap-token-1234"))

    assert authorized.status_code == 200


@pytest.mark.asyncio
async def test_an_authenticated_remote_client_reaches_the_route(tmp_path):
    settings = _secure_settings(
        tmp_path, auth_bootstrap_token="bootstrap-token-1234"
    )
    app = create_app(settings, [MockProvider()], enable_database=True)
    transport = httpx.ASGITransport(app=app, client=("203.0.113.5", 4321))

    async with app.router.lifespan_context(app):
        async with httpx.AsyncClient(
            transport=transport, base_url="http://test"
        ) as client:
            response = await client.get("/v1/providers")

    # The guard let it through; the key check is what answers.
    assert response.status_code == 401


@pytest.mark.asyncio
async def test_a_remote_client_is_refused_while_authentication_is_off():
    # The launcher picks the real bind address, so the app also has to judge the
    # client it is actually serving.
    app = create_app(make_settings(), [MockProvider()], enable_database=False)
    transport = httpx.ASGITransport(app=app, client=("203.0.113.5", 4321))

    async with httpx.AsyncClient(transport=transport, base_url="http://test") as client:
        response = await client.get("/v1/providers")

    assert response.status_code == 403
    assert response.json()["error"]["code"] == "forbidden"


@pytest.mark.asyncio
async def test_a_foreign_host_header_is_refused_for_a_loopback_peer():
    # DNS rebinding makes the browser a loopback peer; the Host it keeps sending
    # is the attacker's name, so that name is what has to be refused.
    app = create_app(make_settings(), [MockProvider()], enable_database=False)
    transport = httpx.ASGITransport(app=app, client=("127.0.0.1", 4321))

    async with httpx.AsyncClient(transport=transport, base_url="http://test") as client:
        response = await client.get(
            "/v1/providers", headers={"host": "attacker.example:8080"}
        )

    assert response.status_code == 400
    assert response.json()["error"]["code"] == "invalid_host"


@pytest.mark.asyncio
async def test_a_loopback_host_header_is_accepted_in_its_forms():
    app = create_app(make_settings(), [MockProvider()], enable_database=False)
    transport = httpx.ASGITransport(app=app, client=("127.0.0.1", 4321))

    async with app.router.lifespan_context(app):
        async with httpx.AsyncClient(
            transport=transport, base_url="http://test"
        ) as client:
            statuses = [
                (
                    await client.get("/v1/providers", headers={"host": host})
                ).status_code
                for host in (
                    "127.0.0.1:8080",
                    "localhost:8080",
                    "[::1]:8080",
                    "localhost.",
                )
            ]

    assert statuses == [200, 200, 200, 200]


@pytest.mark.asyncio
async def test_an_authenticated_service_keeps_a_proxy_host_working(tmp_path):
    # With authentication on, the key gate protects every sensitive route, and a
    # TLS proxy may present its own name. The Host rule stays with auth off.
    settings = _secure_settings(tmp_path, auth_bootstrap_token="bootstrap-token-1234")
    app = create_app(settings, [MockProvider()], enable_database=True)
    transport = httpx.ASGITransport(app=app, client=("127.0.0.1", 4321))

    async with app.router.lifespan_context(app):
        async with httpx.AsyncClient(
            transport=transport, base_url="http://test"
        ) as client:
            response = await client.get(
                "/v1/providers", headers={"host": "proxy.example"}
            )

    assert response.status_code == 401


def test_a_host_header_is_local_only_for_a_loopback_name():
    assert _host_header_is_loopback("127.0.0.1:8080") is True
    assert _host_header_is_loopback("localhost") is True
    assert _host_header_is_loopback("[::1]:9") is True
    assert _host_header_is_loopback("localhost.") is True
    assert _host_header_is_loopback("attacker.example:8080") is False
    assert _host_header_is_loopback("127.0.0.1.attacker.example") is False
    assert _host_header_is_loopback("user@127.0.0.1") is False
    assert _host_header_is_loopback("127.0.0.1/anything") is False
    assert _host_header_is_loopback("127.0.0.1:abc") is False
    assert _host_header_is_loopback("127.0.0.1:999999") is False
    assert _host_header_is_loopback("127.0.0.1:") is False
    assert _host_header_is_loopback("") is False
    assert _host_header_is_loopback(None) is False


def test_the_host_rule_does_not_depend_on_the_peer_address():
    # A proxy can rewrite the peer address, so a foreign Host is refused even
    # when the transport reports a name rather than an IP.
    app = create_app(make_settings(), [MockProvider()], enable_database=False)

    with TestClient(app, base_url="http://attacker.example") as client:
        response = client.get("/v1/providers")

    assert response.status_code == 400
    assert response.json()["error"]["code"] == "invalid_host"


def test_a_bind_is_only_local_when_it_is_proven_loopback():
    assert _is_loopback_bind("127.0.0.1") is True
    assert _is_loopback_bind("127.0.0.2") is True
    assert _is_loopback_bind("::1") is True
    assert _is_loopback_bind("localhost") is True
    assert _is_loopback_bind("0.0.0.0") is False
    assert _is_loopback_bind("::") is False
    # A machine's own LAN name binds a network interface; unknown is not local.
    assert _is_loopback_bind("desktop-pc55ngl") is False
    assert _is_loopback_bind("") is False
    assert _is_loopback_bind(None) is False


def test_a_peer_is_local_when_it_cannot_come_from_the_network():
    assert _is_loopback_peer("127.0.0.1") is True
    assert _is_loopback_peer("::ffff:127.0.0.1") is True
    assert _is_loopback_peer("203.0.113.5") is False
    # A unix socket is a filesystem path and the test client only has a name.
    assert _is_loopback_peer(None) is True
    assert _is_loopback_peer("testclient") is True


def test_loopback_bind_keeps_anonymous_access_without_auth():
    app = create_app(make_settings(), [MockProvider()], enable_database=False)

    with TestClient(app) as client:
        assert client.get("/v1/providers").status_code == 200


def test_an_inference_key_cannot_call_runtime_admin_routes(tmp_path):
    client, inference_token, keys, config = _admin_client(
        tmp_path, scopes=(ApiScope.INFERENCE,)
    )
    _, admin_token = keys.create(name="separate-admin", scopes=(ApiScope.ADMIN,))

    with client:
        denied = client.get("/v1/admin/config", headers=_auth(inference_token))
        assert denied.status_code == 403
        assert denied.json()["error"]["code"] == "forbidden"

        allowed = client.get("/v1/admin/config", headers=_auth(admin_token))
        assert allowed.status_code == 200


def test_health_stays_public_when_auth_is_enabled(tmp_path):
    client, _, _, _ = _admin_client(tmp_path)
    with client:
        response = client.get("/v1/health")

    assert response.status_code == 200


#: The only route a request may reach without a key. The docs routes exist only
#: while authentication is off, and are checked by their own tests. A new public
#: route has to be added here on purpose, and the sweep below then proves it
#: declares no scope and answers anonymously.
PUBLIC_ROUTES = frozenset({"/v1/health"})

#: Served by Starlette, not as ``APIRoute``, and absent when auth is on.
DOC_ROUTES = frozenset({"/v1/docs", "/v1/openapi.json", "/v1/redoc"})


def _served_api_routes(
    routes, prefix: str = ""
) -> list[tuple[str, APIRoute | Route]]:
    """Every served route, API or plain, with the path it is served under.

    FastAPI keeps an included router nested: its ``original_router`` holds the
    routes and ``include_context`` holds the prefix they are mounted under. The
    walk is recursive so a router that includes another router cannot hide its
    routes from the sweep, and the test compares the result with the published
    OpenAPI paths so a shape change fails instead of sweeping nothing. A plain
    Starlette route is collected too, so it cannot hide from the scope check.
    """
    served: list[tuple[str, APIRoute | Route]] = []
    for route in routes:
        inner = getattr(route, "original_router", None)
        if inner is not None:
            mounted = getattr(getattr(route, "include_context", None), "prefix", "")
            served.extend(_served_api_routes(inner.routes, prefix + mounted))
        elif isinstance(route, (APIRoute, Route)):
            served.append((prefix + route.path, route))
        else:
            # A mounted app holds its own routes and its own path prefix; a plain
            # route holds neither.
            children = getattr(route, "routes", None)
            if children:
                served.extend(_served_api_routes(children, prefix + route.path))
    return served


def _published(path: str) -> str:
    """A route path as OpenAPI writes it: a ``:path`` converter is dropped."""
    return re.sub(r":path\}", "}", path)


def _declared_scopes(route: APIRoute) -> tuple[ApiScope, ...]:
    """Every scope a route's own ``require_scope`` dependencies ask for."""
    scopes: list[ApiScope] = []
    pending = list(route.dependant.dependencies)
    while pending:
        dependency = pending.pop()
        scopes.extend(getattr(dependency.call, "required_scopes", ()))
        pending.extend(dependency.dependencies)
    return tuple(scopes)


def test_every_route_except_health_requires_a_key(tmp_path):
    client, _, _, _ = _admin_client(tmp_path)

    with client:
        routes = _served_api_routes(client.app.router.routes)
        swept = {path for path, _ in routes}
        # The sweep is only worth anything as a whole. Every published path must
        # be in it, so a router shape this walk cannot see fails here instead of
        # leaving routes unaudited. ``{model_id:path}`` is published as
        # ``{model_id}``, hence the normalisation.
        published = {_published(path) for path in client.app.openapi()["paths"]}
        missing = published - {_published(path) for path in swept}
        assert not missing, f"the sweep missed {missing}"
        assert "/v1/health" in swept
        assert all(path.startswith("/v1/") for path in swept)

        for path, route in routes:
            _assert_route_needs_a_key(client, path, route)


def _assert_route_needs_a_key(
    client, path: str, route: APIRoute | Route
) -> None:
    scopes = _declared_scopes(route) if isinstance(route, APIRoute) else ()
    # One placeholder per path parameter: the guard answers before the handler
    # looks the value up, so the value itself does not matter.
    target = re.sub(r"\{[^}]*\}", "sweep-placeholder", path)

    # A plain route has no dependency to declare a scope. It is public only when
    # named here, so a new one fails instead of leaking.
    if not isinstance(route, APIRoute):
        assert path in PUBLIC_ROUTES, (
            f"{path} has no scope rule; add it to PUBLIC_ROUTES on purpose"
        )

    if path in PUBLIC_ROUTES:
        assert not scopes, f"{path} is public but declares {scopes}"
        for method in sorted(route.methods):
            response = client.request(method, target)
            assert response.status_code == 200, f"{method} {path} is not public"
        return

    # A route that declares no scope is authenticated by omission, which is the
    # regression this sweep exists to catch.
    assert scopes, f"{path} declares no scope"
    for method in sorted(route.methods):
        response = client.request(method, target)
        assert response.status_code == 401, (
            f"{method} {target} answered {response.status_code} without a key"
        )
        assert response.json()["error"]["code"] == "unauthorized"


def test_the_sweep_rejects_a_plain_route_without_a_scope(tmp_path):
    client, _, _, _ = _admin_client(tmp_path)
    route = Route("/v1/extra", endpoint=lambda request: None)

    with client, pytest.raises(AssertionError, match="no scope rule"):
        _assert_route_needs_a_key(client, "/v1/extra", route)


def test_docs_routes_are_absent_when_auth_is_on(tmp_path):
    client, _, _, _ = _admin_client(tmp_path)

    with client:
        served = {path for path, _ in _served_api_routes(client.app.router.routes)}
        assert not DOC_ROUTES & served
        for path in sorted(DOC_ROUTES):
            assert client.get(path).status_code == 404


def test_docs_routes_are_served_when_auth_is_off():
    app = create_app(make_settings(), [MockProvider()], enable_database=False)

    with TestClient(app) as client:
        served = {path for path, _ in _served_api_routes(client.app.router.routes)}
        assert DOC_ROUTES <= served
        assert client.get("/v1/openapi.json").status_code == 200
        assert client.get("/v1/docs").status_code == 200
        assert client.get("/v1/redoc").status_code == 200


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


def test_whitespace_only_key_name_is_a_field_validation_error(tmp_path):
    client, token, keys, _ = _admin_client(tmp_path)
    before = len(keys.list())

    with client:
        created = client.post(
            "/v1/admin/keys",
            headers=_auth(token),
            json={"name": "   ", "scopes": ["read"]},
        )
        after = len(keys.list())

    body = created.json()
    assert created.status_code == 422
    assert body["error"]["code"] == "invalid_request"
    assert body["error"]["details"]["errors"][0]["loc"] == ["body", "name"]
    assert after == before


def test_key_name_is_trimmed_before_the_length_check(tmp_path):
    client, token, _, _ = _admin_client(tmp_path)
    name = "  " + "r" * 100 + "  "
    too_long = "  " + "r" * 101 + "  "

    with client:
        created = client.post(
            "/v1/admin/keys",
            headers=_auth(token),
            json={"name": name, "scopes": ["read"]},
        )
        rejected = client.post(
            "/v1/admin/keys",
            headers=_auth(token),
            json={"name": too_long, "scopes": ["read"]},
        )

    assert created.status_code == 201
    assert created.json()["name"] == "r" * 100
    assert rejected.status_code == 422
    assert rejected.json()["error"]["details"]["errors"][0]["loc"] == [
        "body",
        "name",
    ]


def test_a_store_name_failure_is_a_client_error(tmp_path, monkeypatch):
    client, token, keys, _ = _admin_client(tmp_path)

    def fail(*, name, scopes):
        raise ValueError("API key name must not be empty")

    monkeypatch.setattr(keys, "create", fail)
    with client:
        created = client.post(
            "/v1/admin/keys",
            headers=_auth(token),
            json={"name": "reader", "scopes": ["read"]},
        )

    body = created.json()
    assert created.status_code == 400
    assert body["error"]["code"] == "invalid_request"
    # The handler publishes its fixed message, not the store's internal one.
    assert body["error"]["message"] == "The request is invalid"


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


def test_bootstrap_token_is_stored_with_a_slow_salted_hash(tmp_path):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    keys.bootstrap("bootstrap-secret-token")

    with database.connect() as connection:
        stored = connection.execute("SELECT token_hash FROM api_keys").fetchone()[
            "token_hash"
        ]

    # A leaked database must not allow a fast offline guess of a human token.
    assert stored.startswith("pbkdf2_sha256$")
    assert hash_token("bootstrap-secret-token") not in stored
    assert keys.authenticate("bootstrap-secret-token").name == "bootstrap"
    assert keys.authenticate("wrong-bootstrap-token") is None


def test_a_legacy_fast_bootstrap_hash_authenticates_and_upgrades(tmp_path):
    database = _database(tmp_path)
    token = "legacy-bootstrap-token"
    legacy = hash_token(token)
    with database.connect() as connection:
        connection.execute(
            """
            INSERT INTO api_keys (key_id, name, token_hash, scopes, created_at)
            VALUES (?, ?, ?, ?, ?)
            """,
            (
                key_id_for_hash(legacy),
                "bootstrap",
                legacy,
                '["admin"]',
                "2026-12-09T00:00:00+00:00",
            ),
        )
        connection.commit()

    keys = ApiKeyStore(database)
    assert keys.authenticate(token).name == "bootstrap"

    with database.connect() as connection:
        upgraded = connection.execute("SELECT token_hash FROM api_keys").fetchone()[
            "token_hash"
        ]
    assert upgraded.startswith("pbkdf2_sha256$")
    # The same token keeps working after the one-time migration.
    assert keys.authenticate(token).name == "bootstrap"


def test_a_generated_key_stays_on_the_fast_hash_after_authentication(tmp_path):
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    _, token = keys.create(name="reader", scopes=(ApiScope.READ,))

    assert keys.authenticate(token).name == "reader"

    with database.connect() as connection:
        stored = connection.execute("SELECT token_hash FROM api_keys").fetchone()[
            "token_hash"
        ]
    # A generated key is high-entropy: paying the slow KDF on every request for
    # it would be pure cost, so only the bootstrap row may migrate.
    assert stored == hash_token(token)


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
