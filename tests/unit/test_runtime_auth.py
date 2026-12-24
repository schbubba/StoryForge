from __future__ import annotations

import re

import pytest
from fastapi.routing import APIRoute
from starlette.routing import Route

from inference.contracts.exceptions import ConfigurationError
from inference.main import create_app
from inference.storage.keys import (
    ApiKeyStore,
    ApiScope,
    hash_token,
    key_id_for_hash,
)
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings
from tests.unit._m8_security_support import (
    _admin_client,
    _auth,
    _database,
    _secure_settings,
)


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


PUBLIC_ROUTES = frozenset({"/v1/health"})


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
