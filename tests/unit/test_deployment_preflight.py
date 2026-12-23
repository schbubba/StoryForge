from __future__ import annotations

import json
import os
import socket
import subprocess
import sys
import threading
from collections.abc import Iterator
from contextlib import contextmanager
from datetime import UTC, datetime, timedelta
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import rsa
from cryptography.hazmat.primitives.serialization import pkcs12
from cryptography.x509.oid import NameOID

ROOT = Path(__file__).resolve().parents[2]
PREFLIGHT = ROOT / "scripts" / "preflight.py"
SECRET_SENTINEL = "preflight-test-secret-token"
RUNTIME_PAYLOAD = {
    "status": "ok",
    "version": "test-runtime",
    "contract_version": "1.0.0",
    "catalog_hash": "test-catalog",
    "details": {"workflow_step_contract_version": "1.1.0"},
}
AUDIT_PAYLOAD = {"status": "healthy", "service": "storyforge-audit"}


class _Handler(BaseHTTPRequestHandler):
    def do_GET(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        server = self.server
        if getattr(server, "redirect", False):
            self.send_response(302)
            self.send_header("Location", "/elsewhere")
            self.end_headers()
            return
        payload = getattr(server, "payload", None)
        if self.path != "/v1/health" or payload is None:
            self.send_response(404)
            self.end_headers()
            return
        auth = self.headers.get("Authorization")
        if auth:
            server.seen_auth.append(auth)
        body = json.dumps(payload).encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, format: str, *args: Any) -> None:  # noqa: A002
        return


@contextmanager
def health_server(
    payload: dict[str, Any] | None,
    *,
    redirect: bool = False,
) -> Iterator[tuple[str, list[str]]]:
    httpd = ThreadingHTTPServer(("127.0.0.1", 0), _Handler)
    httpd.payload = payload  # type: ignore[attr-defined]
    httpd.redirect = redirect  # type: ignore[attr-defined]
    httpd.seen_auth = []  # type: ignore[attr-defined]
    thread = threading.Thread(target=httpd.serve_forever, daemon=True)
    thread.start()
    try:
        yield f"http://127.0.0.1:{httpd.server_address[1]}", httpd.seen_auth
    finally:
        httpd.shutdown()
        httpd.server_close()
        thread.join(timeout=5)


def _free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def _run(
    *args: str,
    env: dict[str, str] | None = None,
) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(PREFLIGHT), *args],
        capture_output=True,
        text=True,
        check=False,
        env={**os.environ, **(env or {})},
    )


def _write_pfx(path: Path, password: str) -> None:
    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "storyforge.test")])
    now = datetime.now(UTC)
    cert = (
        x509.CertificateBuilder()
        .subject_name(name)
        .issuer_name(name)
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now - timedelta(days=1))
        .not_valid_after(now + timedelta(days=90))
        .sign(key, hashes.SHA256())
    )
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(
        pkcs12.serialize_key_and_certificates(
            b"storyforge.test",
            key,
            cert,
            None,
            serialization.BestAvailableEncryption(password.encode("utf-8")),
        )
    )
    password_path = Path(str(path) + ".password")
    password_path.write_text(password + "\n", encoding="utf-8")
    if os.name != "nt":
        path.chmod(0o600)
        password_path.chmod(0o600)


def _write_pem_pair(directory: Path, name: str, common_name: str) -> tuple[Path, Path]:
    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    subject = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, common_name)])
    now = datetime.now(UTC)
    cert = (
        x509.CertificateBuilder()
        .subject_name(subject)
        .issuer_name(subject)
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now - timedelta(days=1))
        .not_valid_after(now + timedelta(days=90))
        .sign(key, hashes.SHA256())
    )
    directory.mkdir(parents=True, exist_ok=True)
    cert_path = directory / f"{name}.crt"
    key_path = directory / f"{name}.key"
    cert_path.write_bytes(cert.public_bytes(serialization.Encoding.PEM))
    key_path.write_bytes(
        key.private_bytes(
            serialization.Encoding.PEM,
            serialization.PrivateFormat.PKCS8,
            serialization.NoEncryption(),
        )
    )
    if os.name != "nt":
        key_path.chmod(0o600)
    return cert_path, key_path


