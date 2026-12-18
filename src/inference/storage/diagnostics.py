"""Durable runtime diagnostic occurrences in ``inference.db``.

Only failures owned by the inference/admin/startup boundaries are stored here.
Workflow-step occurrences are host-owned and are returned over the workflow
boundary instead.
"""

from __future__ import annotations

import json
import logging
import sqlite3
from collections.abc import Iterable
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from typing import Any

from ..contracts.diagnostics import (
    DiagnosticCategory,
    DiagnosticSeverity,
    DiagnosticSourceBoundary,
    ErrorOccurrence,
    redact,
)
from .database import Database

logger = logging.getLogger(__name__)

DEFAULT_RETENTION_DAYS = 30
DEFAULT_MAX_ROWS = 50_000
_CLEANUP_INTERVAL_SECONDS = 3600.0


def _utc_iso(value: datetime) -> str:
    return value.astimezone(UTC).isoformat().replace("+00:00", "Z")


def _parse_utc(value: str) -> datetime:
    parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=UTC)
    return parsed.astimezone(UTC)


@dataclass(frozen=True, slots=True)
class DiagnosticOccurrenceQuery:
    since: datetime | None = None
    until: datetime | None = None
    severity: str | None = None
    category: str | None = None
    boundary: str | None = None
    code: str | None = None
    operation: str | None = None
    run_id: str | None = None
    step_id: str | None = None
    attempt: int | None = None
    workflow_id: str | None = None
    workflow_version: str | None = None
    project_id: str | None = None
    provider_id: str | None = None
    integration_id: str | None = None
    connection_id: str | None = None
    fingerprint: str | None = None
    trace_id: str | None = None
    request_id: str | None = None
    limit: int = 50
    offset: int = 0


@dataclass(frozen=True, slots=True)
class DiagnosticOccurrencePage:
    items: tuple[ErrorOccurrence, ...]
    total: int
    limit: int
    offset: int


@dataclass(frozen=True, slots=True)
class DiagnosticFingerprintSummary:
    fingerprint: str
    fingerprint_version: str
    code: str
    severity: str
    category: str
    message: str
    count: int
    first_seen_at: datetime
    last_seen_at: datetime


