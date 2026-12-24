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
import shutil
import sys
import tempfile
from pathlib import Path
from typing import Any

try:
    from scripts.reliability_benchmark_phases import database_busy_phase as database_busy_phase
    from scripts.reliability_benchmark_phases import directory_size as directory_size
    from scripts.reliability_benchmark_phases import (
        failure_injection_phase as failure_injection_phase,
    )
    from scripts.reliability_benchmark_phases import integrity_phase as integrity_phase
    from scripts.reliability_benchmark_phases import load_phase as load_phase
    from scripts.reliability_benchmark_phases import read_sse as read_sse
    from scripts.reliability_benchmark_phases import serialization_phase as serialization_phase
    from scripts.reliability_benchmark_phases import sse_reconnect_phase as sse_reconnect_phase
    from scripts.reliability_benchmark_phases import upload_download_phase as upload_download_phase
    from scripts.reliability_benchmark_phases import (
        write_workflow_package as write_workflow_package,
    )
    from scripts.reliability_benchmark_report import assemble_report as assemble_report
    from scripts.reliability_benchmark_report import dotnet_version as dotnet_version
    from scripts.reliability_benchmark_report import emit_report_outputs as emit_report_outputs
    from scripts.reliability_benchmark_report import git_value as git_value
    from scripts.reliability_benchmark_report import render_markdown as render_markdown
    from scripts.reliability_benchmark_report import render_report_text as render_report_text
    from scripts.reliability_benchmark_restart import (
        restart_recovery_phase as restart_recovery_phase,
    )
    from scripts.reliability_benchmark_support import DEFAULT_HOST_DLL as DEFAULT_HOST_DLL
    from scripts.reliability_benchmark_support import HEALTH_BODY as HEALTH_BODY
    from scripts.reliability_benchmark_support import ROOT as ROOT
    from scripts.reliability_benchmark_support import RUNTIME_TOKEN as RUNTIME_TOKEN
    from scripts.reliability_benchmark_support import THRESHOLDS as THRESHOLDS
    from scripts.reliability_benchmark_support import WORKFLOW_ID as WORKFLOW_ID
    from scripts.reliability_benchmark_support import WORKFLOW_VERSION as WORKFLOW_VERSION
    from scripts.reliability_benchmark_support import ApiClient as ApiClient
    from scripts.reliability_benchmark_support import HostProcess as HostProcess
    from scripts.reliability_benchmark_support import HttpResult as HttpResult
    from scripts.reliability_benchmark_support import RuntimeController as RuntimeController
    from scripts.reliability_benchmark_support import RuntimeServer as RuntimeServer
    from scripts.reliability_benchmark_support import create_project as create_project
    from scripts.reliability_benchmark_support import evaluate_thresholds as evaluate_thresholds
    from scripts.reliability_benchmark_support import free_port as free_port
    from scripts.reliability_benchmark_support import percentile as percentile
    from scripts.reliability_benchmark_support import sanitize_text as sanitize_text
    from scripts.reliability_benchmark_support import sanitize_value as sanitize_value
    from scripts.reliability_benchmark_support import start_run as start_run
    from scripts.reliability_benchmark_support import summarize_latencies as summarize_latencies
    from scripts.reliability_benchmark_support import wait_for as wait_for
    from scripts.reliability_benchmark_support import wait_for_run_terminal as wait_for_run_terminal
except ModuleNotFoundError:
    from reliability_benchmark_phases import database_busy_phase as database_busy_phase
    from reliability_benchmark_phases import directory_size as directory_size
    from reliability_benchmark_phases import failure_injection_phase as failure_injection_phase
    from reliability_benchmark_phases import integrity_phase as integrity_phase
    from reliability_benchmark_phases import load_phase as load_phase
    from reliability_benchmark_phases import read_sse as read_sse
    from reliability_benchmark_phases import serialization_phase as serialization_phase
    from reliability_benchmark_phases import sse_reconnect_phase as sse_reconnect_phase
    from reliability_benchmark_phases import upload_download_phase as upload_download_phase
    from reliability_benchmark_phases import write_workflow_package as write_workflow_package
    from reliability_benchmark_report import assemble_report as assemble_report
    from reliability_benchmark_report import dotnet_version as dotnet_version
    from reliability_benchmark_report import emit_report_outputs as emit_report_outputs
    from reliability_benchmark_report import git_value as git_value
    from reliability_benchmark_report import render_markdown as render_markdown
    from reliability_benchmark_report import render_report_text as render_report_text
    from reliability_benchmark_restart import (
        restart_recovery_phase as restart_recovery_phase,
    )
    from reliability_benchmark_support import DEFAULT_HOST_DLL as DEFAULT_HOST_DLL
    from reliability_benchmark_support import HEALTH_BODY as HEALTH_BODY
    from reliability_benchmark_support import ROOT as ROOT
    from reliability_benchmark_support import RUNTIME_TOKEN as RUNTIME_TOKEN
    from reliability_benchmark_support import THRESHOLDS as THRESHOLDS
    from reliability_benchmark_support import WORKFLOW_ID as WORKFLOW_ID
    from reliability_benchmark_support import WORKFLOW_VERSION as WORKFLOW_VERSION
    from reliability_benchmark_support import ApiClient as ApiClient
    from reliability_benchmark_support import HostProcess as HostProcess
    from reliability_benchmark_support import HttpResult as HttpResult
    from reliability_benchmark_support import RuntimeController as RuntimeController
    from reliability_benchmark_support import RuntimeServer as RuntimeServer
    from reliability_benchmark_support import create_project as create_project
    from reliability_benchmark_support import evaluate_thresholds as evaluate_thresholds
    from reliability_benchmark_support import free_port as free_port
    from reliability_benchmark_support import percentile as percentile
    from reliability_benchmark_support import sanitize_text as sanitize_text
    from reliability_benchmark_support import sanitize_value as sanitize_value
    from reliability_benchmark_support import start_run as start_run
    from reliability_benchmark_support import summarize_latencies as summarize_latencies
    from reliability_benchmark_support import wait_for as wait_for
    from reliability_benchmark_support import wait_for_run_terminal as wait_for_run_terminal


