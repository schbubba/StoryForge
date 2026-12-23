#!/usr/bin/env python3
"""Safe preflight checks for a StoryForge host and runtime deployment.

Run before starting or upgrading a host, or after changing TLS, network or
runtime settings. The script prints PASS/WARN/FAIL lines and never prints
tokens, passwords, secret values or request bodies.

Examples:
  python scripts/preflight.py --mode local --data-dir data
  python scripts/preflight.py --mode network --host 192.168.1.20 --port 5180 \
      --data-dir data --cert data/certs/host.pfx \
      --cert-password-file data/certs/host.pfx.password \
      --runtime-url https://runtime.example:8443 \
      --audit-url https://host.example:5443/v1/
"""

from __future__ import annotations

import argparse
import ipaddress
import json
import os
import shutil
import socket
import ssl
import stat
import sys
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass, field
from datetime import UTC, datetime, timedelta
from pathlib import Path
from typing import Any

EXPECTED_CONTRACT_VERSION = "1.0.0"
EXPECTED_STEP_CONTRACT_VERSION = "1.1.0"
DEFAULT_RUNTIME_URL = "http://127.0.0.1:8080"
RUNTIME_TOKEN_ENV = "STORYFORGE__INFERENCE__BEARERTOKEN"
HOST_CERT_PASSWORD_ENV = "STORYFORGE_CERT_PASSWORD"

try:  # cryptography is a runtime dependency, but keep the script usable alone.
    from cryptography import x509
    from cryptography.hazmat.primitives.serialization import pkcs12
except ImportError:  # pragma: no cover - exercised only without cryptography
    x509 = None
    pkcs12 = None


@dataclass(frozen=True)
class CheckResult:
    status: str
    name: str
    detail: str


@dataclass
class Report:
    results: list[CheckResult] = field(default_factory=list)

    def add(self, status: str, name: str, detail: str) -> None:
        self.results.append(CheckResult(status, name, detail))

    def passed(self, name: str, detail: str) -> None:
        self.add("PASS", name, detail)

    def warn(self, name: str, detail: str) -> None:
        self.add("WARN", name, detail)

    def fail(self, name: str, detail: str) -> None:
        self.add("FAIL", name, detail)

    def count(self, status: str) -> int:
        return sum(1 for result in self.results if result.status == status)

    def render(self) -> str:
        lines = [f"{result.status}: {result.name}: {result.detail}" for result in self.results]
        lines.append(
            "Summary: "
            f"{self.count('PASS')} passed, {self.count('WARN')} warnings, "
            f"{self.count('FAIL')} failed"
        )
        return "\n".join(lines)


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):  # type: ignore[override]
        return None


def _is_loopback_host(host: str) -> bool:
    value = host.strip().strip("[]")
    if value.lower() == "localhost":
        return True
    try:
        return ipaddress.ip_address(value).is_loopback
    except ValueError:
        return False


def _is_any_address(host: str) -> bool:
    value = host.strip().strip("[]")
    try:
        address = ipaddress.ip_address(value)
    except ValueError:
        return False
    return address.is_unspecified


def _parse_bind_host(host: str) -> tuple[str | None, str | None]:
    """Return (normalized host, error) matching the host's IP-only bind parser."""
    raw = host.strip()
    value = raw.strip("[]")
    if value.lower() == "localhost":
        return "127.0.0.1", None
    try:
        address = ipaddress.ip_address(value)
    except ValueError:
        return None, (
            f"'{host}' is not an IP address. Use 127.0.0.1, ::1, 0.0.0.0 "
            "or a LAN address."
        )
    return str(address), None


def _nearest_existing(path: Path) -> Path:
    current = path
    while not current.exists() and current != current.parent:
        current = current.parent
    return current


def _mode_is_private(path: Path) -> bool:
    if os.name == "nt":
        return True
    try:
        return stat.S_IMODE(path.stat().st_mode) & 0o077 == 0
    except OSError:
        return False


