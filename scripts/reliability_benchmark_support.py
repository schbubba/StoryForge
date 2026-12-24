"""Runtime support, metrics, and process helpers for the reliability benchmark."""

from __future__ import annotations

import json
import os
import socket
import subprocess
import threading
import time
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_HOST_DLL = (
    ROOT / "dotnet" / "src" / "StoryForge.App" / "bin" / "Release" / "net8.0"
    / "StoryForge.App.dll"
)
RUNTIME_TOKEN = "benchmark-runtime-token-not-a-secret"
WORKFLOW_ID = "reliability-step"
WORKFLOW_VERSION = "1.0.0"
HEALTH_BODY = json.dumps(
    {
        "status": "healthy",
        "version": "0.1.0",
        "contract_version": "1.0.0",
        "catalog_hash": "0123456789abcdef" * 4,
        "details": {
            "provider_count": 1,
            "workflow_step_contract_version": "1.1.0",
        },
    }
)

# Agreed pass thresholds for the recorded local baseline. These are not scale
# claims: they detect regressions and unsafe failure behavior on one host.
THRESHOLDS: dict[str, Any] = {
    "load_error_rate_max": 0.01,
    "load_p95_ms_max": 2500.0,
    "load_p99_ms_max": 5000.0,
    "upload_error_rate_max": 0.0,
    "serialization_max_parallel_steps": 1,
    "failure_injection_failures_max": 0,
    "database_busy_failures_max": 0,
    "integrity_failures_max": 0,
    "sse_reconnect_failures_max": 0,
    "restart_recovery_failures_max": 0,
}


def percentile(values: list[float], fraction: float) -> float:
    """Nearest-rank percentile for a list of numbers; 0 for an empty list."""
    if not values:
        return 0.0
    ordered = sorted(values)
    index = max(0, min(len(ordered) - 1, round((len(ordered) - 1) * fraction)))
    return float(ordered[index])


def summarize_latencies(values: list[float]) -> dict[str, float]:
    """Median, p95, p99 and maximum latency in milliseconds."""
    return {
        "count": len(values),
        "min_ms": round(min(values), 2) if values else 0.0,
        "p50_ms": round(percentile(values, 0.50), 2),
        "p95_ms": round(percentile(values, 0.95), 2),
        "p99_ms": round(percentile(values, 0.99), 2),
        "max_ms": round(max(values), 2) if values else 0.0,
    }


def evaluate_thresholds(measurements: dict[str, Any]) -> list[str]:
    """Return human-readable threshold violations; empty means pass."""
    violations: list[str] = []
    load = measurements.get("load", {})
    error_rate = float(load.get("error_rate", 0.0))
    if error_rate > THRESHOLDS["load_error_rate_max"]:
        violations.append(
            f"load error rate {error_rate:.4f} exceeds "
            f"{THRESHOLDS['load_error_rate_max']:.4f}"
        )
    latency = load.get("latency", {})
    for key, threshold_key in (
        ("p95_ms", "load_p95_ms_max"),
        ("p99_ms", "load_p99_ms_max"),
    ):
        value = float(latency.get(key, 0.0))
        if value > THRESHOLDS[threshold_key]:
            violations.append(
                f"load {key} {value:.1f} ms exceeds "
                f"{THRESHOLDS[threshold_key]:.1f} ms"
            )
    upload_error_rate = float(
        measurements.get("uploads", {}).get("error_rate", 0.0)
    )
    if upload_error_rate > THRESHOLDS["upload_error_rate_max"]:
        violations.append(
            f"upload error rate {upload_error_rate:.4f} exceeds "
            f"{THRESHOLDS['upload_error_rate_max']:.4f}"
        )
    parallel = int(
        measurements.get("serialization", {}).get("max_parallel_steps", 0)
    )
    if parallel > THRESHOLDS["serialization_max_parallel_steps"]:
        violations.append(
            f"max parallel steps {parallel} exceeds "
            f"{THRESHOLDS['serialization_max_parallel_steps']}"
        )
    failures = int(
        measurements.get("failure_injection", {}).get("failures", 0)
    )
    if failures > THRESHOLDS["failure_injection_failures_max"]:
        violations.append(
            f"failure-injection checks failed: {failures} "
            f"(max {THRESHOLDS['failure_injection_failures_max']})"
        )
    busy = int(measurements.get("database_busy", {}).get("failures", 0))
    if busy > THRESHOLDS["database_busy_failures_max"]:
        violations.append(
            f"database busy-lock checks failed: {busy} "
            f"(max {THRESHOLDS['database_busy_failures_max']})"
        )
    integrity = int(measurements.get("integrity", {}).get("failures", 0))
    if integrity > THRESHOLDS["integrity_failures_max"]:
        violations.append(
            f"integrity failures: {integrity} "
            f"(max {THRESHOLDS['integrity_failures_max']})"
        )
    sse = int(measurements.get("sse", {}).get("failures", 0))
    if sse > THRESHOLDS["sse_reconnect_failures_max"]:
        violations.append(
            f"SSE reconnect failures: {sse} "
            f"(max {THRESHOLDS['sse_reconnect_failures_max']})"
        )
    restart = int(measurements.get("restart", {}).get("failures", 0))
    if restart > THRESHOLDS["restart_recovery_failures_max"]:
        violations.append(
            f"restart recovery failures: {restart} "
            f"(max {THRESHOLDS['restart_recovery_failures_max']})"
        )
    return violations


