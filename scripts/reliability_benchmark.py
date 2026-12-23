#!/usr/bin/env python3
"""Repeatable load, failure-injection and recovery benchmark for StoryForge.

The script starts a real host on a temporary data directory plus a small
loopback runtime stub. It measures a representative single-host workload,
injects runtime faults, exercises SSE reconnect and real process kill/restart
recovery, checks SQLite and audit integrity, and writes a sanitized report.
It uses only the Python standard library and does not need network access.

Usage:
  python scripts/reliability_benchmark.py --quick
  python scripts/reliability_benchmark.py --requests 240 --concurrency 8 \
      --output docs/reports/reliability-load.json \
      --markdown docs/reports/reliability-load.md

The exit code is 0 only when every pass threshold holds. Use --keep to keep
the temporary directory for local debugging.
"""

from __future__ import annotations

import argparse
import concurrent.futures
import http.client
import json
import os
import platform
import shutil
import socket
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.request
import uuid
from datetime import UTC, datetime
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


class RuntimeServer:
    def __init__(self, controller: RuntimeController) -> None:
        self.controller = controller
        server_controller = controller

        class Handler(BaseHTTPRequestHandler):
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

        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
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


def upload_download_phase(
    api: ApiClient,
    project_id: str,
    iterations: int,
) -> dict[str, Any]:
    latencies: list[float] = []
    errors = 0
    details: list[str] = []
    content = (b"StoryForge reliability benchmark upload.\n" * 32)
    for index in range(iterations):
        boundary = "----storyforge-bench-" + uuid.uuid4().hex
        body = (
            f"--{boundary}\r\n"
            'Content-Disposition: form-data; name="file"; '
            f'filename="bench-{index}.txt"\r\n'
            "Content-Type: text/plain\r\n\r\n"
        ).encode() + content + f"\r\n--{boundary}--\r\n".encode()
        url = f"{api._host.base_url}/api/projects/{project_id}/uploads"
        request = urllib.request.Request(
            url,
            data=body,
            method="POST",
            headers={
                "Content-Type": f"multipart/form-data; boundary={boundary}",
            },
        )
        start = time.perf_counter()
        try:
            with urllib.request.urlopen(request, timeout=15) as response:
                upload_json = json.loads(
                    response.read().decode("utf-8", errors="replace")
                )
            artifact_id = upload_json.get("artifactId")
            if not artifact_id:
                raise RuntimeError("Upload response carried no artifactId.")
            download = api.request(
                "GET",
                f"/api/projects/{project_id}/uploads/{artifact_id}",
                timeout=15,
            )
            elapsed = (time.perf_counter() - start) * 1000
            if download.status != 200 or download.text.encode("utf-8") != content:
                raise RuntimeError(
                    f"Download returned {download.status} with mismatched bytes."
                )
            latencies.append(elapsed)
        except Exception as exc:  # noqa: BLE001 - counted as a failed iteration
            errors += 1
            details.append(type(exc).__name__)
    return {
        "iterations": iterations,
        "latency": summarize_latencies(latencies),
        "error_rate": errors / iterations if iterations else 0.0,
        "errors": errors,
        "error_types": sorted(set(details)),
    }


