"""API-key storage and token hashing.

Only a SHA-256 digest is persisted. The public key id is the leading part of
that digest, which lets authentication look up one row without exposing a
separate secret. Tokens are never logged or returned after creation.
"""

from __future__ import annotations

import hashlib
import hmac
import json
import secrets
from dataclasses import dataclass
from datetime import UTC, datetime
from enum import Enum

from ..contracts.exceptions import ConfigurationError
from .database import Database


class ApiScope(str, Enum):
    READ = "read"
    INFERENCE = "inference"
    ADMIN = "admin"


_SCOPE_IMPLIES: dict[ApiScope, frozenset[ApiScope]] = {
    ApiScope.READ: frozenset({ApiScope.READ}),
    ApiScope.INFERENCE: frozenset({ApiScope.READ, ApiScope.INFERENCE}),
    ApiScope.ADMIN: frozenset({ApiScope.READ, ApiScope.INFERENCE, ApiScope.ADMIN}),
}

ALL_SCOPES = tuple(_SCOPE_IMPLIES)


def hash_token(token: str) -> str:
    return hashlib.sha256(token.encode("utf-8")).hexdigest()


def key_id_for_hash(token_hash: str) -> str:
    return token_hash[:16]


def _utc_now() -> datetime:
    return datetime.now(UTC)


@dataclass(frozen=True, slots=True)
class ApiKeyRecord:
    key_id: str
    name: str
    scopes: frozenset[ApiScope]
    created_at: datetime
    last_used_at: datetime | None = None
    revoked_at: datetime | None = None

    def allows(self, scope: ApiScope) -> bool:
        return any(scope in _SCOPE_IMPLIES[held] for held in self.scopes)


class ApiKeyStore:
    """Creates, lists and authenticates API keys."""

    def __init__(self, database: Database) -> None:
        self._database = database
        self._last_touch: dict[str, datetime] = {}

    def count(self) -> int:
        with self._database.connect() as connection:
            return int(connection.execute("SELECT COUNT(*) FROM api_keys").fetchone()[0])

    def bootstrap(self, token: str) -> ApiKeyRecord | None:
        """Seed the first admin key when the table is empty.

        The operator-supplied token is hashed like any other token, so it can be
        used immediately. A non-empty table is never modified.
        """
        if self.count() != 0:
            return None
        if len(token) < 16:
            raise ConfigurationError(
                "The authentication bootstrap token must be at least 16 characters",
                details={"setting": "auth_bootstrap_token"},
            )
        return self._insert(token=token, name="bootstrap", scopes=ALL_SCOPES)

    def create(self, *, name: str, scopes: tuple[ApiScope, ...]) -> tuple[ApiKeyRecord, str]:
        if not name.strip():
            raise ValueError("API key name must not be empty")
        if not scopes:
            raise ValueError("An API key needs at least one scope")
        token = f"sfk_{secrets.token_urlsafe(32)}"
        record = self._insert(token=token, name=name.strip(), scopes=scopes)
        return record, token

    def list(self) -> list[ApiKeyRecord]:
        with self._database.connect() as connection:
            rows = connection.execute(
                """
                SELECT key_id, name, scopes, created_at, last_used_at, revoked_at
                FROM api_keys
                ORDER BY created_at, key_id
                """
            ).fetchall()
        return [self._record(row) for row in rows]

    def revoke(self, key_id: str) -> bool:
        revoked_at = _utc_now().isoformat()
        with self._database.connect() as connection:
            cursor = connection.execute(
                """
                UPDATE api_keys
                SET revoked_at = ?
                WHERE key_id = ? AND revoked_at IS NULL
                """,
                (revoked_at, key_id),
            )
            connection.commit()
            return cursor.rowcount > 0

    def authenticate(self, token: str) -> ApiKeyRecord | None:
        token_hash = hash_token(token)
        key_id = key_id_for_hash(token_hash)
        with self._database.connect() as connection:
            row = connection.execute(
                """
                SELECT key_id, name, token_hash, scopes, created_at,
                       last_used_at, revoked_at
                FROM api_keys
                WHERE key_id = ?
                """,
                (key_id,),
            ).fetchone()
        if row is None:
            return None
        if not hmac.compare_digest(str(row["token_hash"]), token_hash):
            return None
        if row["revoked_at"] is not None:
            return None
        record = self._record(row)
        self._touch(record.key_id)
        return record

    def _touch(self, key_id: str) -> None:
        """Record last use at most once a minute to avoid a write per request."""
        now = _utc_now()
        previous = self._last_touch.get(key_id)
        if previous is not None and (now - previous).total_seconds() < 60:
            return
        self._last_touch[key_id] = now
        with self._database.connect() as connection:
            connection.execute(
                "UPDATE api_keys SET last_used_at = ? WHERE key_id = ?",
                (now.isoformat(), key_id),
            )
            connection.commit()

    def _insert(
        self, *, token: str, name: str, scopes: tuple[ApiScope, ...]
    ) -> ApiKeyRecord:
        token_hash = hash_token(token)
        key_id = key_id_for_hash(token_hash)
        created_at = _utc_now()
        unique_scopes = tuple(dict.fromkeys(scopes))
        with self._database.connect() as connection:
            connection.execute(
                """
                INSERT INTO api_keys
                    (key_id, name, token_hash, scopes, created_at)
                VALUES (?, ?, ?, ?, ?)
                """,
                (
                    key_id,
                    name,
                    token_hash,
                    json.dumps([scope.value for scope in unique_scopes]),
                    created_at.isoformat(),
                ),
            )
            connection.commit()
        return ApiKeyRecord(
            key_id=key_id,
            name=name,
            scopes=frozenset(unique_scopes),
            created_at=created_at,
        )

    @staticmethod
    def _record(row) -> ApiKeyRecord:
        try:
            scopes = frozenset(ApiScope(value) for value in json.loads(row["scopes"]))
        except (ValueError, TypeError, json.JSONDecodeError) as exc:
            raise ConfigurationError(
                "Stored API key has invalid scopes",
                details={"setting": "api_keys.scopes"},
                cause=exc,
            ) from exc
        return ApiKeyRecord(
            key_id=row["key_id"],
            name=row["name"],
            scopes=scopes,
            created_at=datetime.fromisoformat(row["created_at"]),
            last_used_at=(
                datetime.fromisoformat(row["last_used_at"])
                if row["last_used_at"]
                else None
            ),
            revoked_at=(
                datetime.fromisoformat(row["revoked_at"]) if row["revoked_at"] else None
            ),
        )


__all__ = [
    "ALL_SCOPES",
    "ApiKeyRecord",
    "ApiKeyStore",
    "ApiScope",
    "hash_token",
    "key_id_for_hash",
]
