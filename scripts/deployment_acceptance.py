#!/usr/bin/env python3
"""Repeatable local deployment acceptance checks for StoryForge.

The script runs synthetic runtime and audit health servers, exercises the
preflight tool, verifies certificate rotation changes the fingerprint, checks
the documented reverse-proxy and service examples, and optionally runs the
existing clean-package smoke script.
"""

from __future__ import annotations

import argparse
import json
import os
import platform
import socket
import subprocess
import sys
import tempfile
import threading
from datetime import UTC, datetime, timedelta
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import rsa
from cryptography.hazmat.primitives.serialization import pkcs12
from cryptography.x509.oid import NameOID

ROOT = Path(__file__).resolve().parents[1]
PREFLIGHT = ROOT / "scripts" / "preflight.py"
SECRET_SENTINEL = "deployment-acceptance-secret-token"


class _HealthHandler(BaseHTTPRequestHandler):
    def do_GET(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        server = self.server
        target = getattr(server, "expected_path", "/v1/health")
        if self.path != target:
            self.send_response(404)
            self.end_headers()
            return
        auth = self.headers.get("Authorization", "")
        if getattr(server, "require_auth", False) and auth != f"Bearer {SECRET_SENTINEL}":
            self.send_response(401)
            self.end_headers()
            return
        server.seen_auth = auth  # type: ignore[attr-defined]
        body = json.dumps(getattr(server, "payload", {})).encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, format: str, *args: Any) -> None:  # noqa: A002
        return


class _FakeServer:
    def __init__(self, payload: dict[str, Any], *, require_auth: bool = False) -> None:
        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), _HealthHandler)
        self.httpd.payload = payload
        self.httpd.expected_path = "/v1/health"
        self.httpd.require_auth = require_auth
        self.httpd.seen_auth = ""
        self.thread = threading.Thread(target=self.httpd.serve_forever, daemon=True)

    @property
    def port(self) -> int:
        return int(self.httpd.server_address[1])

    def __enter__(self) -> _FakeServer:
        self.thread.start()
        return self

    def __exit__(self, *exc: object) -> None:
        self.httpd.shutdown()
        self.httpd.server_close()
        self.thread.join(timeout=5)


def _free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def _make_certificate(common_name: str) -> tuple[Any, Any, str]:
    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    name = x509.Name(
        [
            x509.NameAttribute(NameOID.ORGANIZATION_NAME, "StoryForge Acceptance"),
            x509.NameAttribute(NameOID.COMMON_NAME, common_name),
        ]
    )
    now = datetime.now(UTC)
    cert = (
        x509.CertificateBuilder()
        .subject_name(name)
        .issuer_name(name)
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now - timedelta(days=1))
        .not_valid_after(now + timedelta(days=90))
        .add_extension(
            x509.SubjectAlternativeName([x509.DNSName(common_name)]),
            critical=False,
        )
        .sign(key, hashes.SHA256())
    )
    fingerprint = cert.fingerprint(hashes.SHA256()).hex()
    return key, cert, fingerprint


def _write_pfx(path: Path, password: str, common_name: str) -> str:
    key, cert, fingerprint = _make_certificate(common_name)
    data = pkcs12.serialize_key_and_certificates(
        common_name.encode("utf-8"),
        key,
        cert,
        None,
        serialization.BestAvailableEncryption(password.encode("utf-8")),
    )
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)
    if os.name != "nt":
        path.chmod(0o600)
    password_path = Path(str(path) + ".password")
    password_path.write_text(password + "\n", encoding="utf-8")
    if os.name != "nt":
        password_path.chmod(0o600)
    return fingerprint


def _run_preflight(arguments: list[str]) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(PREFLIGHT), *arguments],
        capture_output=True,
        text=True,
        check=False,
        env={**os.environ, "STORYFORGE__INFERENCE__BEARERTOKEN": SECRET_SENTINEL},
    )


def _record(results: list[tuple[str, str, str]], status: str, name: str, detail: str) -> None:
    results.append((status, name, detail))
    print(f"{status}: {name}: {detail}", flush=True)