def load_phase(
    api: ApiClient,
    host: HostProcess,
    requests: int,
    concurrency: int,
    duration: float,
) -> dict[str, Any]:
    records: list[tuple[str, int | None, float, str | None]] = []
    lock = threading.Lock()
    start_storage = directory_size(host.data_dir)

    def worker(worker_id: int, count: int, deadline: float | None) -> None:
        index = 0
        while True:
            if deadline is not None:
                if time.monotonic() >= deadline:
                    break
            elif index >= count:
                break
            kind = (worker_id * 7 + index) % 5
            if kind == 0:
                result = api.request("GET", "/api/workflows")
                name = "workflows.list"
            elif kind == 1:
                name = "projects.create"
                result = api.request(
                    "POST",
                    "/api/projects",
                    {
                        "name": f"Bench load {worker_id}-{index}-{uuid.uuid4().hex[:8]}",
                        "description": "Reliability benchmark project",
                    },
                )
            elif kind == 2:
                result = api.request("GET", "/api/health/ready")
                name = "health.ready"
            elif kind == 3:
                result = api.request("GET", "/api/settings")
                name = "settings.read"
            else:
                result = api.request("GET", "/api/runs?limit=20")
                name = "runs.list"
            ok = result.status is not None and 200 <= result.status < 300
            with lock:
                records.append(
                    (
                        name,
                        result.status,
                        result.elapsed_ms,
                        None if ok else (result.error or result.text[:120]),
                    )
                )
            index += 1

    start = time.monotonic()
    deadline = start + duration if duration > 0 else None
    with concurrent.futures.ThreadPoolExecutor(
        max_workers=concurrency
    ) as executor:
        futures = []
        for worker_id in range(concurrency):
            share = requests // concurrency
            if worker_id < requests % concurrency:
                share += 1
            futures.append(
                executor.submit(worker, worker_id, share, deadline)
            )
        for future in futures:
            future.result()
    elapsed_s = max(0.0001, time.monotonic() - start)
    end_storage = directory_size(host.data_dir)
    latencies = [item[2] for item in records]
    errors = sum(1 for item in records if item[3] is not None)
    by_endpoint: dict[str, dict[str, Any]] = {}
    for name in sorted({item[0] for item in records}):
        subset = [item for item in records if item[0] == name]
        endpoint_latencies = [item[2] for item in subset]
        endpoint_errors = sum(1 for item in subset if item[3] is not None)
        by_endpoint[name] = {
            "count": len(subset),
            "errors": endpoint_errors,
            "latency": summarize_latencies(endpoint_latencies),
        }
    return {
        "requests": len(records),
        "concurrency": concurrency,
        "elapsed_seconds": round(elapsed_s, 3),
        "throughput_requests_per_second": round(len(records) / elapsed_s, 2),
        "errors": errors,
        "error_rate": errors / len(records) if records else 0.0,
        "latency": summarize_latencies(latencies),
        "by_endpoint": by_endpoint,
        "storage_growth_bytes": end_storage - start_storage,
    }


def serialization_phase(
    api: ApiClient,
    runtime: RuntimeController,
    runs: int,
    delay: float,
) -> dict[str, Any]:
    runtime.set_mode("delay", delay=delay)
    runtime.reset_stats()
    project_id = create_project(api, "Bench serialization")
    start_latencies: list[float] = []
    run_ids: list[str] = []
    start_times: dict[str, float] = {}

    def start_one(index: int) -> None:
        started = time.perf_counter()
        result = api.request(
            "POST",
            "/api/runs",
            {
                "projectId": project_id,
                "workflowId": WORKFLOW_ID,
                "version": WORKFLOW_VERSION,
                "inputs": {"brief": {"title": f"Queued {index}"}},
            },
            timeout=15,
        )
        elapsed = (time.perf_counter() - started) * 1000
        if result.status != 202:
            raise RuntimeError(
                f"Queued run {index} returned {result.status}: "
                f"{sanitize_text(result.text[:300])}"
            )
        run_id = str(result.json()["runId"])
        start_latencies.append(elapsed)
        run_ids.append(run_id)
        start_times[run_id] = time.monotonic()

    with concurrent.futures.ThreadPoolExecutor(max_workers=runs) as executor:
        list(executor.map(start_one, range(runs)))
    completions: list[float] = []
    for run_id in run_ids:
        detail = wait_for_run_terminal(api, run_id, timeout=30.0)
        if detail.get("status") != "succeeded":
            raise RuntimeError(
                f"Queued run {run_id} ended as {detail.get('status')}: "
                f"{sanitize_text(str(detail.get('error') or ''))}"
            )
        completions.append(
            (time.monotonic() - start_times[run_id]) * 1000
        )
    return {
        "runs": runs,
        "step_delay_ms": round(delay * 1000),
        "start_latency": summarize_latencies(start_latencies),
        "completion_latency": summarize_latencies(completions),
        "max_parallel_steps": runtime.max_active_steps,
        "runtime_step_calls": runtime.step_calls,
    }