__all__ = [
    "DEFAULT_HOST_DLL",
    "HEALTH_BODY",
    "ROOT",
    "RUNTIME_TOKEN",
    "THRESHOLDS",
    "WORKFLOW_ID",
    "WORKFLOW_VERSION",
    "ApiClient",
    "HostProcess",
    "HttpResult",
    "RuntimeController",
    "RuntimeServer",
    "assemble_report",
    "build_argument_parser",
    "create_project",
    "database_busy_phase",
    "directory_size",
    "dotnet_version",
    "emit_report_outputs",
    "evaluate_thresholds",
    "failure_injection_phase",
    "free_port",
    "git_value",
    "integrity_phase",
    "load_phase",
    "main",
    "percentile",
    "read_sse",
    "render_markdown",
    "render_report_text",
    "restart_recovery_phase",
    "sanitize_text",
    "sanitize_value",
    "serialization_phase",
    "sse_reconnect_phase",
    "start_run",
    "summarize_latencies",
    "upload_download_phase",
    "wait_for",
    "wait_for_run_terminal",
    "write_workflow_package",
]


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


def _workload_defaults(
    args: argparse.Namespace,
) -> tuple[int, int, float, float, str]:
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
    return requests, concurrency, run_delay, sse_delay, request_timeout


def _resolve_command(args: argparse.Namespace) -> list[str] | None:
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
        return None
    return command


def _run_phases(
    api: ApiClient,
    host: HostProcess,
    controller: RuntimeController,
    runtime_server: RuntimeServer,
    command: list[str],
    root: Path,
    workflows: Path,
    ui: Path,
    args: argparse.Namespace,
    workload: tuple[int, int, float, float, str],
) -> tuple[dict[str, Any], HostProcess]:
    requests, concurrency, run_delay, sse_delay, request_timeout = workload
    upload_project = create_project(api, "Bench uploads")
    uploads = upload_download_phase(
        api, upload_project, 5 if args.quick else 10
    )
    load = load_phase(
        api, host, requests, concurrency, args.duration
    )
    serial = serialization_phase(
        api, controller, runs=3 if args.quick else 4, delay=run_delay
    )
    failures = failure_injection_phase(api, controller, host)
    sse = sse_reconnect_phase(api, controller, host, sse_delay)
    busy = database_busy_phase(
        api, host, 0.15 if args.quick else 0.4
    )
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
    measurements: dict[str, Any] = {
        "uploads": uploads,
        "load": load,
        "serialization": serial,
        "failure_injection": failures,
        "sse": sse,
        "database_busy": busy,
        "restart": restart,
    }
    return measurements, restarted


def _cleanup(
    controller: RuntimeController,
    runtime_server: RuntimeServer,
    host: HostProcess | None,
    restarted: HostProcess | None,
    root: Path,
    keep: bool,
) -> None:
    controller.set_mode("success")
    if restarted is not None:
        restarted.stop()
    if host is not None:
        host.stop()
    runtime_server.close()
    if keep:
        print(
            f"reliability_benchmark: kept temporary directory {root}",
            file=sys.stderr,
        )
    else:
        shutil.rmtree(root, ignore_errors=True)


def main(argv: list[str] | None = None) -> int:
    args = build_argument_parser().parse_args(argv)
    workload = _workload_defaults(args)
    request_timeout = workload[4]
    command = _resolve_command(args)
    if command is None:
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
        measurements, restarted = _run_phases(
            api,
            host,
            controller,
            runtime_server,
            command,
            root,
            workflows,
            ui,
            args,
            workload,
        )
        measurements["integrity"] = integrity_phase(restarted)
        violations = evaluate_thresholds(measurements)
        host_binary = (
            args.app.name if args.app is not None else args.host_dll.name
        )
        report: dict[str, Any] = assemble_report(
            measurements, violations, host_binary, request_timeout
        )
        report = sanitize_value(report, replacements)
        report_text, markdown_text = render_report_text(report, replacements)
        emit_report_outputs(args, report, report_text, markdown_text)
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
        _cleanup(
            controller,
            runtime_server,
            host,
            restarted,
            root,
            args.keep,
        )
    return exit_code


if __name__ == "__main__":
    raise SystemExit(main())