def test_preflight_passes_local_deployment_and_does_not_print_tokens(
    tmp_path: Path,
) -> None:
    data = tmp_path / "data"
    data.mkdir(mode=0o700)
    with (
        health_server(RUNTIME_PAYLOAD) as (runtime_url, seen_auth),
        health_server(AUDIT_PAYLOAD) as (audit_url, _),
    ):
        (data / "audit-service.json").write_text(
            json.dumps({"url": f"{audit_url}/v1/"}), encoding="utf-8"
        )
        completed = _run(
            "--mode",
            "local",
            "--host",
            "127.0.0.1",
            "--port",
            str(_free_port()),
            "--data-dir",
            str(data),
            "--runtime-url",
            runtime_url,
            env={"STORYFORGE__INFERENCE__BEARERTOKEN": SECRET_SENTINEL},
        )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 0, output
    assert "PASS: runtime contract" in output
    assert "PASS: audit" in output
    assert "PASS: data directory" in output
    assert SECRET_SENTINEL not in output
    assert seen_auth == [f"Bearer {SECRET_SENTINEL}"]


def test_preflight_reports_runtime_contract_mismatch_and_redirects(
    tmp_path: Path,
) -> None:
    bad_contract = {**RUNTIME_PAYLOAD, "contract_version": "2.0.0"}
    with health_server(bad_contract) as (runtime_url, _):
        completed = _run(
            "--mode",
            "local",
            "--port",
            str(_free_port()),
            "--data-dir",
            str(tmp_path / "data"),
            "--runtime-url",
            runtime_url,
            "--skip-audit",
        )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 1
    assert "FAIL: runtime contract" in output
    assert "host requires 1.0.0" in output

    with health_server(None, redirect=True) as (runtime_url, _):
        completed = _run(
            "--mode",
            "local",
            "--port",
            str(_free_port()),
            "--data-dir",
            str(tmp_path / "data"),
            "--runtime-url",
            runtime_url,
            "--skip-audit",
        )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 1
    assert "FAIL: runtime" in output
    assert "redirect" in output.lower()


def test_preflight_rejects_non_loopback_http_and_local_bind(tmp_path: Path) -> None:
    completed = _run(
        "--mode",
        "local",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(tmp_path / "data"),
        "--runtime-url",
        "http://192.0.2.1:8080",
        "--skip-audit",
    )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 1
    assert "FAIL: runtime URL" in output

    completed = _run(
        "--mode",
        "local",
        "--host",
        "0.0.0.0",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(tmp_path / "data"),
        "--skip-runtime",
        "--skip-audit",
    )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 1
    assert "FAIL: bind" in output


def test_preflight_detects_bind_conflict_and_warns_all_interfaces(tmp_path: Path) -> None:
    data = tmp_path / "data"
    data.mkdir()
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        port = int(listener.getsockname()[1])
        completed = _run(
            "--mode",
            "local",
            "--host",
            "127.0.0.1",
            "--port",
            str(port),
            "--data-dir",
            str(data),
            "--skip-runtime",
            "--skip-audit",
        )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 1
    assert "FAIL: bind" in output

    completed = _run(
        "--mode",
        "network",
        "--host",
        "0.0.0.0",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data),
        "--create-cert",
        "--skip-runtime",
        "--skip-audit",
    )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 0, output
    assert "WARN: bind" in output
    assert "every interface" in output