def failure_injection_phase(
    api: ApiClient,
    runtime: RuntimeController,
    host: HostProcess,
) -> dict[str, Any]:
    cases = [
        ("500", "HTTP 500"),
        ("429", "HTTP 429"),
        ("malformed", "invalid JSON"),
        ("timeout", "did not answer before the step timeout"),
    ]
    failures: list[str] = []
    details: list[dict[str, Any]] = []
    for mode, expected_error in cases:
        runtime.set_mode(mode)
        project_id = create_project(api, f"Bench failure {mode}")
        run_id = start_run(api, project_id)
        terminal = wait_for_run_terminal(api, run_id, timeout=15.0)
        error = str(terminal.get("error") or "")
        raw = json.dumps(terminal, ensure_ascii=False)
        checks = {
            "failed_status": terminal.get("status") == "failed",
            "expected_error": expected_error.lower() in error.lower(),
            "no_token": RUNTIME_TOKEN not in raw and RUNTIME_TOKEN not in error,
            "no_temp_path": str(host.root) not in raw and str(host.root) not in error,
        }
        events = api.request("GET", f"/api/runs/{run_id}/events", timeout=10)
        checks["run_failed_event"] = (
            events.status == 200 and '"run.failed"' in events.text
        )
        audit = api.request(
            "GET", "/api/audit/events?eventType=run.started&limit=200", timeout=10
        )
        checks["audit_run_started"] = (
            audit.status == 200
            and run_id in audit.text
            and RUNTIME_TOKEN not in audit.text
            and str(host.root) not in audit.text
        )
        runtime.set_mode("success")
        retry_started = time.perf_counter()
        retry = api.request(
            "POST", f"/api/runs/{run_id}/steps/draft/retry", timeout=15
        )
        checks["retry_accepted"] = retry.status == 200
        recovered = wait_for_run_terminal(api, run_id, timeout=15.0)
        recovery_ms = (time.perf_counter() - retry_started) * 1000
        checks["retry_succeeded"] = recovered.get("status") == "succeeded"
        failed_checks = [name for name, passed in checks.items() if not passed]
        if failed_checks:
            failures.append(f"{mode}: {', '.join(failed_checks)}")
        details.append(
            {
                "mode": mode,
                "error": sanitize_text(error[:240]),
                "checks": checks,
                "recovery_ms": round(recovery_ms, 2),
            }
        )
    runtime.set_mode("success")
    return {
        "cases": details,
        "failures": len(failures),
        "failure_details": failures,
    }


def sse_reconnect_phase(
    api: ApiClient,
    runtime: RuntimeController,
    host: HostProcess,
    delay: float,
) -> dict[str, Any]:
    runtime.set_mode("delay", delay=delay)
    project_id = create_project(api, "Bench SSE")
    run_id = start_run(api, project_id)
    first_events, last_id, first_status = read_sse(
        host, run_id, last_id=None, stop_after_one=True, timeout=8.0
    )
    reconnect_started = time.perf_counter()
    second_events, second_id, second_status = read_sse(
        host, run_id, last_id=last_id, timeout=15.0
    )
    reconnect_ms = (time.perf_counter() - reconnect_started) * 1000
    terminal = wait_for_run_terminal(api, run_id, timeout=15.0)
    all_events = first_events + second_events
    sequences = [
        int(event["sequence"])
        for event in all_events
        if isinstance(event.get("sequence"), (int, float))
    ]
    types = [str(event.get("type") or "") for event in all_events]
    failures: list[str] = []
    if first_status != 200 or not first_events or last_id is None:
        failures.append("first SSE connection returned no events")
    if second_status not in (200, 204):
        failures.append(f"reconnect returned HTTP {second_status}")
    if any(seq <= (last_id or 0) for seq in sequences[len(first_events):]):
        failures.append("reconnect repeated events at or before Last-Event-ID")
    if sequences != sorted(sequences) or len(sequences) != len(set(sequences)):
        failures.append("SSE sequence numbers are duplicated or out of order")
    if terminal.get("status") != "succeeded":
        failures.append(f"run ended as {terminal.get('status')}")
    if "run.succeeded" not in types:
        failures.append("run.succeeded event is missing")
    runtime.set_mode("success")
    return {
        "first_connection_status": first_status,
        "reconnect_status": second_status,
        "first_event_count": len(first_events),
        "reconnect_event_count": len(second_events),
        "last_event_id": second_id,
        "reconnect_ms": round(reconnect_ms, 2),
        "event_types": types,
        "failures": len(failures),
        "failure_details": failures,
    }


def read_sse(
    host: HostProcess,
    run_id: str,
    last_id: int | None,
    stop_after_one: bool = False,
    timeout: float = 10.0,
) -> tuple[list[dict[str, Any]], int | None, int]:
    events: list[dict[str, Any]] = []
    current_id = last_id
    connection = http.client.HTTPConnection(
        "127.0.0.1", host.port, timeout=timeout
    )
    status = 0
    try:
        headers = {"Accept": "text/event-stream"}
        if last_id is not None:
            headers["Last-Event-ID"] = str(last_id)
        connection.request("GET", f"/api/runs/{run_id}/events", headers=headers)
        response = connection.getresponse()
        status = response.status
        if status != 200:
            return events, current_id, status
        while True:
            raw_line = response.readline()
            if not raw_line:
                break
            line = raw_line.decode("utf-8", errors="replace").strip()
            if line.startswith("id:"):
                try:
                    current_id = int(line.split(":", 1)[1].strip())
                except ValueError:
                    pass
            elif line.startswith("data:"):
                payload = line.split(":", 1)[1].strip()
                try:
                    events.append(json.loads(payload))
                except json.JSONDecodeError:
                    pass
                if stop_after_one and events:
                    break
    except (OSError, TimeoutError, http.client.HTTPException):
        pass
    finally:
        connection.close()
    return events, current_id, status