def check_bind(report: Report, args: argparse.Namespace) -> None:
    if args.mode == "local" and not _is_loopback_host(args.host):
        report.fail(
            "bind",
            f"local mode must bind a loopback host; '{args.host}' is not loopback. "
            "Use --mode network for a LAN address.",
        )
        return

    host, error = _parse_bind_host(args.host)
    if host is None:
        report.fail("bind", error or "invalid bind address")
        return

    if args.mode == "network" and _is_any_address(host):
        report.warn(
            "bind",
            f"Network mode binds every interface ({args.host}). Use an explicit "
            "LAN address and firewall rules when possible.",
        )

    if args.port == 0:
        report.warn("bind", "port 0 asks the operating system for a free port")
        return

    family = socket.AF_INET6 if ":" in host else socket.AF_INET
    try:
        with socket.socket(family, socket.SOCK_STREAM) as sock:
            if family == socket.AF_INET6:
                sock.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
            sock.bind((host, args.port))
    except OSError as exc:
        reason = exc.strerror or str(exc)
        report.fail("bind", f"cannot bind {host}:{args.port}: {reason}")
        return
    report.passed("bind", f"{host}:{args.port} is available ({args.mode} mode)")


def check_data_directory(report: Report, args: argparse.Namespace) -> None:
    data_dir = Path(args.data_dir).expanduser()
    if data_dir.exists():
        if not data_dir.is_dir():
            report.fail("data directory", f"{data_dir} exists and is not a directory")
            return
        if not os.access(data_dir, os.W_OK | os.X_OK):
            report.fail("data directory", f"{data_dir} is not writable")
            return
        if os.name != "nt" and not _mode_is_private(data_dir):
            report.warn(
                "data directory permissions",
                f"{data_dir} is accessible by group or other users; use chmod 700",
            )
        else:
            report.passed("data directory", f"{data_dir} exists and is writable")
        disk_target = data_dir
    else:
        parent = data_dir.parent if data_dir.parent.exists() else _nearest_existing(data_dir)
        if not parent.is_dir() or not os.access(parent, os.W_OK | os.X_OK):
            report.fail(
                "data directory",
                f"{data_dir} does not exist and its parent cannot be written",
            )
            return
        report.passed(
            "data directory",
            f"{data_dir} does not exist yet; it will be created under {parent}",
        )
        disk_target = parent

    try:
        free_bytes = shutil.disk_usage(disk_target).free
    except OSError as exc:
        report.warn("disk space", f"could not read free space: {exc.strerror or exc}")
        return
    free_mb = free_bytes // (1024 * 1024)
    if free_mb < args.min_free_mb:
        report.fail(
            "disk space",
            f"{free_mb} MiB free under {disk_target}; require at least {args.min_free_mb} MiB",
        )
    else:
        report.passed("disk space", f"{free_mb} MiB free under {disk_target}")


def _read_password(args: argparse.Namespace, password_file: Path | None) -> str | None:
    env_value = os.environ.get(HOST_CERT_PASSWORD_ENV)
    if env_value is not None:
        return env_value
    if password_file is not None and password_file.is_file():
        try:
            return password_file.read_text(encoding="utf-8").strip("\r\n")
        except OSError:
            return None
    return None


def _validate_pfx(
    report: Report,
    cert_path: Path,
    password: str | None,
) -> None:
    if not cert_path.is_file():
        report.fail(
            "host certificate",
            f"certificate file not found: {cert_path}; pass --cert or --create-cert",
        )
        return
    if not os.access(cert_path, os.R_OK):
        report.fail("host certificate", f"certificate file is not readable: {cert_path}")
        return
    if os.name != "nt" and not _mode_is_private(cert_path):
        report.warn(
            "host certificate permissions",
            f"{cert_path} is readable by group or other users; restrict it to the service account",
        )

    if pkcs12 is None or x509 is None:
        report.warn(
            "host certificate",
            "cryptography is unavailable; checked file only, not the PFX contents",
        )
        return

    password_bytes = password.encode("utf-8") if password is not None else None
    try:
        _key, cert, _additional = pkcs12.load_key_and_certificates(
            cert_path.read_bytes(),
            password_bytes,
        )
    except Exception as exc:  # cryptography raises ValueError/TypeError on bad data
        report.fail(
            "host certificate",
            f"cannot load {cert_path}; check the PFX file and password "
            f"source ({type(exc).__name__})",
        )
        return
    if cert is None:
        report.fail("host certificate", f"{cert_path} does not contain a certificate")
        return

    now = datetime.now(UTC)
    not_before = getattr(cert, "not_valid_before_utc", None)
    not_after = getattr(cert, "not_valid_after_utc", None)
    if not_before is not None and not_after is not None:
        if now < not_before:
            report.fail("host certificate", f"{cert_path} is not valid yet")
            return
        if now > not_after:
            report.fail("host certificate", f"{cert_path} has expired")
            return
        if not_after - now < timedelta(days=30):
            report.warn(
                "host certificate expiry",
                f"{cert_path} expires within 30 days; rotate it and re-pair devices",
            )
            return
    report.passed("host certificate", f"{cert_path} is readable and parses as a PFX")


