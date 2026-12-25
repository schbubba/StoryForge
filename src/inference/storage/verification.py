"""Endpoint verification records.

A provider is enabled only after its configured endpoint answered the health
route a definition declares. The record keeps what was tested - the endpoint,
the method and the path - so a later change makes it stop matching. It is kept
in SQLite, next to the runtime configuration, and survives a restart: restarting
the service does not change the endpoint it will use.
"""

from __future__ import annotations

import sqlite3
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta

from .database import Database

#: How long a successful endpoint test stays fresh. After this interval the
#: operator must test the connection again before enabling or moving a provider,
#: and a restart does not register that provider until it passes again.
VERIFICATION_MAX_AGE = timedelta(hours=24)


@dataclass(frozen=True, slots=True)
class VerificationRecord:
    """One successful endpoint test, tied to what it tested."""

    definition_id: str
    base_url: str
    health_method: str
    health_path: str
    verified_at: datetime
    #: True when the test sent the credential the adapter would send.
    credential_sent: bool = False

    def matches(self, *, base_url: str, health_method: str, health_path: str) -> bool:
        """Whether this record still describes the configured endpoint."""
        return (
            self.base_url == base_url
            and self.health_method == health_method
            and self.health_path == health_path
        )

    def is_fresh(self, now: datetime | None = None) -> bool:
        """Whether the pass is still inside the revalidation window."""
        moment = now or datetime.now(UTC)
        if moment.tzinfo is None:
            moment = moment.replace(tzinfo=UTC)
        verified_at = self.verified_at
        if verified_at.tzinfo is None:
            verified_at = verified_at.replace(tzinfo=UTC)
        return moment - verified_at <= VERIFICATION_MAX_AGE


class IntegrationVerificationStore:
    """Reads and writes the verification record of each definition."""

    def __init__(self, database: Database) -> None:
        self._database = database

    def get(self, definition_id: str) -> VerificationRecord | None:
        with self._database.connect() as connection:
            row = connection.execute(
                """
                SELECT definition_id, base_url, health_method, health_path, verified_at,
                       credential_sent
                FROM integration_verification
                WHERE definition_id = ?
                """,
                (definition_id,),
            ).fetchone()
        if row is None:
            return None
        return VerificationRecord(
            definition_id=row["definition_id"],
            base_url=row["base_url"],
            health_method=row["health_method"],
            health_path=row["health_path"],
            verified_at=datetime.fromisoformat(row["verified_at"]),
            credential_sent=bool(row["credential_sent"]),
        )

    def snapshot(self) -> dict[str, VerificationRecord]:
        """Return every verification record for rollback of invalidations."""
        with self._database.connect() as connection:
            rows = connection.execute(
                """
                SELECT definition_id, base_url, health_method, health_path, verified_at,
                       credential_sent
                FROM integration_verification
                """
            ).fetchall()
        return {
            row["definition_id"]: VerificationRecord(
                definition_id=row["definition_id"],
                base_url=row["base_url"],
                health_method=row["health_method"],
                health_path=row["health_path"],
                verified_at=datetime.fromisoformat(row["verified_at"]),
                credential_sent=bool(row["credential_sent"]),
            )
            for row in rows
        }

    def record(
        self,
        definition_id: str,
        *,
        base_url: str,
        health_method: str,
        health_path: str,
        verified_at: datetime | None = None,
        credential_sent: bool = False,
    ) -> VerificationRecord:
        """Store a successful test, replacing any earlier one."""
        moment = verified_at or datetime.now(UTC)
        with self._database.connect() as connection:
            connection.execute(
                """
                INSERT INTO integration_verification (
                    definition_id, base_url, health_method, health_path, verified_at,
                    credential_sent
                )
                VALUES (?, ?, ?, ?, ?, ?)
                ON CONFLICT (definition_id) DO UPDATE SET
                    base_url = excluded.base_url,
                    health_method = excluded.health_method,
                    health_path = excluded.health_path,
                    verified_at = excluded.verified_at,
                    credential_sent = excluded.credential_sent
                """,
                (
                    definition_id,
                    base_url,
                    health_method,
                    health_path,
                    moment.isoformat(),
                    int(credential_sent),
                ),
            )
            connection.commit()
        return VerificationRecord(
            definition_id=definition_id,
            base_url=base_url,
            health_method=health_method,
            health_path=health_path,
            verified_at=moment,
            credential_sent=credential_sent,
        )

    def clear(
        self,
        definition_id: str,
        *,
        connection: sqlite3.Connection | None = None,
    ) -> None:
        """Forget a test that no longer describes the configuration.

        A caller that already holds a write transaction passes its connection,
        so the delete joins that transaction. Otherwise this method opens its
        own connection and commits.
        """
        if connection is not None:
            connection.execute(
                "DELETE FROM integration_verification WHERE definition_id = ?",
                (definition_id,),
            )
            return
        with self._database.connect() as own:
            own.execute(
                "DELETE FROM integration_verification WHERE definition_id = ?",
                (definition_id,),
            )
            own.commit()


__all__ = [
    "IntegrationVerificationStore",
    "VERIFICATION_MAX_AGE",
    "VerificationRecord",
]