def restart_recovery_phase(
    host: HostProcess,
    runtime: RuntimeController,
    command: list[str],
    root: Path,
    workflows: Path,
    ui: Path,
    runtime_url: str,
    request_timeout: str,
) -> tuple[HostProcess, dict[str, Any]]:
    failures: list[str] = []
    api = ApiClient(host)
    project_id = create_project(api, "Bench restart")
    upload = upload_download_phase(api, project_id, 1)
    if upload["errors"]:
        failures.append("seed upload failed before kill")
    import_result = api.request(
        "POST",
        "/api/operations/definition-samples/import",
        {"sampleKey": "professional-services", "version": "v1"},
        headers={"Idempotency-Key": f"bench-import-{uuid.uuid4().hex}"},
    )
    if import_result.status != 200:
        failures.append(f"operation sample import returned {import_result.status}")
    operation_result = api.request(
        "POST",
        "/api/operations",
        {
            "operationTypeKey": "engagement",
            "title": "Benchmark restart engagement",
            "fields": {
                "engagement_summary": "Restart recovery",
                "service_line": "advisory",
            },
        },
        headers={"Idempotency-Key": f"bench-op-{uuid.uuid4().hex}"},
    )
    operation_id = ""
    if operation_result.status == 201:
        operation_id = str(operation_result.json().get("operationId") or "")
    else:
        failures.append(
            f"operation create returned {operation_result.status}"
        )

    runtime.set_mode("delay", delay=8.0)
    run_id = start_run(api, project_id)
    wait_for(
        lambda: runtime.active_steps >= 1,
        "the in-flight runtime step",
        timeout=8.0,
        interval=0.05,
    )
    host.kill()
    runtime.set_mode("success")
    runtime.reset_stats()

    # Hard kill leaves a live lease row. Expire it in the database to model the
    # documented lease timeout, then let the restarted host take over.
    database = host.data_dir / "runs.db"
    conn = sqlite3.connect(str(database))
    try:
        conn.execute(
            "UPDATE run_leases SET expires_at = ? WHERE run_id = ?",
            ("2000-01-01T00:00:00.0000000+00:00", run_id),
        )
        conn.commit()
    finally:
        conn.close()

    restarted = HostProcess(
        command, root, workflows, ui, runtime_url, request_timeout
    )
    restarted.start()
    new_api = ApiClient(restarted)
    recovery_started = time.perf_counter()
    project_check = new_api.request("GET", f"/api/projects/{project_id}", timeout=10)
    if project_check.status != 200:
        failures.append(f"project missing after restart: {project_check.status}")
    if operation_id:
        operation_check = new_api.request(
            "GET", f"/api/operations/{operation_id}", timeout=10
        )
        if operation_check.status != 200:
            failures.append(
                f"operation missing after restart: {operation_check.status}"
            )
    detail = new_api.request("GET", f"/api/runs/{run_id}", timeout=10)
    if detail.status != 200:
        failures.append(f"run missing after restart: {detail.status}")
    run_resumed = False
    try:
        # The restarted host sweeps interrupted runs as soon as it starts. If
        # it has not picked the run up yet, request an explicit resume; a 409
        # means the sweep already owns or finished it.
        def resumed_run() -> dict[str, Any] | None:
            check = new_api.request("GET", f"/api/runs/{run_id}", timeout=5)
            if check.status != 200:
                return None
            body = check.json()
            if body.get("status") in ("succeeded", "failed", "cancelled"):
                return body
            return None

        terminal = None
        deadline = time.monotonic() + 1.0
        while time.monotonic() < deadline and terminal is None:
            terminal = resumed_run()
            if terminal is None:
                time.sleep(0.05)
        if terminal is None:
            resume = new_api.request(
                "POST", f"/api/runs/{run_id}/resume", timeout=15
            )
            if resume.status not in (202, 409):
                failures.append(
                    f"resume after restart returned {resume.status}"
                )
        if terminal is None:
            terminal = wait_for_run_terminal(new_api, run_id, timeout=20.0)
        if terminal.get("status") != "succeeded":
            failures.append(
                f"resumed run ended as {terminal.get('status')}"
            )
        else:
            run_resumed = True
    except TimeoutError:
        failures.append("resumed run did not finish")
    recovery_ms = (time.perf_counter() - recovery_started) * 1000
    runtime.set_mode("success")
    return restarted, {
        "project_preserved": project_check.status == 200,
        "operation_preserved": (
            operation_check.status == 200
            if operation_id
            else False
        ),
        "run_resumed": run_resumed,
        "recovery_ms": round(recovery_ms, 2),
        "failures": len(failures),
        "failure_details": failures,
    }


