"""Vault-backed credentials for user service connections.

A user connection stores only an opaque secret reference derived from its
connection id. The runtime resolves that reference from the managed vault and
never reads an environment fallback for a user connection. Installation
defaults keep their separate provider credential path and environment
migration behavior.
"""

from __future__ import annotations

import hashlib
import re
from dataclasses import dataclass

from ..contracts.exceptions import ConfigurationError
from .vault import SecretStore

CONNECTION_SECRET_PREFIX = "connection-"
CALENDAR_SECRET_PREFIX = "calendar-"
INTEGRATION_SECRET_PREFIX = "integration-"
_MAX_CONNECTION_ID_LENGTH = 100
_CONNECTION_ID = re.compile(r"^[a-z0-9][a-z0-9-]*$")
_CALENDAR_SEGMENT = re.compile(r"^[a-z0-9][a-z0-9-]{0,63}$")
_INTEGRATION_SEGMENT = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$")


class ConnectionSecretError(ConfigurationError):
    """A user connection secret could not be resolved."""

    code = "connection_secret_error"
    public_message = "The connection credential could not be resolved"


class ConnectionSecretMissingError(ConnectionSecretError):
    """The user connection secret is not present in the managed vault."""

    code = "connection_secret_missing"
    http_status = 404
    public_message = "The connection credential is missing from the managed vault"


class ConnectionSecretUnavailableError(ConnectionSecretError):
    """The managed vault is not available for user connection secrets."""

    code = "connection_secret_unavailable"
    http_status = 503
    public_message = "The credential vault is not available"


class ConnectionVerificationUnsupportedError(ConfigurationError):
    """The connection service kind declares no route to verify."""

    code = "connection_verification_unsupported"
    http_status = 400
    public_message = "This connection service kind has no declared health route to verify"


def validate_connection_id(connection_id: str) -> str:
    """Validate a connection id and return it unchanged.

    The id must fit the vault key alphabet with the connection prefix, so the
    storage-safe spelling is lowercase letters, digits and hyphens.
    """
    if (
        not isinstance(connection_id, str)
        or not connection_id
        or len(connection_id) > _MAX_CONNECTION_ID_LENGTH
        or not _CONNECTION_ID.fullmatch(connection_id)
    ):
        raise ValueError("connection id must be lower-case letters, digits and hyphens")
    return connection_id


def connection_secret_ref(connection_id: str) -> str:
    """Return the opaque vault entry name for one connection id.

    The vault accepts only lowercase letters, digits and hyphens, so the
    reference uses ``connection-<connectionId>`` rather than a colon separator.
    """
    return f"{CONNECTION_SECRET_PREFIX}{validate_connection_id(connection_id)}"


def calendar_secret_entry(organization_id: str, connection_id: str) -> str:
    """Return the managed vault entry name for one calendar connection.

    Calendar references use two sanitized segments and can exceed the vault id
    length limit together, so the vault key is a fixed-length digest. It never
    contains token material.
    """
    for value in (organization_id, connection_id):
        if not isinstance(value, str) or _CALENDAR_SEGMENT.fullmatch(value) is None:
            raise ValueError(
                "calendar secret segments must be lower-case letters, digits "
                "and hyphens"
            )
    digest = hashlib.sha256(
        f"{organization_id}/{connection_id}".encode()
    ).hexdigest()
    return f"{CALENDAR_SECRET_PREFIX}{digest}"


def calendar_secret_ref(organization_id: str, connection_id: str) -> str:
    """Return the actual managed vault key for one calendar connection."""
    return (
        f"{CONNECTION_SECRET_PREFIX}"
        f"{calendar_secret_entry(organization_id, connection_id)}"
    )


def integration_secret_entry(organization_id: str, connection_id: str) -> str:
    """Return the managed vault entry name for one Operations connection."""
    for value in (organization_id, connection_id):
        if not isinstance(value, str) or _INTEGRATION_SEGMENT.fullmatch(value) is None:
            raise ValueError(
                "integration secret segments must be letters, digits, "
                "underscores and hyphens"
            )
    digest = hashlib.sha256(
        f"{organization_id}/{connection_id}".encode()
    ).hexdigest()
    return f"{INTEGRATION_SECRET_PREFIX}{digest}"


def integration_secret_ref(organization_id: str, connection_id: str) -> str:
    """Return the actual managed vault key for one Operations connection."""
    return (
        f"{CONNECTION_SECRET_PREFIX}"
        f"{integration_secret_entry(organization_id, connection_id)}"
    )


@dataclass(frozen=True, slots=True)
class ConnectionSecretStatus:
    """Non-secret status of one connection's managed credential."""

    secret_ref: str
    secret_set: bool = False
    restart_required: bool = False
    warning: str | None = None


