"""Benchmark workload, failure, integrity, and workflow fixture phases."""

from __future__ import annotations

import concurrent.futures
import http.client
import json
import sqlite3
import threading
import time
import urllib.request
import uuid
from pathlib import Path
from typing import Any

try:
    from scripts.reliability_benchmark_support import (
        RUNTIME_TOKEN,
        WORKFLOW_ID,
        WORKFLOW_VERSION,
        ApiClient,
        HostProcess,
        RuntimeController,
        create_project,
        sanitize_text,
        start_run,
        summarize_latencies,
        wait_for_run_terminal,
    )
except ModuleNotFoundError:
    from reliability_benchmark_support import (
        RUNTIME_TOKEN,
        WORKFLOW_ID,
        WORKFLOW_VERSION,
        ApiClient,
        HostProcess,
        RuntimeController,
        create_project,
        sanitize_text,
        start_run,
        summarize_latencies,
        wait_for_run_terminal,
    )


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