def _check_reverse_proxy_example(results: list[tuple[str, str, str]]) -> None:
    nginx = ROOT / "docs" / "deploy" / "nginx.storyforge.conf.example"
    if not nginx.is_file():
        _record(results, "FAIL", "reverse proxy example", f"missing {nginx}")
        return
    text = nginx.read_text(encoding="utf-8")
    directives = [
        line.strip()
        for line in text.splitlines()
        if line.strip() and not line.strip().startswith("#")
    ]
    problems: list[str] = []
    if "ssl_protocols       TLSv1.2 TLSv1.3;" not in directives:
        problems.append("TLS 1.2/1.3 directive is missing")
    if "proxy_pass https://127.0.0.1:5180;" not in directives:
        problems.append("HTTPS upstream directive is missing")
    if "proxy_ssl_verify on;" not in directives:
        problems.append("upstream TLS verification is off")
    if any("X-Forwarded" in line for line in directives):
        problems.append("forwarded-header directive must not be present")
    if "listen 192.168.1.20:5180 ssl;" not in directives:
        problems.append(
            "nginx must bind an explicit LAN address on the same port as the "
            "loopback host"
        )
    if any(
        line.startswith("listen ")
        and "192.168.1.20:5180" not in line
        and "5180" in line
        for line in directives
    ):
        problems.append("wildcard listen on the host port would collide with loopback")
    if problems:
        _record(results, "FAIL", "reverse proxy example", "; ".join(problems))
    else:
        _record(
            results,
            "PASS",
            "reverse proxy example",
            "LAN bind, HTTPS upstream, verified TLS and no forwarded-header trust",
        )


def _check_service_examples(results: list[tuple[str, str, str]]) -> None:
    expected = {
        "docs/deploy/storyforge-host.service.example": [
            "Restart=on-failure",
            "NoNewPrivileges=true",
            "EnvironmentFile=",
        ],
        "docs/deploy/storyforge-runtime.service.example": [
            "Restart=on-failure",
            "NoNewPrivileges=true",
            "EnvironmentFile=",
        ],
        "docs/deploy/windows-host-task.ps1.example": [
            "Register-ScheduledTask",
            "New-NetFirewallRule",
            "Set-Acl",
        ],
        "docs/deploy/windows-host-start.ps1.example": [
            "SetEnvironmentVariable",
            "StoryForge.App.exe",
        ],
    }
    problems: list[str] = []
    for relative, needles in expected.items():
        path = ROOT / relative
        if not path.is_file():
            problems.append(f"missing {relative}")
            continue
        text = path.read_text(encoding="utf-8")
        for needle in needles:
            if needle not in text:
                problems.append(f"{relative} lacks {needle}")
    if problems:
        _record(results, "FAIL", "service supervision examples", "; ".join(problems))
    else:
        _record(
            results,
            "PASS",
            "service supervision examples",
            "systemd and Windows task examples include supervision and firewall hooks",
        )


def _run_smoke(python_runtime: str) -> subprocess.CompletedProcess[str]:
    if os.name == "nt":
        command = [
            "powershell.exe",
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            str(ROOT / "scripts" / "smoke-package.ps1"),
            "-PythonRuntime",
            python_runtime,
        ]
    else:
        command = [
            "bash",
            str(ROOT / "scripts" / "smoke-package.sh"),
            "--python-runtime",
            python_runtime,
        ]
    return subprocess.run(command, cwd=ROOT, capture_output=True, text=True, check=False)