class ConnectionSecretService:
    """Write-only connection credential access on top of the managed vault.

    User connections resolve from the managed vault only. There is no
    environment fallback: a missing vault entry is a missing secret, and an
    unavailable vault is an unavailable secret.
    """

    def __init__(self, secret_store: SecretStore | None = None) -> None:
        self._store = secret_store

    @property
    def secret_store(self) -> SecretStore | None:
        return self._store

    @property
    def restart_required(self) -> bool:
        """True when another process changed the persisted vault revision."""
        if self._store is None:
            return False
        return self._store.stored_revision() != self._store.revision

    def status(self, connection_id: str) -> ConnectionSecretStatus:
        secret_ref = connection_secret_ref(connection_id)
        if self._store is None:
            return ConnectionSecretStatus(
                secret_ref=secret_ref,
                secret_set=False,
                warning=(
                    "The credential vault is not available; this connection "
                    "has no environment fallback."
                ),
            )
        return ConnectionSecretStatus(
            secret_ref=secret_ref,
            secret_set=self._store.read(secret_ref) is not None,
            restart_required=self.restart_required,
            warning=None,
        )

    def set(self, connection_id: str, api_key: str | None) -> ConnectionSecretStatus:
        """Set, rotate or remove one connection credential without returning it."""
        secret_ref = connection_secret_ref(connection_id)
        if self._store is None:
            raise ConnectionSecretUnavailableError(
                "The credential vault is not available",
                details={"connection_id": connection_id},
            )
        if api_key is None:
            self._store.delete(secret_ref)
        else:
            self._store.set(secret_ref, api_key)
        return self.status(connection_id)

    def resolve(self, connection_id: str) -> str:
        """Resolve one connection secret for runtime use, never for an API reply."""
        secret_ref = connection_secret_ref(connection_id)
        if self._store is None:
            raise ConnectionSecretUnavailableError(
                "The credential vault is not available",
                details={"connection_id": connection_id},
            )
        # Validate the persisted vault before using the in-memory entry, so a
        # corrupt or unreadable vault fails closed instead of resolving stale state.
        self._store.stored_revision()
        secret = self._store.read(secret_ref)
        if not secret:
            raise ConnectionSecretMissingError(
                f"Connection '{connection_id}' has no managed credential",
                details={"connection_id": connection_id},
            )
        return secret


@dataclass(frozen=True, slots=True)
class CalendarSecretStatus:
    """Non-secret status of one calendar connection's managed credential."""

    secret_set: bool = False
    restart_required: bool = False
    warning: str | None = None


class CalendarSecretService:
    """Calendar OAuth secret access on top of the managed vault.

    Calendar connections have no environment fallback. An unavailable, corrupt
    or missing vault entry fails closed. Secrets are returned only to the host
    runtime over the admin-only resolve route.
    """

    def __init__(self, secret_store: SecretStore | None = None) -> None:
        self._connections = ConnectionSecretService(secret_store)

    def status(self, organization_id: str, connection_id: str) -> CalendarSecretStatus:
        status = self._connections.status(
            calendar_secret_entry(organization_id, connection_id)
        )
        return CalendarSecretStatus(
            secret_set=status.secret_set,
            restart_required=status.restart_required,
            warning=status.warning,
        )

    def set(
        self,
        organization_id: str,
        connection_id: str,
        secret: str | None,
    ) -> CalendarSecretStatus:
        status = self._connections.set(
            calendar_secret_entry(organization_id, connection_id), secret
        )
        return CalendarSecretStatus(
            secret_set=status.secret_set,
            restart_required=status.restart_required,
            warning=status.warning,
        )

    def resolve(self, organization_id: str, connection_id: str) -> str:
        return self._connections.resolve(
            calendar_secret_entry(organization_id, connection_id)
        )


@dataclass(frozen=True, slots=True)
class IntegrationSecretStatus:
    """Non-secret status of one Operations connection's managed credential."""

    secret_set: bool = False
    restart_required: bool = False
    warning: str | None = None


class IntegrationSecretService:
    """Operations webhook secret access on top of the managed vault.

    Operations connections have no environment fallback. An unavailable,
    corrupt or missing vault entry fails closed. Secrets are returned only to
    the host runtime over the admin-only resolve route.
    """

    def __init__(self, secret_store: SecretStore | None = None) -> None:
        self._connections = ConnectionSecretService(secret_store)

    def status(
        self, organization_id: str, connection_id: str
    ) -> IntegrationSecretStatus:
        status = self._connections.status(
            integration_secret_entry(organization_id, connection_id)
        )
        return IntegrationSecretStatus(
            secret_set=status.secret_set,
            restart_required=status.restart_required,
            warning=status.warning,
        )

    def set(
        self,
        organization_id: str,
        connection_id: str,
        secret: str | None,
    ) -> IntegrationSecretStatus:
        status = self._connections.set(
            integration_secret_entry(organization_id, connection_id), secret
        )
        return IntegrationSecretStatus(
            secret_set=status.secret_set,
            restart_required=status.restart_required,
            warning=status.warning,
        )

    def resolve(self, organization_id: str, connection_id: str) -> str:
        return self._connections.resolve(
            integration_secret_entry(organization_id, connection_id)
        )


__all__ = [
    "CALENDAR_SECRET_PREFIX",
    "CONNECTION_SECRET_PREFIX",
    "INTEGRATION_SECRET_PREFIX",
    "CalendarSecretService",
    "CalendarSecretStatus",
    "ConnectionSecretError",
    "ConnectionSecretMissingError",
    "ConnectionSecretService",
    "ConnectionSecretStatus",
    "ConnectionSecretUnavailableError",
    "ConnectionVerificationUnsupportedError",
    "IntegrationSecretService",
    "IntegrationSecretStatus",
    "calendar_secret_entry",
    "calendar_secret_ref",
    "connection_secret_ref",
    "integration_secret_entry",
    "integration_secret_ref",
    "validate_connection_id",
]
