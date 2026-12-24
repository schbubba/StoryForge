from __future__ import annotations

import shutil
import socket
import subprocess
import threading
import time

import httpx
import pytest

from inference.contracts.exceptions import ConfigurationError
from inference.main import (
    _host_header_is_loopback,
    _is_loopback_bind,
    _is_loopback_peer,
    _require_authenticated_bind,
    create_app,
)
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings
from tests.unit._m8_security_support import (
    _auth,
    _secure_settings,
)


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