def _run_local_preflight(data: Path, results: list[tuple[str, str, str]]) -> None:
    runtime_payload = {
        "status": "ok",
        "version": "acceptance-test",
        "contract_version": "1.0.0",
        "catalog_hash": "acceptance-catalog",
        "details": {"workflow_step_contract_version": "1.1.0"},
    }
    audit_payload = {
        "status": "healthy",
        "service": "storyforge-audit",
        "contract": "storyforge.audit/v1",
        "schemaVersion": 1,
    }
    with (
        _FakeServer(runtime_payload, require_auth=True) as runtime,
        _FakeServer(audit_payload) as audit,
    ):
        discovery = data / "audit-service.json"
        discovery.write_text(
            json.dumps(
                {
                    "url": f"http://127.0.0.1:{audit.port}/v1/",
                    "contract": "storyforge.audit/v1",
                    "schemaVersion": 1,
                    "tokenFile": "audit-runtime-token.json",
                }
            ),
            encoding="utf-8",
        )
        if os.name != "nt":
            discovery.chmod(0o600)
        completed = _run_preflight(
            [
                "--mode",
                "local",
                "--host",
                "127.0.0.1",
                "--port",
                str(_free_port()),
                "--data-dir",
                str(data),
                "--runtime-url",
                f"http://127.0.0.1:{runtime.port}",
            ]
        )
        output = completed.stdout + completed.stderr
        if completed.returncode == 0 and "PASS: runtime contract" in output:
            _record(
                results,
                "PASS",
                "local preflight",
                "runtime contract and audit discovery checks passed",
            )
        else:
            _record(
                results,
                "FAIL",
                "local preflight",
                f"exit {completed.returncode}: {output.strip()}",
            )
        if SECRET_SENTINEL in output or runtime.httpd.seen_auth != f"Bearer {SECRET_SENTINEL}":
            _record(
                results,
                "FAIL",
                "preflight secret handling",
                "preflight either failed to send the token or exposed it in output",
            )
        else:
            _record(
                results,
                "PASS",
                "preflight secret handling",
                "bearer token sent to runtime and not printed",
            )


def _run_network_preflight_and_rotation(
    data: Path, results: list[tuple[str, str, str]]
) -> None:
    pfx_path = data / "certs" / "host.pfx"
    first_fingerprint = _write_pfx(pfx_path, "first-password", "storyforge.acceptance")
    network_args = [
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
    ]
    first = _run_preflight(network_args)
    if first.returncode != 0:
        _record(
            results,
            "FAIL",
            "network preflight",
            f"exit {first.returncode}: {(first.stdout + first.stderr).strip()}",
        )
    else:
        _record(results, "PASS", "network preflight", "host PFX and data directory accepted")
    second_fingerprint = _write_pfx(pfx_path, "second-password", "storyforge.acceptance")
    second = _run_preflight(network_args)
    if second.returncode == 0 and first_fingerprint != second_fingerprint:
        _record(
            results,
            "PASS",
            "certificate rotation",
            "replacement PFX passes preflight with a new leaf fingerprint",
        )
    else:
        _record(
            results,
            "FAIL",
            "certificate rotation",
            f"exit {second.returncode} or unchanged fingerprint",
        )


def _run_package_smoke(python_runtime: str, results: list[tuple[str, str, str]]) -> None:
    smoke = _run_smoke(python_runtime)
    if smoke.returncode == 0:
        _record(results, "PASS", "package smoke", "clean-package smoke script completed")
    else:
        _record(
            results,
            "FAIL",
            "package smoke",
            f"smoke script exited {smoke.returncode}; run it directly for details",
        )


def _print_summary(results: list[tuple[str, str, str]]) -> None:
    print(
        f"Environment: {platform.system()} {platform.release()} "
        f"Python {platform.python_version()}"
    )
    failed = sum(1 for status, _name, _detail in results if status == "FAIL")
    passed = sum(1 for status, _name, _detail in results if status == "PASS")
    print(f"Deployment acceptance: {passed} passed, {failed} failed")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Run local deployment acceptance checks.")
    parser.add_argument(
        "--package-smoke",
        action="store_true",
        help="also run the clean-package smoke script",
    )
    parser.add_argument(
        "--python-runtime",
        help="Python runtime path for --package-smoke",
    )
    args = parser.parse_args(argv)
    if args.package_smoke and not args.python_runtime:
        parser.error("--package-smoke requires --python-runtime")

    results: list[tuple[str, str, str]] = []
    with tempfile.TemporaryDirectory(prefix="storyforge-deployment-acceptance-") as temp:
        data = Path(temp) / "data"
        data.mkdir(mode=0o700)
        _run_local_preflight(data, results)
        _run_network_preflight_and_rotation(data, results)
    _check_reverse_proxy_example(results)
    _check_service_examples(results)
    if args.package_smoke:
        assert args.python_runtime is not None
        _run_package_smoke(args.python_runtime, results)
    _print_summary(results)
    return 1 if any(status == "FAIL" for status, _name, _detail in results) else 0


if __name__ == "__main__":
    sys.exit(main())