def sanitize_text(
    value: str,
    replacements: dict[str, str] | None = None,
) -> str:
    """Remove secrets and local absolute paths from report text."""
    result = value
    for sensitive, label in (replacements or {}).items():
        if sensitive:
            result = result.replace(sensitive, label)
            result = result.replace(sensitive.replace("\\", "/"), label)
    result = result.replace(RUNTIME_TOKEN, "<redacted>")
    return result


def sanitize_value(
    value: Any,
    replacements: dict[str, str] | None = None,
) -> Any:
    if isinstance(value, str):
        return sanitize_text(value, replacements)
    if isinstance(value, list):
        return [sanitize_value(item, replacements) for item in value]
    if isinstance(value, dict):
        return {
            key: sanitize_value(item, replacements)
            for key, item in value.items()
        }
    return value


def free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def wait_for(
    check: Any,
    description: str,
    timeout: float = 30.0,
    interval: float = 0.1,
) -> Any:
    deadline = time.monotonic() + timeout
    last_error: Exception | None = None
    while time.monotonic() < deadline:
        try:
            result = check()
            if result:
                return result
        except Exception as exc:  # noqa: BLE001 - keep polling until timeout
            last_error = exc
        time.sleep(interval)
    raise TimeoutError(
        f"Timed out waiting for {description}"
        + (f": {last_error}" if last_error else "")
    )


class HttpResult:
    def __init__(
        self,
        status: int | None,
        text: str,
        elapsed_ms: float,
        error: str | None = None,
    ) -> None:
        self.status = status
        self.text = text
        self.elapsed_ms = elapsed_ms
        self.error = error

    def json(self) -> Any:
        return json.loads(self.text)


class ApiClient:
    def __init__(self, host: HostProcess) -> None:
        self._host = host

    def request(
        self,
        method: str,
        path: str,
        body: Any = None,
        headers: dict[str, str] | None = None,
        timeout: float = 15.0,
    ) -> HttpResult:
        url = self._host.base_url + path
        data: bytes | None = None
        request_headers = dict(headers or {})
        if body is not None:
            data = json.dumps(body).encode("utf-8")
            request_headers["Content-Type"] = "application/json"
        request = urllib.request.Request(
            url, data=data, headers=request_headers, method=method
        )
        start = time.perf_counter()
        try:
            with urllib.request.urlopen(request, timeout=timeout) as response:
                text = response.read().decode("utf-8", errors="replace")
                return HttpResult(
                    response.status, text, (time.perf_counter() - start) * 1000
                )
        except urllib.error.HTTPError as exc:
            text = exc.read().decode("utf-8", errors="replace")
            return HttpResult(
                exc.code, text, (time.perf_counter() - start) * 1000
            )
        except (urllib.error.URLError, TimeoutError, OSError) as exc:
            return HttpResult(
                None,
                "",
                (time.perf_counter() - start) * 1000,
                error=str(exc),
            )

    def json(
        self,
        method: str,
        path: str,
        body: Any = None,
        expected: tuple[int, ...] = (200, 201, 202),
        headers: dict[str, str] | None = None,
    ) -> dict[str, Any]:
        result = self.request(method, path, body, headers)
        if result.status not in expected:
            raise RuntimeError(
                f"{method} {path} returned {result.status}: "
                f"{sanitize_text(result.text[:500] or result.error or '')}"
            )
        return result.json() if result.text else {}


