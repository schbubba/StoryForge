"""API-key storage and token hashing.

Only a digest is persisted. Generated keys are high-entropy, so their rows keep a
fast SHA-256 digest; the human-chosen bootstrap token uses PBKDF2-HMAC-SHA256
with a per-record salt, and a legacy SHA-256 bootstrap row is upgraded on its
first successful authentication. The public key id is the leading part of the
SHA-256 digest, which lets authentication look up one row without exposing a
separate secret. Tokens are never logged or returned after creation.
"""

from __future__ import annotations

import base64
import hashlib
import hmac
import json
import logging
import secrets
import sqlite3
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


# The format is `pbkdf2_sha256$<iterations>$<salt>$<digest>`; a bare 64-character
# hex digest is the legacy fast hash and is still accepted while it upgrades.
_KDF = "pbkdf2_sha256"
_KDF_ITERATIONS = 210_000
_SALT_BYTES = 16
# A damaged or hostile row must not be able to pin a worker for minutes.
_MAX_STORED_ITERATIONS = 2_000_000

logger = logging.getLogger(__name__)


def _slow_hash(token: str, salt: bytes, iterations: int) -> bytes:
    return hashlib.pbkdf2_hmac("sha256", token.encode("utf-8"), salt, iterations)


def slow_hash_token(token: str) -> str:
    """Hash a human-chosen token slowly, with a fresh per-record salt."""
    salt = secrets.token_bytes(_SALT_BYTES)
    digest = _slow_hash(token, salt, _KDF_ITERATIONS)
    return "$".join(
        (
            _KDF,
            str(_KDF_ITERATIONS),
            base64.b64encode(salt).decode("ascii"),
            base64.b64encode(digest).decode("ascii"),
        )
    )


def verify_token(token: str, stored: str) -> bool:
    """Check a token against a slow digest, or a legacy fast SHA-256 digest."""
    if not stored.startswith(f"{_KDF}$"):
        return hmac.compare_digest(stored, hash_token(token))
    try:
        _, encoded_iterations, encoded_salt, encoded_digest = stored.split("$")
        iterations = int(encoded_iterations)
        if not 1 <= iterations <= _MAX_STORED_ITERATIONS:
            return False
        expected = _slow_hash(token, base64.b64decode(encoded_salt), iterations)
        return hmac.compare_digest(expected, base64.b64decode(encoded_digest))
    except (TypeError, ValueError):
        return False


def _is_slow_hash(stored: str) -> bool:
    return stored.startswith(f"{_KDF}$")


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

        The operator-supplied token is stored with the slow KDF, unlike a generated
        key, so it can be used immediately. A non-empty table is never modified.
        """
        if self.count() != 0:
            return None
        if len(token) < 16:
            raise ConfigurationError(
                "The authentication bootstrap token must be at least 16 characters",
                details={"setting": "auth_bootstrap_token"},
            )
        return self._insert(token=token, name="bootstrap", scopes=ALL_SCOPES, slow=True)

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

    def discard_new(self, key_id: str) -> None:
        """Remove a just-created key after a failed mandatory audit write."""
        with self._database.connect() as connection:
            connection.execute(
                "DELETE FROM api_keys WHERE key_id = ?",
                (key_id,),
            )
            connection.commit()

    def restore_revoked(self, key_id: str) -> None:
        """Undo a just-committed revocation after a failed mandatory audit write."""
        with self._database.connect() as connection:
            connection.execute(
                "UPDATE api_keys SET revoked_at = NULL WHERE key_id = ?",
                (key_id,),
            )
            connection.commit()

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
        stored = str(row["token_hash"])
        if not verify_token(token, stored):
            return None
        if row["revoked_at"] is not None:
            return None
        record = self._record(row)
        if record.name == "bootstrap" and not _is_slow_hash(stored):
            # One-time migration: the bootstrap row may predate the slow hash.
            # It keeps working and is rewritten now that the token is known.
            # Generated keys are high-entropy and stay on the fast path.
            self._upgrade_hash(token, record.key_id)
        self._touch(record.key_id)
        return record

    def _upgrade_hash(self, token: str, key_id: str) -> None:
        """Rewrite a legacy fast digest after a verified login."""
        try:
            with self._database.connect() as connection:
                connection.execute(
                    "UPDATE api_keys SET token_hash = ? WHERE key_id = ?",
                    (slow_hash_token(token), key_id),
                )
                connection.commit()
        except sqlite3.Error:
            # The login already verified; a failed rewrite must not reject it.
            logger.warning(
                "Could not upgrade a legacy API key hash",
                exc_info=True,
                extra={
                    "diagnostic_code": "storage.write-failed",
                    "category": "storage",
                    "source_boundary": "inference.service",
                },
            )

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
        self, *, token: str, name: str, scopes: tuple[ApiScope, ...], slow: bool = False
    ) -> ApiKeyRecord:
        lookup = hash_token(token)
        token_hash = slow_hash_token(token) if slow else lookup
        # The key id stays the fast digest prefix, so lookup never needs the KDF.
        key_id = key_id_for_hash(lookup)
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
    "slow_hash_token",
    "verify_token",
]
