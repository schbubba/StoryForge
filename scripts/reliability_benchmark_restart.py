"""Kill and restart recovery phase helpers for the reliability benchmark."""

from __future__ import annotations

import sqlite3
import time
import uuid
from pathlib import Path
from typing import Any

try:
    from scripts.reliability_benchmark_phases import upload_download_phase
    from scripts.reliability_benchmark_support import (
        ApiClient,
        HostProcess,
        RuntimeController,
        create_project,
        start_run,
        wait_for,
        wait_for_run_terminal,
    )
except ModuleNotFoundError:
    from reliability_benchmark_phases import upload_download_phase
    from reliability_benchmark_support import (
        ApiClient,
        HostProcess,
        RuntimeController,
        create_project,
        start_run,
        wait_for,
        wait_for_run_terminal,
    )


def _seed_restart_project(api: ApiClient, failures: list[str]) -> str:
    project_id = create_project(api, "Bench restart")
    upload = upload_download_phase(api, project_id, 1)
    if upload["errors"]:
        failures.append("seed upload failed before kill")
    return project_id


def _create_restart_operation(api: ApiClient, failures: list[str]) -> str:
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
    if operation_result.status == 201:
        return str(operation_result.json().get("operationId") or "")
    failures.append(f"operation create returned {operation_result.status}")
    return ""


def _start_inflight_run(
    api: ApiClient, runtime: RuntimeController, project_id: str
) -> str:
    runtime.set_mode("delay", delay=8.0)
    run_id = start_run(api, project_id)
    wait_for(
        lambda: runtime.active_steps >= 1,
        "the in-flight runtime step",
        timeout=8.0,
        interval=0.05,
    )
    return run_id


def _expire_run_lease(host: HostProcess, run_id: str) -> None:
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


def _check_restart_preservation(
    new_api: ApiClient,
    project_id: str,
    operation_id: str,
    run_id: str,
    failures: list[str],
) -> tuple[bool, bool]:
    project_check = new_api.request(
        "GET", f"/api/projects/{project_id}", timeout=10
    )
    if project_check.status != 200:
        failures.append(f"project missing after restart: {project_check.status}")
    operation_preserved = False
    if operation_id:
        operation_check = new_api.request(
            "GET", f"/api/operations/{operation_id}", timeout=10
        )
        if operation_check.status != 200:
            failures.append(
                f"operation missing after restart: {operation_check.status}"
            )
        operation_preserved = operation_check.status == 200
    detail = new_api.request("GET", f"/api/runs/{run_id}", timeout=10)
    if detail.status != 200:
        failures.append(f"run missing after restart: {detail.status}")
    return project_check.status == 200, operation_preserved


def _resume_restarted_run(
    new_api: ApiClient, run_id: str, failures: list[str]
) -> bool:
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
    return run_resumed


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
    project_id = _seed_restart_project(api, failures)
    operation_id = _create_restart_operation(api, failures)
    run_id = _start_inflight_run(api, runtime, project_id)
    host.kill()
    runtime.set_mode("success")
    runtime.reset_stats()
    _expire_run_lease(host, run_id)

    restarted = HostProcess(
        command, root, workflows, ui, runtime_url, request_timeout
    )
    restarted.start()
    new_api = ApiClient(restarted)
    recovery_started = time.perf_counter()
    project_preserved, operation_preserved = _check_restart_preservation(
        new_api, project_id, operation_id, run_id, failures
    )
    run_resumed = _resume_restarted_run(new_api, run_id, failures)
    recovery_ms = (time.perf_counter() - recovery_started) * 1000
    runtime.set_mode("success")
    return restarted, {
        "project_preserved": project_preserved,
        "operation_preserved": operation_preserved,
        "run_resumed": run_resumed,
        "recovery_ms": round(recovery_ms, 2),
        "failures": len(failures),
        "failure_details": failures,
    }