def check_host_tls(report: Report, args: argparse.Namespace) -> None:
    data_dir = Path(args.data_dir).expanduser()
    if args.mode == "local":
        if args.cert is not None:
            report.warn("host TLS", "local mode ignores --cert; TLS is not used")
        else:
            report.passed("host TLS", "local mode has no TLS listener")
        return

    cert_path = (
        Path(args.cert).expanduser()
        if args.cert
        else data_dir / "certs" / "host.pfx"
    )
    if args.create_cert and not cert_path.is_file():
        report.passed(
            "host TLS",
            "host will create the local certificate at startup",
        )
        return
    if args.create_cert:
        report.passed(
            "host TLS",
            f"host will reuse existing certificate {cert_path}",
        )

    password_file: Path | None = None
    if args.cert_password_file:
        password_file = Path(args.cert_password_file).expanduser()
        if not password_file.is_file():
            report.fail(
                "host certificate password",
                f"password file not found: {password_file}",
            )
            return
        if os.name != "nt" and not _mode_is_private(password_file):
            report.warn(
                "host certificate password permissions",
                f"{password_file} is readable by group or other users; use chmod 600",
            )
    elif not args.cert:
        sibling = Path(str(cert_path) + ".password")
        if sibling.is_file():
            password_file = sibling

    password = _read_password(args, password_file)
    if password is None and password_file is None and args.cert:
        report.warn(
            "host certificate password",
            f"no --cert-password-file or {HOST_CERT_PASSWORD_ENV}; trying an unencrypted PFX",
        )
    _validate_pfx(report, cert_path, password)


def check_runtime_tls(report: Report, args: argparse.Namespace) -> None:
    cert = args.runtime_tls_cert
    key = args.runtime_tls_key
    if not cert and not key:
        return
    if not cert or not key:
        report.fail(
            "runtime TLS",
            "--runtime-tls-cert and --runtime-tls-key must be set together",
        )
        return
    cert_path = Path(cert).expanduser()
    key_path = Path(key).expanduser()
    if not cert_path.is_file():
        report.fail("runtime TLS", f"certificate file not found: {cert_path}")
        return
    if not key_path.is_file():
        report.fail("runtime TLS", f"key file not found: {key_path}")
        return
    if os.name != "nt" and not _mode_is_private(key_path):
        report.warn(
            "runtime TLS key permissions",
            f"{key_path} is readable by group or other users; restrict it to the runtime account",
        )
    try:
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(certfile=str(cert_path), keyfile=str(key_path))
    except (ssl.SSLError, OSError) as exc:
        reason = getattr(exc, "reason", None) or str(exc)
        report.fail("runtime TLS", f"certificate and key do not load together: {reason}")
        return
    report.passed("runtime TLS", f"{cert_path} and {key_path} load as a key pair")


def _validate_url(report: Report, name: str, url: str) -> urllib.parse.SplitResult | None:
    parsed = urllib.parse.urlsplit(url)
    if parsed.scheme not in ("http", "https") or not parsed.hostname:
        report.fail(name, f"invalid URL: {url}")
        return None
    if parsed.username or parsed.password:
        report.fail(name, "URL must not contain credentials; use environment variables")
        return None
    if parsed.scheme == "http" and not _is_loopback_host(parsed.hostname):
        report.fail(
            name,
            f"{parsed.scheme} is accepted only for loopback hosts; use https for "
            f"{parsed.hostname}",
        )
        return None
    return parsed


def _json_opener(args: argparse.Namespace) -> urllib.request.OpenerDirector:
    handlers: list[Any] = [_NoRedirect()]
    if args.ca_file:
        ca_path = Path(args.ca_file).expanduser()
        context = ssl.create_default_context(cafile=str(ca_path))
        handlers.append(urllib.request.HTTPSHandler(context=context))
    return urllib.request.build_opener(*handlers)


