"""Report rendering, assembly, and output helpers for the reliability benchmark."""

from __future__ import annotations

import json
import os
import platform
import subprocess
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

try:
    from scripts.reliability_benchmark_support import (
        ROOT,
        RUNTIME_TOKEN,
        THRESHOLDS,
        sanitize_text,
    )
except ModuleNotFoundError:
    from reliability_benchmark_support import (
        ROOT,
        RUNTIME_TOKEN,
        THRESHOLDS,
        sanitize_text,
    )


def _render_header(report: dict[str, Any]) -> list[str]:
    env = report["environment"]
    changed = (
        " (working tree had local changes)"
        if report.get("working_tree_dirty")
        else ""
    )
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
    return lines


def _render_load_section(load: dict[str, Any]) -> list[str]:
    lines = [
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
    return lines


def _render_upload_serial_sections(
    uploads: dict[str, Any],
    serial: dict[str, Any],
) -> list[str]:
    return [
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
    ]


def _render_failure_section(failures: dict[str, Any]) -> list[str]:
    lines = [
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
    lines.append(f"- Failures: {failures['failures']}")
    return lines


def _render_recovery_sections(
    sse: dict[str, Any],
    busy: dict[str, Any],
    restart: dict[str, Any],
    integrity: dict[str, Any],
) -> list[str]:
    return [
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
    ]


def _render_verdict_and_scope(report: dict[str, Any]) -> list[str]:
    lines = [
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
    return lines


def render_markdown(report: dict[str, Any]) -> str:
    measurements = report["measurements"]
    lines = _render_header(report)
    lines += _render_load_section(measurements["load"])
    lines += _render_upload_serial_sections(
        measurements["uploads"], measurements["serialization"]
    )
    lines += _render_failure_section(measurements["failure_injection"])
    lines += _render_recovery_sections(
        measurements["sse"],
        measurements["database_busy"],
        measurements["restart"],
        measurements["integrity"],
    )
    lines += _render_verdict_and_scope(report)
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


def assemble_report(
    measurements: dict[str, Any],
    violations: list[str],
    host_binary: str,
    request_timeout: str,
) -> dict[str, Any]:
    return {
        "generated_at": datetime.now(UTC)
        .isoformat()
        .replace("+00:00", "Z"),
        "base_commit": git_value("rev-parse", "--short", "HEAD") or "unknown",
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


def render_report_text(
    report: dict[str, Any], replacements: dict[str, str]
) -> tuple[str, str]:
    report_text = json.dumps(report, indent=2)
    markdown_text = sanitize_text(render_markdown(report), replacements)
    if RUNTIME_TOKEN in report_text or RUNTIME_TOKEN in markdown_text:
        raise RuntimeError("Secret redaction failed for the report.")
    return report_text, markdown_text


def emit_report_outputs(
    args: Any,
    report: dict[str, Any],
    report_text: str,
    markdown_text: str,
) -> None:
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
        load = report["measurements"]["load"]
        serial = report["measurements"]["serialization"]
        print(
            f"reliability_benchmark: {'PASS' if report['pass'] else 'FAIL'} "
            f"({len(report['violations'])} threshold violation(s)); "
            f"load p95={load['latency']['p95_ms']} ms, "
            f"p99={load['latency']['p99_ms']} ms, "
            f"error_rate={load['error_rate']:.4f}, "
            f"max_parallel_steps={serial['max_parallel_steps']}"
        )