def database_busy_phase(
    api: ApiClient, host: HostProcess, hold_seconds: float = 0.4
) -> dict[str, Any]:
    """Hold a SQLite write lock briefly while a host write waits and succeeds."""
    failures: list[str] = []
    database = host.data_dir / "runs.db"
    connection = sqlite3.connect(
        str(database), timeout=5.0, isolation_level=None, check_same_thread=False
    )
    connection.execute("BEGIN IMMEDIATE")
    released = threading.Event()

    def release() -> None:
        time.sleep(hold_seconds)
        connection.execute("COMMIT")
        connection.close()
        released.set()

    holder = threading.Thread(target=release, daemon=True)
    holder.start()
    result = api.request(
        "POST",
        "/api/projects",
        {
            "name": f"Bench locked {uuid.uuid4().hex[:8]}",
            "description": "Waited for a short SQLite write lock",
        },
        timeout=10.0,
    )
    holder.join(timeout=5.0)
    released_ok = released.is_set()
    if not released_ok:
        try:
            connection.execute("ROLLBACK")
            connection.close()
        except sqlite3.Error:
            pass
    if result.status != 201:
        failures.append(
            f"write under lock returned {result.status}: "
            f"{sanitize_text(result.error or result.text[:120])}"
        )
    if result.elapsed_ms < hold_seconds * 500:
        failures.append("write did not wait for the held lock")
    return {
        "hold_ms": round(hold_seconds * 1000),
        "write_latency_ms": round(result.elapsed_ms, 2),
        "write_status": result.status,
        "lock_released": released_ok,
        "failures": len(failures),
        "failure_details": failures,
    }


def integrity_phase(host: HostProcess) -> dict[str, Any]:
    failures: list[str] = []
    databases: list[str] = []
    for path in sorted(host.data_dir.glob("*.db")):
        databases.append(path.name)
        try:
            connection = sqlite3.connect(str(path))
            try:
                row = connection.execute("PRAGMA integrity_check;").fetchone()
                if not row or str(row[0]).lower() != "ok":
                    failures.append(f"{path.name}: {row[0] if row else 'no result'}")
            finally:
                connection.close()
        except sqlite3.Error as exc:
            failures.append(f"{path.name}: {type(exc).__name__}")
    api = ApiClient(host)
    audit = api.request("GET", "/api/audit/integrity", timeout=10)
    audit_valid = False
    if audit.status == 200:
        try:
            audit_valid = bool(audit.json().get("valid"))
        except Exception:  # noqa: BLE001
            audit_valid = False
    if not audit_valid:
        failures.append(f"audit integrity endpoint returned {audit.status}")
    return {
        "databases": databases,
        "audit_valid": audit_valid,
        "failures": len(failures),
        "failure_details": failures,
    }


def directory_size(path: Path) -> int:
    total = 0
    if not path.exists():
        return 0
    for entry in path.rglob("*"):
        try:
            if entry.is_file():
                total += entry.stat().st_size
        except OSError:
            pass
    return total


def write_workflow_package(workflows: Path) -> None:
    package = workflows / WORKFLOW_ID
    models = package / "models"
    models.mkdir(parents=True, exist_ok=True)
    (package / "workflow.yaml").write_text(
        f"""schema: storyforge.workflow/v2
id: {WORKFLOW_ID}
name: Reliability step
version: {WORKFLOW_VERSION}
description: Generates one text output for the reliability benchmark.
runtime:
  contract: storyforge.workflow-runtime/v1
requirements:
  capabilities:
    - text-generation@1.0.0
inputs:
  - name: brief
    model: models/brief.yaml
    required: true
    description: The brief.
models:
  - path: models/brief.yaml
  - path: models/text.yaml
steps:
  - id: draft
    uses: text.generate@1.0.0
    description: Draft the text.
    config:
      instruction: Write one line.
      template: "{{{{instruction}}}}"
      format: text
    inputs:
      - name: request
        model: models/brief.yaml
        from: inputs.brief
    outputs:
      - name: text
        model: models/text.yaml
""",
        encoding="utf-8",
    )
    (models / "brief.yaml").write_text(
        """schema: storyforge.data-model/v1
id: benchmark-brief
name: Benchmark brief
version: 1.0.0
kind: object
description: A brief.
fields:
  - name: title
    type: string
    required: true
    description: The title.
""",
        encoding="utf-8",
    )
    (models / "text.yaml").write_text(
        """schema: storyforge.data-model/v1
id: benchmark-text
name: Benchmark text
version: 1.0.0
kind: text
description: Generated text.
""",
        encoding="utf-8",
    )