class RuntimeController:
    def __init__(self) -> None:
        self._lock = threading.Lock()
        self.mode = "success"
        self.step_delay = 0.0
        self.active_steps = 0
        self.max_active_steps = 0
        self.step_calls = 0
        self.authorization_values: list[str] = []
        self._stop = threading.Event()

    def set_mode(self, mode: str, delay: float = 0.0) -> None:
        with self._lock:
            self.mode = mode
            self.step_delay = delay

    def reset_stats(self) -> None:
        with self._lock:
            self.active_steps = 0
            self.max_active_steps = 0
            self.step_calls = 0

    def sleep(self, seconds: float) -> None:
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline and not self._stop.is_set():
            time.sleep(min(0.05, max(0.0, deadline - time.monotonic())))

    def stop(self) -> None:
        self._stop.set()


class _RuntimeHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *_args: Any) -> None:
        return

    def _send(
        self,
        status: int,
        body: str,
        content_type: str = "application/json",
    ) -> None:
        payload = body.encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(payload)))
        self.send_header("Connection", "close")
        self.end_headers()
        try:
            self.wfile.write(payload)
        except OSError:
            pass

    def do_GET(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        if self.path.split("?", 1)[0] == "/v1/health":
            self._send(200, HEALTH_BODY)
        else:
            self._send(404, '{"error":"not_found"}')

    def do_POST(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        server_controller = self.server.controller
        path = self.path.split("?", 1)[0]
        length = int(self.headers.get("Content-Length", "0") or "0")
        if length:
            self.rfile.read(length)
        if path != "/v1/workflow/steps/execute":
            self._send(404, '{"error":"not_found"}')
            return
        with server_controller._lock:
            server_controller.step_calls += 1
            server_controller.active_steps += 1
            server_controller.max_active_steps = max(
                server_controller.max_active_steps,
                server_controller.active_steps,
            )
            server_controller.authorization_values.append(
                str(self.headers.get("Authorization", ""))
            )
            mode = server_controller.mode
            delay = server_controller.step_delay
        try:
            if mode in ("delay", "success"):
                if mode == "delay":
                    server_controller.sleep(delay)
                self._send(
                    200,
                    json.dumps(
                        {
                            "status": "succeeded",
                            "outputs": {"text": "Benchmark output"},
                        }
                    ),
                )
            elif mode == "timeout":
                server_controller.sleep(8.0)
                self._send(
                    200,
                    json.dumps(
                        {
                            "status": "succeeded",
                            "outputs": {"text": "late"},
                        }
                    ),
                )
            elif mode == "hang":
                server_controller.sleep(30.0)
                self._send(
                    200,
                    json.dumps(
                        {
                            "status": "succeeded",
                            "outputs": {"text": "late"},
                        }
                    ),
                )
            elif mode == "429":
                self._send(
                    429, '{"error":{"message":"rate limited"}}'
                )
            elif mode == "500":
                self._send(
                    500,
                    '{"error":{"message":"runtime unavailable"}}',
                )
            elif mode == "malformed":
                self._send(200, "this is not valid json")
            else:
                self._send(503, '{"error":{"message":"unsupported"}}')
        finally:
            with server_controller._lock:
                server_controller.active_steps -= 1


class _RuntimeHTTPServer(ThreadingHTTPServer):
    controller: RuntimeController

    def __init__(
        self, server_address: tuple[str, int], controller: RuntimeController
    ) -> None:
        self.controller = controller
        super().__init__(server_address, _RuntimeHandler)


class RuntimeServer:
    def __init__(self, controller: RuntimeController) -> None:
        self.controller = controller
        self.httpd = _RuntimeHTTPServer(("127.0.0.1", 0), controller)
        self.httpd.daemon_threads = True
        self.httpd.block_on_close = False
        self.port = int(self.httpd.server_address[1])
        self.base_url = f"http://127.0.0.1:{self.port}"
        self.thread = threading.Thread(
            target=self.httpd.serve_forever,
            kwargs={"poll_interval": 0.05},
            daemon=True,
        )
        self.thread.start()

    def close(self) -> None:
        self.controller.stop()
        try:
            self.httpd.shutdown()
        except Exception:  # noqa: BLE001 - best-effort cleanup
            pass
        self.httpd.server_close()


class HostProcess:
    def __init__(
        self,
        command: list[str],
        root: Path,
        workflows: Path,
        ui: Path,
        runtime_url: str,
        request_timeout: str,
    ) -> None:
        self.command = command
        self.root = root
        self.data_dir = root / "data"
        self.workflows = workflows
        self.ui = ui
        self.runtime_url = runtime_url
        self.request_timeout = request_timeout
        self.process: subprocess.Popen[bytes] | None = None
        self.port = 0
        self.log_path = root / "host.log"

    @property
    def base_url(self) -> str:
        return f"http://127.0.0.1:{self.port}"

    def start(self) -> None:
        self.port = free_port()
        env = os.environ.copy()
        env.update(
            {
                "STORYFORGE__INFERENCE__BASEADDRESS": self.runtime_url,
                "STORYFORGE__INFERENCE__BEARERTOKEN": RUNTIME_TOKEN,
                "STORYFORGE__INFERENCE__REQUESTTIMEOUT": self.request_timeout,
                "STORYFORGE__RATELIMITING__ENABLED": "false",
                "DOTNET_NOLOGO": "1",
                "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            }
        )
        self.data_dir.mkdir(parents=True, exist_ok=True)
        self.ui.mkdir(parents=True, exist_ok=True)
        (self.ui / "index.html").write_text(
            '<!doctype html><div id="root"></div>', encoding="utf-8"
        )
        log_handle = open(self.log_path, "ab")  # noqa: SIM115 - passed to child
        try:
            self.process = subprocess.Popen(
                [
                    *self.command,
                    "web",
                    "--data",
                    str(self.data_dir),
                    "--workflows",
                    str(self.workflows),
                    "--ui",
                    str(self.ui),
                    "--host",
                    "127.0.0.1",
                    "--port",
                    str(self.port),
                ],
                cwd=str(ROOT),
                env=env,
                stdout=log_handle,
                stderr=subprocess.STDOUT,
                stdin=subprocess.DEVNULL,
            )
        finally:
            log_handle.close()
        try:
            wait_for(self._ready, "the host", timeout=45.0, interval=0.2)
        except Exception:
            self.stop()
            raise

    def _ready(self) -> bool:
        if self.process is not None and self.process.poll() is not None:
            raise RuntimeError(
                "The host exited before ready: "
                + sanitize_text(self.log_tail())
            )
        result = ApiClient(self).request("GET", "/api/info", timeout=2.0)
        return result.status == 200

    def log_tail(self, limit: int = 4000) -> str:
        try:
            text = self.log_path.read_text(encoding="utf-8", errors="replace")
        except OSError:
            return ""
        return text[-limit:]

    def stop(self) -> None:
        process = self.process
        if process is None or process.poll() is not None:
            return
        process.terminate()
        try:
            process.wait(timeout=5.0)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(timeout=5.0)

    def kill(self) -> None:
        process = self.process
        if process is None or process.poll() is not None:
            return
        process.kill()
        process.wait(timeout=10.0)


def create_project(api: ApiClient, name: str) -> str:
    response = api.json(
        "POST", "/api/projects", {"name": name, "description": name}
    )
    return str(response["projectId"])


def start_run(api: ApiClient, project_id: str) -> str:
    response = api.json(
        "POST",
        "/api/runs",
        {
            "projectId": project_id,
            "workflowId": WORKFLOW_ID,
            "version": WORKFLOW_VERSION,
            "inputs": {"brief": {"title": "Reliability benchmark"}},
        },
    )
    return str(response["runId"])


def wait_for_run_terminal(
    api: ApiClient, run_id: str, timeout: float = 20.0
) -> dict[str, Any]:
    def check() -> dict[str, Any] | None:
        result = api.request("GET", f"/api/runs/{run_id}", timeout=5.0)
        if result.status != 200:
            return None
        detail = result.json()
        if detail.get("status") in ("succeeded", "failed", "cancelled"):
            return detail
        return None

    detail = wait_for(check, f"run {run_id} to finish", timeout=timeout, interval=0.1)
    return dict(detail)