def _request_json(
    args: argparse.Namespace,
    url: str,
    *,
    headers: dict[str, str] | None = None,
) -> tuple[int, Any]:
    request = urllib.request.Request(
        url,
        headers={"Accept": "application/json", **(headers or {})},
        method="GET",
    )
    opener = _json_opener(args)
    try:
        with opener.open(request, timeout=args.timeout) as response:
            body = response.read(1024 * 1024)
            return response.status, json.loads(body.decode("utf-8"))
    except urllib.error.HTTPError as exc:
        body = exc.read(1024 * 1024)
        try:
            payload = json.loads(body.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            payload = None
        return exc.code, payload


def _runtime_health_url(base: str) -> str:
    parsed = urllib.parse.urlsplit(base)
    path = parsed.path.rstrip("/")
    if path.endswith("/v1/health"):
        health_path = path
    elif path.endswith("/v1"):
        health_path = path + "/health"
    else:
        health_path = (path + "/v1/health") if path else "/v1/health"
    return urllib.parse.urlunsplit(
        (parsed.scheme, parsed.netloc, health_path, "", "")
    )


def _step_contract_compatible(value: str) -> bool:
    parts = value.split(".")
    if len(parts) < 3 or not all(part.isdigit() for part in parts[:3]):
        return False
    major, minor, patch = (int(part) for part in parts[:3])
    expected = tuple(int(part) for part in EXPECTED_STEP_CONTRACT_VERSION.split("."))
    return major == expected[0] and (major, minor, patch) >= expected


def check_runtime(report: Report, args: argparse.Namespace) -> None:
    if args.skip_runtime:
        report.warn("runtime", "runtime health check skipped by --skip-runtime")
        return
    parsed = _validate_url(report, "runtime URL", args.runtime_url)
    if parsed is None:
        return
    url = _runtime_health_url(args.runtime_url)
    headers: dict[str, str] = {}
    token = os.environ.get(RUNTIME_TOKEN_ENV)
    if token:
        headers["Authorization"] = f"Bearer {token}"
    try:
        status, payload = _request_json(args, url, headers=headers)
    except urllib.error.URLError as exc:
        report.fail("runtime", f"cannot reach {url}: {exc.reason}")
        return
    except (TimeoutError, OSError) as exc:
        report.fail("runtime", f"cannot reach {url}: {type(exc).__name__}")
        return

    if status in (301, 302, 303, 307, 308):
        report.fail(
            "runtime",
            f"{url} returned a redirect (HTTP {status}); use the final HTTPS URL",
        )
        return
    if status not in (200, 503) or not isinstance(payload, dict):
        report.fail("runtime", f"{url} returned HTTP {status}, not a health JSON response")
        return

    contract = payload.get("contract_version")
    details = payload.get("details") if isinstance(payload.get("details"), dict) else {}
    step_contract = details.get("workflow_step_contract_version")
    catalog_hash = payload.get("catalog_hash")
    problems: list[str] = []
    if contract != EXPECTED_CONTRACT_VERSION:
        problems.append(
            f"wire contract is {contract!r}; host requires {EXPECTED_CONTRACT_VERSION}"
        )
    if not isinstance(catalog_hash, str) or not catalog_hash.strip():
        problems.append("catalog_hash is missing")
    if not isinstance(step_contract, str) or not _step_contract_compatible(step_contract):
        problems.append(
            f"workflow step contract is {step_contract!r}; host requires "
            f"{EXPECTED_STEP_CONTRACT_VERSION} (1.x)"
        )
    if problems:
        report.fail("runtime contract", "; ".join(problems))
        return

    runtime_version = payload.get("version") or "unknown"
    health_status = str(payload.get("status") or "unknown").lower()
    if status == 503 or health_status in ("unhealthy", "degraded"):
        report.warn(
            "runtime readiness",
            f"runtime reports {health_status} (HTTP {status}); check providers and settings",
        )
    report.passed(
        "runtime contract",
        f"runtime {runtime_version} reports contract {contract} and step contract {step_contract}",
    )


def _audit_health_url(base: str) -> str:
    parsed = urllib.parse.urlsplit(base)
    path = parsed.path.rstrip("/")
    if path.endswith("/v1/health"):
        health_path = path
    elif path.endswith("/v1"):
        health_path = path + "/health"
    elif path:
        health_path = path + "/health"
    else:
        health_path = "/v1/health"
    return urllib.parse.urlunsplit(
        (parsed.scheme, parsed.netloc, health_path, "", "")
    )


def _resolve_audit_url(report: Report, args: argparse.Namespace) -> tuple[str | None, bool]:
    if args.audit_url:
        return args.audit_url, True
    discovery = Path(args.data_dir).expanduser() / "audit-service.json"
    if not discovery.is_file():
        return None, False
    try:
        payload = json.loads(discovery.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        report.fail("audit", f"cannot read audit discovery file: {discovery}")
        return None, True
    url = payload.get("url") if isinstance(payload, dict) else None
    if not isinstance(url, str) or not url.strip():
        report.fail("audit", f"audit discovery file has no url: {discovery}")
        return None, True
    return url, True


def check_audit(report: Report, args: argparse.Namespace) -> None:
    if args.skip_audit:
        report.warn("audit", "audit health check skipped by --skip-audit")
        return
    url, configured = _resolve_audit_url(report, args)
    if url is None:
        if configured:
            return
        report.warn(
            "audit",
            "no audit URL configured and audit-service.json was not found; "
            "start the host or pass --audit-url",
        )
        return
    parsed = _validate_url(report, "audit URL", url)
    if parsed is None:
        return
    health_url = _audit_health_url(url)
    try:
        status, payload = _request_json(args, health_url)
    except urllib.error.URLError as exc:
        report.fail("audit", f"cannot reach {health_url}: {exc.reason}")
        return
    except (TimeoutError, OSError) as exc:
        report.fail("audit", f"cannot reach {health_url}: {type(exc).__name__}")
        return
    if status in (301, 302, 303, 307, 308):
        report.fail("audit", f"{health_url} returned a redirect (HTTP {status})")
        return
    if status != 200 or not isinstance(payload, dict):
        report.fail("audit", f"{health_url} returned HTTP {status}, not healthy")
        return
    if str(payload.get("status") or "").lower() != "healthy":
        report.fail("audit", f"{health_url} reports status {payload.get('status')!r}")
        return
    report.passed("audit", f"{health_url} is healthy")


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description=(
            "Check host bind, data directory, TLS files, runtime contract and "
            "audit reachability. Never prints secret values."
        )
    )
    parser.add_argument("--mode", choices=("local", "network"), default="local")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=5180)
    parser.add_argument("--data-dir", default="data")
    parser.add_argument("--cert", help="host PFX path (default: <data-dir>/certs/host.pfx)")
    parser.add_argument("--cert-password-file", help="owner-only PFX password file")
    parser.add_argument(
        "--create-cert",
        action="store_true",
        help="host certificate will be created or reused at startup",
    )
    parser.add_argument(
        "--runtime-url",
        default=os.environ.get("STORYFORGE__INFERENCE__BASEADDRESS", DEFAULT_RUNTIME_URL),
    )
    parser.add_argument("--skip-runtime", action="store_true")
    parser.add_argument(
        "--audit-url",
        help="audit API base or /v1 URL; default reads <data-dir>/audit-service.json",
    )
    parser.add_argument("--skip-audit", action="store_true")
    parser.add_argument("--runtime-tls-cert", help="optional runtime PEM certificate")
    parser.add_argument("--runtime-tls-key", help="optional runtime PEM private key")
    parser.add_argument("--ca-file", help="CA bundle for HTTPS checks")
    parser.add_argument("--min-free-mb", type=int, default=1024)
    parser.add_argument("--timeout", type=float, default=5.0)
    return parser


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    if args.port < 0 or args.port > 65535:
        parser.error("--port must be between 0 and 65535")
    if args.min_free_mb < 0:
        parser.error("--min-free-mb must be zero or more")
    if args.timeout <= 0:
        parser.error("--timeout must be greater than zero")
    if args.ca_file and not Path(args.ca_file).expanduser().is_file():
        parser.error("--ca-file does not exist")

    report = Report()
    check_bind(report, args)
    check_data_directory(report, args)
    check_host_tls(report, args)
    check_runtime_tls(report, args)
    check_runtime(report, args)
    check_audit(report, args)
    print(report.render())
    return 1 if report.count("FAIL") else 0


if __name__ == "__main__":
    sys.exit(main())
