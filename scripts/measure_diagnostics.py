#!/usr/bin/env python3
"""Measure diagnostic occurrence storage size and planned query timings.

Builds a temporary SQLite database with the ``diagnostic_occurrences`` table and
indexes from ``docs/design/diagnostics.md`` section 8.2, inserts a deterministic
synthetic dataset, and times the query patterns from section 8.3.

The script is dependency-free (standard library only) and is intended to be run
locally before changing the fingerprint summary design. It does not touch real
application databases.
"""

from __future__ import annotations

import argparse
import json
import platform
import random
import sqlite3
import statistics
import sys
import tempfile
import time
from datetime import UTC, datetime, timedelta
from pathlib import Path
from typing import Any

SCHEMA_SQL = """
CREATE TABLE diagnostic_occurrences (
    occurrence_id TEXT PRIMARY KEY,
    created_at TEXT NOT NULL,
    severity TEXT NOT NULL,
    category TEXT NOT NULL,
    source_boundary TEXT NOT NULL,
    operation TEXT NOT NULL,
    code TEXT NOT NULL,
    message TEXT NOT NULL,
    trace_id TEXT NULL,
    request_id TEXT NULL,
    parent_occurrence_id TEXT NULL,
    run_id TEXT NULL,
    step_id TEXT NULL,
    attempt INTEGER NULL,
    project_id TEXT NULL,
    workflow_id TEXT NULL,
    workflow_version TEXT NULL,
    provider_id TEXT NULL,
    model_id TEXT NULL,
    integration_id TEXT NULL,
    connection_id TEXT NULL,
    retryable INTEGER NULL,
    fingerprint TEXT NOT NULL,
    fingerprint_version TEXT NOT NULL,
    details_json TEXT NULL,
    exception_type TEXT NULL
);
"""

INDEX_SQL = (
    "CREATE INDEX idx_diag_created ON diagnostic_occurrences (created_at);",
    "CREATE INDEX idx_diag_severity_created ON diagnostic_occurrences (severity, created_at);",
    "CREATE INDEX idx_diag_category_created ON diagnostic_occurrences (category, created_at);",
    "CREATE INDEX idx_diag_boundary_created "
    "ON diagnostic_occurrences (source_boundary, created_at);",
    "CREATE INDEX idx_diag_run ON diagnostic_occurrences (run_id);",
    "CREATE INDEX idx_diag_step_attempt ON diagnostic_occurrences (step_id, attempt);",
    "CREATE INDEX idx_diag_workflow_created ON diagnostic_occurrences (workflow_id, created_at);",
    "CREATE INDEX idx_diag_provider ON diagnostic_occurrences (provider_id);",
    "CREATE INDEX idx_diag_integration ON diagnostic_occurrences (integration_id);",
    "CREATE INDEX idx_diag_fingerprint_created ON diagnostic_occurrences "
    "(fingerprint_version, fingerprint, created_at);",
    "CREATE INDEX idx_diag_trace ON diagnostic_occurrences (trace_id);",
)

CATEGORIES = (
    "workflow",
    "validation",
    "inference",
    "provider",
    "integration",
    "configuration",
    "security",
    "storage",
    "host",
    "runtime",
)
BOUNDARIES = (
    "host.api",
    "host.cli",
    "host.conductor",
    "host.persistence",
    "workflow.runtime",
    "inference.service",
    "provider.adapter",
    "integration.catalog",
)
PROVIDERS = ("openai", "anthropic", "lmstudio", "llamacpp", "deepgram")
INTEGRATIONS = ("openai", "anthropic", "lmstudio", "llamacpp", "deepgram-aura-2")
CODES = (
    ("host.unhandled-exception", "host", "host.api", "request.handle"),
    ("workflow.step-failed", "workflow", "workflow.runtime", "workflow.step.execute"),
    ("workflow.provider-retry", "workflow", "workflow.runtime", "workflow.step.execute"),
    ("provider.rate-limited", "provider", "inference.service", "inference.chat"),
    ("provider.unavailable", "provider", "inference.service", "inference.chat"),
    ("inference.provider-timeout", "inference", "workflow.runtime", "workflow.step.execute"),
    ("integration.catalog-load-failed", "integration", "integration.catalog", "integrations.load"),
    ("configuration.migration-warning", "configuration", "host.cli", "runtime.startup"),
    ("storage.write-failed", "storage", "host.conductor", "run.finalize"),
    ("runtime.log-write-failed", "runtime", "inference.service", "logging.write"),
)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--rows",
        type=int,
        default=50_000,
        help="Number of occurrence rows to insert (default: 50000).",
    )
    parser.add_argument(
        "--days",
        type=int,
        default=30,
        help="Time span of the synthetic dataset in days (default: 30).",
    )
    parser.add_argument(
        "--runs",
        type=int,
        default=5,
        help="Timed repetitions per query (default: 5).",
    )
    parser.add_argument(
        "--db",
        type=Path,
        default=None,
        help="Optional database path. Without it a temporary directory is used.",
    )
    parser.add_argument(
        "--json",
        action="store_true",
        help="Print the full report as JSON instead of text.",
    )
    parser.add_argument(
        "--keep",
        action="store_true",
        help="Keep the temporary database and print its path.",
    )
    return parser.parse_args()