class DiagnosticOccurrenceStore:
    """Writes and queries direct-runtime diagnostic occurrences."""

    def __init__(
        self,
        database: Database,
        *,
        retention_days: int = DEFAULT_RETENTION_DAYS,
        max_rows: int = DEFAULT_MAX_ROWS,
        now: datetime | None = None,
    ) -> None:
        self._database = database
        self.retention_days = retention_days
        self.max_rows = max_rows
        self._write_failures = 0
        self._cleanup_failures = 0
        self._last_cleanup_at: datetime | None = None
        self._last_cleanup_deleted = 0
        self._now = now

    @property
    def write_failure_count(self) -> int:
        return self._write_failures

    @property
    def cleanup_failure_count(self) -> int:
        return self._cleanup_failures

    @property
    def last_cleanup_deleted(self) -> int:
        return self._last_cleanup_deleted

    def _current_time(self) -> datetime:
        return self._now.astimezone(UTC) if self._now else datetime.now(UTC)

    def record(self, occurrence: ErrorOccurrence) -> bool:
        """Insert one occurrence idempotently. Never raises to the caller."""
        if occurrence.severity is DiagnosticSeverity.DEBUG:
            return False
        try:
            values = self._row_values(occurrence)
            with self._database.connect() as connection:
                connection.execute(
                    """
                    INSERT OR IGNORE INTO diagnostic_occurrences (
                        occurrence_id, created_at, severity, category,
                        source_boundary, operation, code, message, trace_id,
                        request_id, parent_occurrence_id, run_id, step_id,
                        attempt, project_id, workflow_id, workflow_version,
                        provider_id, model_id, integration_id, connection_id,
                        retryable, fingerprint, fingerprint_version,
                        details_json, exception_type
                    ) VALUES (
                        :occurrence_id, :created_at, :severity, :category,
                        :source_boundary, :operation, :code, :message, :trace_id,
                        :request_id, :parent_occurrence_id, :run_id, :step_id,
                        :attempt, :project_id, :workflow_id, :workflow_version,
                        :provider_id, :model_id, :integration_id, :connection_id,
                        :retryable, :fingerprint, :fingerprint_version,
                        :details_json, :exception_type
                    )
                    """,
                    values,
                )
                connection.commit()
            self._maybe_cleanup()
            return True
        except Exception:  # noqa: BLE001 - diagnostics must never break the request
            self._write_failures += 1
            logger.debug(
                "Runtime diagnostic occurrence could not be stored",
                extra={"occurrence_id": occurrence.occurrence_id},
            )
            return False

    def _maybe_cleanup(self) -> None:
        now = self._current_time()
        if self._last_cleanup_at is not None:
            age = (now - self._last_cleanup_at).total_seconds()
            if age < _CLEANUP_INTERVAL_SECONDS:
                return
        self.cleanup(now=now)

    def cleanup(self, *, now: datetime | None = None) -> int:
        """Enforce age and row limits. Returns rows deleted, or 0 on failure."""
        current = (now or self._current_time()).astimezone(UTC)
        cutoff = current - timedelta(days=self.retention_days)
        deleted = 0
        try:
            with self._database.connect() as connection:
                cursor = connection.execute(
                    "DELETE FROM diagnostic_occurrences WHERE created_at < ?",
                    (_utc_iso(cutoff),),
                )
                deleted += max(0, cursor.rowcount)
                cursor = connection.execute(
                    """
                    DELETE FROM diagnostic_occurrences
                    WHERE occurrence_id NOT IN (
                        SELECT occurrence_id
                        FROM diagnostic_occurrences
                        ORDER BY created_at DESC, occurrence_id DESC
                        LIMIT ?
                    )
                    """,
                    (self.max_rows,),
                )
                deleted += max(0, cursor.rowcount)
                connection.commit()
            self._last_cleanup_at = current
            self._last_cleanup_deleted = deleted
            return deleted
        except Exception:  # noqa: BLE001 - cleanup is best effort
            self._cleanup_failures += 1
            logger.debug("Runtime diagnostic occurrence cleanup failed")
            return 0

    def get(self, occurrence_id: str) -> ErrorOccurrence | None:
        try:
            with self._database.connect() as connection:
                row = connection.execute(
                    "SELECT * FROM diagnostic_occurrences WHERE occurrence_id = ?",
                    (occurrence_id,),
                ).fetchone()
        except Exception:  # noqa: BLE001 - read failure returns not found
            self._write_failures += 1
            return None
        return None if row is None else self._from_row(row)

    def query(self, query: DiagnosticOccurrenceQuery) -> DiagnosticOccurrencePage:
        clause, params = self._where(query)
        limit = max(1, min(int(query.limit), 100))
        offset = max(0, int(query.offset))
        try:
            with self._database.connect() as connection:
                total = int(
                    connection.execute(
                        f"SELECT COUNT(*) FROM diagnostic_occurrences{clause}",
                        params,
                    ).fetchone()[0]
                )
                rows = connection.execute(
                    f"""
                    SELECT * FROM diagnostic_occurrences{clause}
                    ORDER BY created_at DESC, occurrence_id DESC
                    LIMIT ? OFFSET ?
                    """,
                    (*params, limit, offset),
                ).fetchall()
        except Exception:  # noqa: BLE001 - query failure is an empty page
            self._write_failures += 1
            return DiagnosticOccurrencePage((), 0, limit, offset)
        return DiagnosticOccurrencePage(
            tuple(self._from_row(row) for row in rows), total, limit, offset
        )

    def query_ids(self, query: DiagnosticOccurrenceQuery) -> list[str]:
        """Return all matching occurrence ids without reading row payloads."""
        clause, params = self._where(query)
        try:
            with self._database.connect() as connection:
                rows = connection.execute(
                    f"""
                    SELECT occurrence_id FROM diagnostic_occurrences{clause}
                    ORDER BY created_at DESC, occurrence_id DESC
                    """,
                    params,
                ).fetchall()
        except Exception:  # noqa: BLE001 - query failure is an empty result
            self._write_failures += 1
            return []
        return [str(row["occurrence_id"]) for row in rows]

    def fingerprint_summaries(
        self,
        query: DiagnosticOccurrenceQuery,
        *,
        limit: int = 50,
        exclude_occurrence_ids: Iterable[str] = (),
    ) -> tuple[DiagnosticFingerprintSummary, ...]:
        """Aggregate matching rows by fingerprint on the runtime side."""
        clause, params = self._where(query)
        excluded = list(dict.fromkeys(exclude_occurrence_ids))
        if excluded:
            clause += " AND " if clause else " WHERE "
            clause += "occurrence_id NOT IN (SELECT value FROM json_each(?))"
            params.append(json.dumps(excluded, separators=(",", ":")))
        bounded = max(1, min(int(limit), 500))
        try:
            with self._database.connect() as connection:
                groups = connection.execute(
                    f"""
                    SELECT fingerprint_version, fingerprint, COUNT(*),
                           MIN(created_at), MAX(created_at)
                    FROM diagnostic_occurrences{clause}
                    GROUP BY fingerprint_version, fingerprint
                    ORDER BY COUNT(*) DESC, MAX(created_at) DESC
                    LIMIT ?
                    """,
                    (*params, bounded),
                ).fetchall()
                summaries: list[DiagnosticFingerprintSummary] = []
                representative_clause = (
                    clause + " AND " if clause else " WHERE "
                ) + "fingerprint_version = ? AND fingerprint = ?"
                for group in groups:
                    representative = connection.execute(
                        f"""
                        SELECT code, severity, category, message
                        FROM diagnostic_occurrences{representative_clause}
                        ORDER BY created_at DESC, occurrence_id DESC
                        LIMIT 1
                        """,
                        (*params, group[0], group[1]),
                    ).fetchone()
                    if representative is None:
                        continue
                    summaries.append(
                        DiagnosticFingerprintSummary(
                            fingerprint=group[1],
                            fingerprint_version=group[0],
                            code=representative["code"],
                            severity=representative["severity"],
                            category=representative["category"],
                            message=representative["message"],
                            count=int(group[2]),
                            first_seen_at=_parse_utc(group[3]),
                            last_seen_at=_parse_utc(group[4]),
                        )
                    )
        except Exception:  # noqa: BLE001 - query failure is an empty result
            self._write_failures += 1
            return ()
        return tuple(summaries)

    def _where(self, query: DiagnosticOccurrenceQuery) -> tuple[str, list[Any]]:
        conditions: list[str] = []
        params: list[Any] = []
        if query.since is not None:
            conditions.append("created_at >= ?")
            params.append(_utc_iso(query.since))
        if query.until is not None:
            conditions.append("created_at <= ?")
            params.append(_utc_iso(query.until))
        direct = (
            ("severity", query.severity),
            ("category", query.category),
            ("source_boundary", query.boundary),
            ("code", query.code),
            ("operation", query.operation),
            ("run_id", query.run_id),
            ("step_id", query.step_id),
            ("workflow_id", query.workflow_id),
            ("workflow_version", query.workflow_version),
            ("project_id", query.project_id),
            ("provider_id", query.provider_id),
            ("integration_id", query.integration_id),
            ("connection_id", query.connection_id),
            ("fingerprint", query.fingerprint),
            ("trace_id", query.trace_id),
            ("request_id", query.request_id),
        )
        for column, value in direct:
            if value:
                conditions.append(f"{column} = ?")
                params.append(value)
        if query.attempt is not None:
            conditions.append("attempt = ?")
            params.append(query.attempt)
        if not conditions:
            return "", params
        return " WHERE " + " AND ".join(conditions), params

    @staticmethod
    def _row_values(occurrence: ErrorOccurrence) -> dict[str, Any]:
        details = occurrence.details
        return {
            "occurrence_id": occurrence.occurrence_id,
            "created_at": _utc_iso(occurrence.timestamp),
            "severity": occurrence.severity.value,
            "category": occurrence.category.value,
            "source_boundary": occurrence.source_boundary.value,
            "operation": occurrence.operation,
            "code": occurrence.code,
            "message": redact(occurrence.message),
            "trace_id": occurrence.trace_id,
            "request_id": occurrence.request_id,
            "parent_occurrence_id": occurrence.parent_occurrence_id,
            "run_id": occurrence.run_id,
            "step_id": occurrence.step_id,
            "attempt": occurrence.attempt,
            "project_id": occurrence.project_id,
            "workflow_id": occurrence.workflow_id,
            "workflow_version": occurrence.workflow_version,
            "provider_id": occurrence.provider_id,
            "model_id": occurrence.model_id,
            "integration_id": occurrence.integration_id,
            "connection_id": occurrence.connection_id,
            "retryable": None if occurrence.retryable is None else int(occurrence.retryable),
            "fingerprint": occurrence.fingerprint,
            "fingerprint_version": occurrence.fingerprint_version,
            "details_json": (
                json.dumps(details, separators=(",", ":"), ensure_ascii=False)
                if details
                else None
            ),
            "exception_type": occurrence.exception_type,
        }

    @staticmethod
    def _from_row(row: sqlite3.Row) -> ErrorOccurrence:
        details = None
        if row["details_json"]:
            try:
                parsed = json.loads(row["details_json"])
                if isinstance(parsed, dict):
                    details = parsed
            except json.JSONDecodeError:
                details = None
        retryable = row["retryable"]
        return ErrorOccurrence(
            schema="storyforge.diagnostic/v1",
            occurrence_id=row["occurrence_id"],
            timestamp=_parse_utc(row["created_at"]),
            severity=DiagnosticSeverity(row["severity"]),
            code=row["code"],
            category=DiagnosticCategory(row["category"]),
            source_boundary=DiagnosticSourceBoundary(row["source_boundary"]),
            operation=row["operation"],
            message=row["message"],
            trace_id=row["trace_id"],
            request_id=row["request_id"],
            parent_occurrence_id=row["parent_occurrence_id"],
            run_id=row["run_id"],
            step_id=row["step_id"],
            attempt=row["attempt"],
            project_id=row["project_id"],
            workflow_id=row["workflow_id"],
            workflow_version=row["workflow_version"],
            provider_id=row["provider_id"],
            model_id=row["model_id"],
            integration_id=row["integration_id"],
            connection_id=row["connection_id"],
            retryable=None if retryable is None else bool(retryable),
            fingerprint=row["fingerprint"],
            fingerprint_version=row["fingerprint_version"],
            details=details,
            exception_type=row["exception_type"],
        )


__all__ = [
    "DEFAULT_MAX_ROWS",
    "DEFAULT_RETENTION_DAYS",
    "DiagnosticFingerprintSummary",
    "DiagnosticOccurrencePage",
    "DiagnosticOccurrenceQuery",
    "DiagnosticOccurrenceStore",
]