def test_preflight_checks_data_directory_permissions_and_disk_space(
    tmp_path: Path,
) -> None:
    data_file = tmp_path / "not-a-directory"
    data_file.write_text("data", encoding="utf-8")
    completed = _run(
        "--mode",
        "local",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data_file),
        "--skip-runtime",
        "--skip-audit",
    )
    assert completed.returncode == 1
    assert "FAIL: data directory" in completed.stdout

    data = tmp_path / "data"
    data.mkdir()
    if os.name != "nt":
        data.chmod(0o755)
    completed = _run(
        "--mode",
        "local",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data),
        "--skip-runtime",
        "--skip-audit",
    )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 0, output
    if os.name != "nt":
        assert "WARN: data directory permissions" in output

    completed = _run(
        "--mode",
        "local",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data),
        "--min-free-mb",
        "999999999",
        "--skip-runtime",
        "--skip-audit",
    )
    assert completed.returncode == 1
    assert "FAIL: disk space" in completed.stdout


def test_preflight_validates_host_pfx_and_runtime_tls_pair(tmp_path: Path) -> None:
    data = tmp_path / "data"
    data.mkdir(mode=0o700)
    pfx = data / "certs" / "host.pfx"
    _write_pfx(pfx, "correct-password")
    completed = _run(
        "--mode",
        "network",
        "--host",
        "127.0.0.1",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data),
        "--skip-runtime",
        "--skip-audit",
    )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 0, output
    assert "PASS: host certificate" in output
    assert "correct-password" not in output

    Path(str(pfx) + ".password").write_text("wrong-password\n", encoding="utf-8")
    completed = _run(
        "--mode",
        "network",
        "--host",
        "127.0.0.1",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data),
        "--skip-runtime",
        "--skip-audit",
    )
    assert completed.returncode == 1
    assert "FAIL: host certificate" in completed.stdout

    cert_one, _key_one = _write_pem_pair(tmp_path / "tls", "one", "one.test")
    _cert_two, key_two = _write_pem_pair(tmp_path / "tls", "two", "two.test")
    completed = _run(
        "--mode",
        "local",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data),
        "--runtime-tls-cert",
        str(cert_one),
        "--runtime-tls-key",
        str(key_two),
        "--skip-runtime",
        "--skip-audit",
    )
    assert completed.returncode == 1
    assert "FAIL: runtime TLS" in completed.stdout


def test_preflight_validates_existing_certificate_with_create_cert(
    tmp_path: Path,
) -> None:
    data = tmp_path / "data"
    data.mkdir(mode=0o700)
    pfx = data / "certs" / "host.pfx"
    _write_pfx(pfx, "existing-password")
    args = (
        "--mode",
        "network",
        "--host",
        "127.0.0.1",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data),
        "--create-cert",
        "--skip-runtime",
        "--skip-audit",
    )
    completed = _run(*args)
    output = completed.stdout + completed.stderr
    assert completed.returncode == 0, output
    assert "PASS: host TLS" in output
    assert "reuse existing certificate" in output
    assert "PASS: host certificate" in output
    assert "existing-password" not in output

    pfx.write_bytes(b"not a valid pfx")
    completed = _run(*args)
    output = completed.stdout + completed.stderr
    assert completed.returncode == 1
    assert "FAIL: host certificate" in output


def test_preflight_audit_discovery_errors_and_missing_discovery_warning(
    tmp_path: Path,
) -> None:
    data = tmp_path / "data"
    data.mkdir()
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        listener.bind(("127.0.0.1", 0))
        closed_port = int(listener.getsockname()[1])
    (data / "audit-service.json").write_text(
        json.dumps({"url": f"http://127.0.0.1:{closed_port}/v1/"}),
        encoding="utf-8",
    )
    completed = _run(
        "--mode",
        "local",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data),
        "--skip-runtime",
    )
    assert completed.returncode == 1
    assert "FAIL: audit" in completed.stdout

    data_two = tmp_path / "data-two"
    data_two.mkdir()
    completed = _run(
        "--mode",
        "local",
        "--port",
        str(_free_port()),
        "--data-dir",
        str(data_two),
        "--skip-runtime",
    )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 0, output
    assert "WARN: audit" in output