def render_markdown(report: dict[str, Any]) -> str:
    env = report["environment"]
    load = report["measurements"]["load"]
    uploads = report["measurements"]["uploads"]
    serial = report["measurements"]["serialization"]
    failures = report["measurements"]["failure_injection"]
    sse = report["measurements"]["sse"]
    restart = report["measurements"]["restart"]
    busy = report["measurements"]["database_busy"]
    integrity = report["measurements"]["integrity"]
    changed = " (working tree had local changes)" if report.get("working_tree_dirty") else ""
    lines = [
        "# Reliability and load acceptance report",
        "",
        f"- Date: {report['generated_at']}",
        f"- Base commit: `{report['base_commit']}`{changed}",
        f"- Result: {'PASS' if report['pass'] else 'FAIL'}",
        "",
        "## Environment",
        "",
        f"- OS: {env['os']}",
        f"- CPU count: {env['cpu_count']}",
        f"- Python: {env['python']}",
        f"- .NET SDK: {env['dotnet_sdk']}",
        f"- Host binary: `{env['host_binary']}`",
        f"- Runtime request timeout: {env['runtime_request_timeout']}",
        "",
        "## Agreed pass thresholds",
        "",
        "| Metric | Threshold |",
        "| --- | --- |",
    ]
    for key, value in report["thresholds"].items():
        lines.append(f"| `{key}` | {value} |")
    lines += [
        "",
        "## Load workload",
        "",
        "| Metric | Value |",
        "| --- | --- |",
        f"| Requests | {load['requests']} |",
        f"| Concurrency | {load['concurrency']} |",
        f"| Elapsed (s) | {load['elapsed_seconds']} |",
        f"| Throughput (req/s) | {load['throughput_requests_per_second']} |",
        f"| Errors / error rate | {load['errors']} / {load['error_rate']:.4f} |",
        f"| Latency p50 / p95 / p99 (ms) | {load['latency']['p50_ms']} / "
        f"{load['latency']['p95_ms']} / {load['latency']['p99_ms']} |",
        f"| Latency max (ms) | {load['latency']['max_ms']} |",
        f"| Storage growth (bytes) | {load['storage_growth_bytes']} |",
        "",
        "| Endpoint | Count | Errors | p50 ms | p95 ms |",
        "| --- | --- | --- | --- | --- |",
    ]
    for name, item in load["by_endpoint"].items():
        lines.append(
            f"| `{name}` | {item['count']} | {item['errors']} | "
            f"{item['latency']['p50_ms']} | {item['latency']['p95_ms']} |"
        )
    lines += [
        "",
        "## Upload and download",
        "",
        f"- Iterations: {uploads['iterations']}",
        f"- Errors: {uploads['errors']} (rate {uploads['error_rate']:.4f})",
        f"- Latency p50 / p95 (ms): {uploads['latency']['p50_ms']} / "
        f"{uploads['latency']['p95_ms']}",
        "",
        "## Queued runs and serialization",
        "",
        f"- Runs queued: {serial['runs']}",
        f"- Runtime step delay: {serial['step_delay_ms']} ms",
        f"- Start latency p95 (ms): {serial['start_latency']['p95_ms']}",
        f"- Completion latency p50 / p95 (ms): "
        f"{serial['completion_latency']['p50_ms']} / "
        f"{serial['completion_latency']['p95_ms']}",
        f"- Max parallel runtime steps observed: {serial['max_parallel_steps']}",
        f"- Runtime step calls: {serial['runtime_step_calls']}",
        "",
        "## Failure injection",
        "",
        "| Mode | Run failed safely | Retry succeeded | Recovery ms |",
        "| --- | --- | --- | --- |",
    ]
    for case in failures["cases"]:
        checks = case["checks"]
        lines.append(
            f"| `{case['mode']}` | "
            f"{checks.get('failed_status') and checks.get('no_token')} | "
            f"{checks.get('retry_succeeded')} | {case['recovery_ms']} |"
        )
    lines += [
        f"- Failures: {failures['failures']}",
        "",
        "## SSE reconnect",
        "",
        f"- First connection status: {sse['first_connection_status']}",
        f"- Reconnect status: {sse['reconnect_status']}",
        f"- Events before / after reconnect: {sse['first_event_count']} / "
        f"{sse['reconnect_event_count']}",
        f"- Reconnect duration (ms): {sse['reconnect_ms']}",
        f"- Failures: {sse['failures']}",
        "",
        "## Database write lock",
        "",
        f"- Lock held (ms): {busy['hold_ms']}",
        f"- Write latency (ms): {busy['write_latency_ms']}",
        f"- Write status: {busy['write_status']}",
        f"- Lock released: {busy['lock_released']}",
        f"- Failures: {busy['failures']}",
        "",
        "## Kill and restart recovery",
        "",
        f"- Project preserved: {restart['project_preserved']}",
        f"- Operation preserved: {restart['operation_preserved']}",
        f"- Run resumed: {restart['run_resumed']}",
        f"- Recovery duration (ms): {restart['recovery_ms']}",
        f"- Failures: {restart['failures']}",
        "",
        "## Integrity",
        "",
        f"- Databases checked: {', '.join(integrity['databases']) or '(none)'}",
        f"- Audit integrity valid: {integrity['audit_valid']}",
        f"- Failures: {integrity['failures']}",
        "",
        "## Threshold result",
        "",
    ]
    if report["violations"]:
        lines += [f"- FAIL: {item}" for item in report["violations"]]
    else:
        lines.append("- PASS: every agreed threshold held.")
    lines += [
        "",
        "## Scope and limits",
        "",
        "- The runtime is a deterministic loopback stub, not a real provider or",
        "  media engine. Results measure host overhead and failure handling only.",
        "- This is one local host with one serialized run gate; it is not a",
        "  multi-host, clustered or scale benchmark.",
        "- A short SQLite write lock checks busy handling; a full disk, a read-only",
        "  filesystem and an in-flight operations outbox dispatch are not injected",
        "  here. Operations record persistence across a kill is checked.",
        "- This branch adds reliability tests, this benchmark and documentation;",
        "  the host binary measured here was built from the base commit.",
        "- Generated by `scripts/reliability_benchmark.py`; rerun it on the",
        "  target machine instead of copying these numbers to another host.",
        "",
    ]
    return "\n".join(lines)