def build_rows(rows: int, days: int) -> list[tuple[Any, ...]]:
    rng = random.Random(20261218)
    now = datetime.now(UTC)
    start = now - timedelta(days=days)
    span_seconds = max(1, int((now - start).total_seconds()))
    result: list[tuple[Any, ...]] = []
    for index in range(rows):
        code, category, boundary, operation = rng.choice(CODES)
        if boundary.startswith("host."):
            boundary_prefix = "occ_host_"
        elif boundary in ("workflow.runtime", "inference.service"):
            boundary_prefix = "occ_rt_"
        else:
            boundary_prefix = "occ_host_"
        severity = "error" if rng.random() < 0.68 else "warning"
        provider = rng.choice(PROVIDERS) if category in ("provider", "inference") else None
        integration = rng.choice(INTEGRATIONS) if category in ("integration", "provider") else None
        run_number = rng.randrange(max(1, rows // 10))
        run_id = f"run_{run_number:06d}"
        step_id = f"step_{rng.randrange(12):02d}"
        attempt = rng.randrange(4)
        workflow_id = f"workflow_{rng.randrange(8)}"
        workflow_version = f"1.{rng.randrange(4)}.0"
        project_id = f"project_{rng.randrange(40)}"
        fingerprint_group = rng.randrange(max(1, min(250, rows // 200 or 1)))
        fingerprint = f"v1:{fingerprint_group:032x}"
        created_at = start + timedelta(seconds=rng.randrange(span_seconds))
        trace_id = f"trace-{rng.randrange(max(1, rows // 3)):08d}"
        message = f"{code} while processing {operation} (group {fingerprint_group})"
        details = json.dumps({"attempt": attempt, "error_family": "RuntimeError"})
        result.append(
            (
                f"{boundary_prefix}{index:012x}",
                created_at.isoformat().replace("+00:00", "Z"),
                severity,
                category,
                boundary,
                operation,
                code,
                message,
                trace_id,
                f"req_{index:012x}",
                None,
                run_id,
                step_id,
                attempt,
                project_id,
                workflow_id,
                workflow_version,
                provider,
                f"model-{rng.randrange(6)}" if provider else None,
                integration,
                f"conn-{rng.randrange(6)}" if provider else None,
                1 if rng.random() < 0.5 else 0,
                fingerprint,
                "v1",
                details,
                "RuntimeError",
            )
        )
    return result


def timed_query(
    connection: sqlite3.Connection,
    sql: str,
    params: tuple[Any, ...],
    runs: int,
) -> dict[str, Any]:
    timings: list[float] = []
    row_count = 0
    for _ in range(max(1, runs)):
        started = time.perf_counter()
        rows = connection.execute(sql, params).fetchall()
        timings.append((time.perf_counter() - started) * 1000.0)
        row_count = len(rows)
    return {
        "runs": len(timings),
        "row_count": row_count,
        "min_ms": round(min(timings), 3),
        "median_ms": round(statistics.median(timings), 3),
        "max_ms": round(max(timings), 3),
    }


def _open_measurement_db(
    args: argparse.Namespace,
) -> tuple[
    sqlite3.Connection,
    Path,
    tempfile.TemporaryDirectory[str] | None,
    list[tuple[Any, ...]],
    float,
]:
    temp_dir: tempfile.TemporaryDirectory[str] | None = None
    if args.db is None:
        temp_dir = tempfile.TemporaryDirectory(prefix="storyforge-diagnostics-measure-")
        db_path = Path(temp_dir.name) / "measure.db"
    else:
        db_path = args.db
        db_path.parent.mkdir(parents=True, exist_ok=True)
        if db_path.exists():
            db_path.unlink()
    connection = sqlite3.connect(db_path)
    try:
        connection.execute("PRAGMA journal_mode=WAL")
        connection.execute("PRAGMA synchronous=NORMAL")
        connection.executescript(SCHEMA_SQL)
        for statement in INDEX_SQL:
            connection.execute(statement)
        rows = build_rows(args.rows, args.days)
        insert_started = time.perf_counter()
        connection.executemany(
            "INSERT INTO diagnostic_occurrences VALUES ("
            + ",".join("?" for _ in range(26))
            + ")",
            rows,
        )
        connection.commit()
        insert_ms = (time.perf_counter() - insert_started) * 1000.0
        connection.execute("PRAGMA optimize")
        return connection, db_path, temp_dir, rows, insert_ms
    except Exception:
        connection.close()
        if temp_dir is not None:
            temp_dir.cleanup()
        raise


def _diagnostic_queries(rows: list[tuple[Any, ...]]) -> dict[str, tuple[str, tuple[Any, ...]]]:
    now = datetime.now(UTC)
    since_24h = (now - timedelta(hours=24)).isoformat().replace("+00:00", "Z")
    since_7d = (now - timedelta(days=7)).isoformat().replace("+00:00", "Z")
    since_30d = (now - timedelta(days=30)).isoformat().replace("+00:00", "Z")
    return {
        "time_range_24h": (
            "SELECT * FROM diagnostic_occurrences "
            "WHERE created_at >= ? ORDER BY created_at DESC LIMIT 50",
            (since_24h,),
        ),
        "severity_category_7d": (
            "SELECT * FROM diagnostic_occurrences "
            "WHERE severity = ? AND category = ? AND created_at >= ? "
            "ORDER BY created_at DESC LIMIT 50",
            ("error", "provider", since_7d),
        ),
        "boundary_24h": (
            "SELECT * FROM diagnostic_occurrences "
            "WHERE source_boundary = ? AND created_at >= ? "
            "ORDER BY created_at DESC LIMIT 50",
            ("workflow.runtime", since_24h),
        ),
        "run_detail": (
            "SELECT * FROM diagnostic_occurrences WHERE run_id = ? "
            "ORDER BY created_at DESC LIMIT 100",
            ("run_000001",),
        ),
        "step_attempt": (
            "SELECT * FROM diagnostic_occurrences "
            "WHERE step_id = ? AND attempt = ? ORDER BY created_at DESC LIMIT 100",
            ("step_03", 1),
        ),
        "provider_24h": (
            "SELECT * FROM diagnostic_occurrences "
            "WHERE provider_id = ? AND created_at >= ? ORDER BY created_at DESC LIMIT 50",
            ("openai", since_24h),
        ),
        "integration_7d": (
            "SELECT * FROM diagnostic_occurrences "
            "WHERE integration_id = ? AND created_at >= ? ORDER BY created_at DESC LIMIT 50",
            ("lmstudio", since_7d),
        ),
        "fingerprint_group_30d": (
            "SELECT fingerprint_version, fingerprint, COUNT(*) AS count, "
            "MIN(created_at) AS first_seen, MAX(created_at) AS last_seen "
            "FROM diagnostic_occurrences WHERE created_at >= ? "
            "GROUP BY fingerprint_version, fingerprint "
            "ORDER BY count DESC LIMIT 50",
            (since_30d,),
        ),
        "fingerprint_occurrences_30d": (
            "SELECT * FROM diagnostic_occurrences "
            "WHERE fingerprint_version = ? AND fingerprint = ? AND created_at >= ? "
            "ORDER BY created_at DESC LIMIT 50",
            ("v1", f"v1:{1:032x}", since_30d),
        ),
        "trace_id": (
            "SELECT * FROM diagnostic_occurrences WHERE trace_id = ? "
            "ORDER BY created_at DESC LIMIT 100",
            ("trace-00000001",),
        ),
        "detail_by_id": (
            "SELECT * FROM diagnostic_occurrences WHERE occurrence_id = ?",
            (rows[0][0],),
        ),
    }


def _measure_queries(
    connection: sqlite3.Connection,
    queries: dict[str, tuple[str, tuple[Any, ...]]],
    runs: int,
) -> dict[str, Any]:
    query_results: dict[str, Any] = {}
    for name, (sql, params) in queries.items():
        measurement = timed_query(connection, sql, params, runs)
        plan = " ".join(
            str(row[3]) for row in connection.execute("EXPLAIN QUERY PLAN " + sql, params)
        )
        measurement["uses_index"] = "USING INDEX" in plan or "USING COVERING INDEX" in plan
        query_results[name] = measurement
    return query_results


def _build_report(
    args: argparse.Namespace,
    connection: sqlite3.Connection,
    insert_ms: float,
    query_results: dict[str, Any],
) -> dict[str, Any]:
    page_count = connection.execute("PRAGMA page_count").fetchone()[0]
    page_size = connection.execute("PRAGMA page_size").fetchone()[0]
    db_size_bytes = page_count * page_size
    total_rows = connection.execute(
        "SELECT COUNT(*) FROM diagnostic_occurrences"
    ).fetchone()[0]
    return {
        "generated_at_utc": datetime.now(UTC).isoformat().replace("+00:00", "Z"),
        "environment": {
            "python": platform.python_version(),
            "platform": platform.platform(),
            "sqlite": sqlite3.sqlite_version,
        },
        "dataset": {
            "rows": total_rows,
            "days": args.days,
            "indexes": len(INDEX_SQL),
            "insert_ms": round(insert_ms, 3),
            "db_size_bytes": db_size_bytes,
            "db_size_mib": round(db_size_bytes / (1024 * 1024), 3),
        },
        "queries": query_results,
        "caveats": [
            "Synthetic deterministic data in a temporary local SQLite database.",
            "Single process, no concurrent writers, warm page cache after inserts.",
            "Timings are indicative for design decisions, not production benchmarks.",
            "Schema matches docs/design/diagnostics.md section 8.2; no summary table.",
        ],
    }


def run_measurements(args: argparse.Namespace) -> tuple[dict[str, Any], Path | None]:
    connection, db_path, temp_dir, rows, insert_ms = _open_measurement_db(args)
    try:
        query_results = _measure_queries(
            connection, _diagnostic_queries(rows), args.runs
        )
        report = _build_report(args, connection, insert_ms, query_results)
        if temp_dir is not None and not args.keep:
            connection.close()
            temp_dir.cleanup()
            return report, None
        if temp_dir is not None:
            report["db_path"] = str(db_path)
            connection.close()
            temp_dir = None
            return report, db_path
        connection.close()
        return report, db_path
    finally:
        try:
            connection.close()
        except Exception:
            pass
        if temp_dir is not None:
            temp_dir.cleanup()


def print_text(report: dict[str, Any]) -> None:
    env = report["environment"]
    dataset = report["dataset"]
    print("StoryForge diagnostics occurrence measurement")
    print(f"Generated: {report['generated_at_utc']}")
    print(
        f"Environment: Python {env['python']}, SQLite {env['sqlite']}, "
        f"{env['platform']}"
    )
    print(
        f"Dataset: {dataset['rows']} rows over {dataset['days']} days, "
        f"{dataset['indexes']} indexes, insert {dataset['insert_ms']} ms, "
        f"database {dataset['db_size_mib']} MiB ({dataset['db_size_bytes']} bytes)"
    )
    print("")
    print(f"{'Query':32} {'Rows':>6} {'Median ms':>10} {'Min ms':>9} {'Max ms':>9} Index")
    for name, result in report["queries"].items():
        print(
            f"{name:32} {result['row_count']:>6} {result['median_ms']:>10.3f} "
            f"{result['min_ms']:>9.3f} {result['max_ms']:>9.3f} "
            f"{'yes' if result['uses_index'] else 'no'}"
        )
    print("")
    print("Caveats:")
    for caveat in report["caveats"]:
        print(f"- {caveat}")


def main() -> int:
    args = parse_args()
    if args.rows < 1 or args.days < 1 or args.runs < 1:
        print("--rows, --days and --runs must be positive", file=sys.stderr)
        return 2
    report, db_path = run_measurements(args)
    if args.json:
        print(json.dumps(report, indent=2, sort_keys=True))
    else:
        print_text(report)
        if db_path is not None:
            print(f"Database kept at: {db_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