def git_value(*args: str) -> str:
    try:
        completed = subprocess.run(
            ["git", *args],
            cwd=str(ROOT),
            capture_output=True,
            text=True,
            timeout=10,
            check=False,
        )
    except (OSError, subprocess.SubprocessError):
        return ""
    return completed.stdout.strip()


def dotnet_version(repo: Path) -> str:
    try:
        completed = subprocess.run(
            ["dotnet", "--version"],
            cwd=str(repo / "dotnet"),
            capture_output=True,
            text=True,
            timeout=20,
            check=False,
        )
    except (OSError, subprocess.SubprocessError):
        return "unavailable"
    return completed.stdout.strip() or "unavailable"


def build_argument_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Run the StoryForge reliability benchmark."
    )
    parser.add_argument(
        "--host-dll",
        type=Path,
        default=DEFAULT_HOST_DLL,
        help="Path to StoryForge.App.dll (default: built Release output).",
    )
    parser.add_argument(
        "--app",
        type=Path,
        default=None,
        help="Path to a packaged StoryForge.App executable instead of a DLL.",
    )
    parser.add_argument("--requests", type=int, default=120)
    parser.add_argument("--concurrency", type=int, default=4)
    parser.add_argument(
        "--duration",
        type=float,
        default=0.0,
        help="If positive, run the load phase for this many seconds.",
    )
    parser.add_argument(
        "--quick",
        action="store_true",
        help="Use a smaller workload for a local smoke check.",
    )
    parser.add_argument("--json", action="store_true")
    parser.add_argument("--markdown", action="store_true")
    parser.add_argument("--output", type=Path, default=None)
    parser.add_argument(
        "--output-markdown", type=Path, default=None
    )
    parser.add_argument("--keep", action="store_true")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_argument_parser().parse_args(argv)
    if args.quick:
        if args.requests == 120:
            args.requests = 40
        if args.concurrency == 4:
            args.concurrency = 2
    requests = max(1, args.requests)
    concurrency = max(1, args.concurrency)
    if args.quick:
        run_delay = 0.08
        sse_delay = 0.35
        request_timeout = "00:00:01"
    else:
        run_delay = 0.20
        sse_delay = 0.80
        request_timeout = "00:00:02"

    command = (
        [str(args.app)]
        if args.app is not None
        else ["dotnet", str(args.host_dll)]
    )
    if args.app is None and not args.host_dll.is_file():
        print(
            f"reliability_benchmark: host DLL not found: {args.host_dll}. "
            "Build dotnet/src/StoryForge.App in Release first.",
            file=sys.stderr,
        )
        return 2

    root = Path(tempfile.mkdtemp(prefix="storyforge-reliability-bench-"))
    workflows = root / "workflows"
    ui = root / "ui"
    write_workflow_package(workflows)
    controller = RuntimeController()
    runtime_server = RuntimeServer(controller)
    host: HostProcess | None = None
    restarted: HostProcess | None = None
    exit_code = 2
    replacements: dict[str, str] = {}
    try:
        host = HostProcess(
            command,
            root,
            workflows,
            ui,
            runtime_server.base_url,
            request_timeout,
        )
        host.start()
        api = ApiClient(host)
        replacements = {
            str(root): "<temp>",
            str(root).replace("\\", "/"): "<temp>",
        }

        upload_project = create_project(api, "Bench uploads")
        uploads = upload_download_phase(api, upload_project, 5 if args.quick else 10)
        load = load_phase(
            api, host, requests, concurrency, args.duration
        )
        serial = serialization_phase(
            api, controller, runs=3 if args.quick else 4, delay=run_delay
        )
        failures = failure_injection_phase(api, controller, host)
        sse = sse_reconnect_phase(api, controller, host, sse_delay)
        busy = database_busy_phase(api, host, 0.15 if args.quick else 0.4)
        restarted, restart = restart_recovery_phase(
            host,
            controller,
            command,
            root,
            workflows,
            ui,
            runtime_server.base_url,
            request_timeout,
        )
        integrity = integrity_phase(restarted)
        measurements: dict[str, Any] = {
            "uploads": uploads,
            "load": load,
            "serialization": serial,
            "failure_injection": failures,
            "sse": sse,
            "database_busy": busy,
            "restart": restart,
            "integrity": integrity,
        }
        violations = evaluate_thresholds(measurements)
        host_binary = (
            args.app.name if args.app is not None else args.host_dll.name
        )
        report: dict[str, Any] = {
            "generated_at": datetime.now(UTC)
            .isoformat()
            .replace("+00:00", "Z"),
            "base_commit": git_value("rev-parse", "--short", "HEAD")
            or "unknown",
            "working_tree_dirty": bool(
                git_value("status", "--porcelain", "--untracked-files=no")
            ),
            "environment": {
                "os": platform.platform(),
                "cpu_count": os.cpu_count(),
                "python": platform.python_version(),
                "dotnet_sdk": dotnet_version(ROOT),
                "host_binary": host_binary,
                "runtime_request_timeout": request_timeout,
            },
            "thresholds": THRESHOLDS,
            "measurements": measurements,
            "violations": violations,
            "pass": not violations,
        }
        report = sanitize_value(report, replacements)
        report_text = json.dumps(report, indent=2)
        markdown_text = sanitize_text(render_markdown(report), replacements)
        if RUNTIME_TOKEN in report_text or RUNTIME_TOKEN in markdown_text:
            raise RuntimeError("Secret redaction failed for the report.")
        if args.output is not None:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(report_text + "\n", encoding="utf-8")
        if args.output_markdown is not None:
            args.output_markdown.parent.mkdir(parents=True, exist_ok=True)
            args.output_markdown.write_text(
                markdown_text + "\n", encoding="utf-8"
            )
        if args.json:
            print(report_text)
        if args.markdown:
            print(markdown_text)
        if not args.json and not args.markdown:
            print(
                f"reliability_benchmark: {'PASS' if report['pass'] else 'FAIL'} "
                f"({len(violations)} threshold violation(s)); "
                f"load p95={load['latency']['p95_ms']} ms, "
                f"p99={load['latency']['p99_ms']} ms, "
                f"error_rate={load['error_rate']:.4f}, "
                f"max_parallel_steps={serial['max_parallel_steps']}"
            )
        exit_code = 0 if report["pass"] else 1
    except Exception as exc:  # noqa: BLE001 - report a clean failure
        message = sanitize_text(str(exc), replacements)
        if host is not None:
            tail = sanitize_text(host.log_tail(), replacements)
            if tail:
                print(tail, file=sys.stderr)
        print(f"reliability_benchmark: {message}", file=sys.stderr)
        exit_code = 2
    finally:
        controller.set_mode("success")
        if restarted is not None:
            restarted.stop()
        if host is not None:
            host.stop()
        runtime_server.close()
        if args.keep:
            print(
                f"reliability_benchmark: kept temporary directory {root}",
                file=sys.stderr,
            )
        else:
            shutil.rmtree(root, ignore_errors=True)
    return exit_code


if __name__ == "__main__":
    raise SystemExit(main())
