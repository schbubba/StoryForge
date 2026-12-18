"""Credential precedence for provider and media definition ids.

Managed vault entries win over environment values. Environment fallback is
deprecated after managed migration; using one logs a non-secret warning once per
definition. Removing a managed entry exposes a remaining environment value; a
present environment value is never copied into the vault. When both exist, the
environment value is ignored with a warning that names only the definition id.
"""

from __future__ import annotations

import logging
from collections.abc import Callable, Mapping
from contextvars import ContextVar, Token
from dataclasses import dataclass, field

from ..configuration.settings import IntegrationOverride, read_integration_override
from ..contracts.exceptions import ConfigurationError
from ..monitoring.diagnostics import build_occurrence
from .vault import CredentialSource, KeyProtection, SecretStore

logger = logging.getLogger(__name__)


def override_api_key(override: IntegrationOverride) -> str | None:
    """Read one definition override's key without printing it."""
    return override.api_key.get_secret_value() if override.api_key is not None else None


def definition_environment_key(
    definition_id: str, *, environ: Mapping[str, str] | None = None
) -> str | None:
    """Read a definition's direct environment credential, including __TOKEN."""
    return override_api_key(
        read_integration_override(definition_id, environ=environ)
    )


@dataclass(frozen=True, slots=True)
class ResolvedCredential:
    """One effective credential and where it came from; value is never printed."""

    api_key: str | None = field(default=None, repr=False)
    source: CredentialSource = "unset"
    ignored_environment: bool = False


@dataclass(frozen=True, slots=True)
class CredentialStatus:
    api_key_set: bool
    api_key_source: CredentialSource = "unset"
    warning: str | None = None


class ConnectionCredentialMismatchError(ConfigurationError):
    """An active connection is not valid for the provider or media engine called."""

    code = "connection_credential_mismatch"
    http_status = 403
    public_message = "The active connection cannot be used by this service"


@dataclass(frozen=True, slots=True)
class ActiveConnectionCredential:
    """The verified connection credential for the current step execution."""

    service_kind: str
    connection_id: str
    operation: str
    api_key: str | None = field(default=None, repr=False)
    installation_default: bool = False


_ACTIVE_CONNECTION: ContextVar[ActiveConnectionCredential | None] = ContextVar(
    "active_connection_credential", default=None
)


def current_connection_credential() -> ActiveConnectionCredential | None:
    """The verified connection credential of the running step, if any."""
    return _ACTIVE_CONNECTION.get()


def set_active_connection_credential(
    credential: ActiveConnectionCredential,
) -> Token[ActiveConnectionCredential | None]:
    """Bind one verified connection credential to the current execution."""
    return _ACTIVE_CONNECTION.set(credential)


def reset_active_connection_credential(
    token: Token[ActiveConnectionCredential | None],
) -> None:
    """Restore the previous connection credential after a step finishes."""
    _ACTIVE_CONNECTION.reset(token)


def require_active_connection(service_kind: str, operation: str) -> None:
    """Refuse a provider or media call that does not match the active connection."""
    active = current_connection_credential()
    if active is None:
        return
    if active.service_kind != service_kind or active.operation != operation:
        raise ConnectionCredentialMismatchError(
            "The active connection cannot be used by this service"
        )


def active_connection_api_key(
    service_kind: str,
    operation: str,
    fallback: Callable[[], str | None],
) -> str | None:
    """Use the verified user vault key, or the installation default fallback.

    A user connection never falls back to the installation credential. An
    installation-default connection keeps the existing provider/media path.
    """
    require_active_connection(service_kind, operation)
    active = current_connection_credential()
    if active is None or active.installation_default:
        return fallback()
    if not active.api_key:
        raise ConnectionCredentialMismatchError(
            "The active connection has no credential"
        )
    return active.api_key


class CredentialResolver:
    """Combine a managed secret store with the existing environment layer."""

    def __init__(
        self,
        secret_store: SecretStore | None = None,
        *,
        occurrence_store: object | None = None,
    ) -> None:
        self._store = secret_store
        self._occurrence_store = occurrence_store
        self._warned_ignored: set[str] = set()
        self._warned_environment: set[str] = set()

    def _warn_credential(
        self,
        code: str,
        message: str,
        definition_id: str,
        source: str,
    ) -> None:
        logger.warning(
            "%s",
            message,
            extra={
                "definition": definition_id,
                "credential_source": source,
                "diagnostic_code": code,
                "category": "configuration",
                "source_boundary": "inference.service",
            },
        )
        occurrence = build_occurrence(
            severity="warning",
            code=code,
            operation="credential.resolve",
            message=message,
            source_boundary="inference.service",
            integration_id=definition_id,
            details={"setting": "credential_source"},
        )
        recorder = getattr(self._occurrence_store, "record", None)
        if callable(recorder):
            recorder(occurrence)

    @property
    def secret_store(self) -> SecretStore | None:
        return self._store

    @property
    def key_protection(self) -> KeyProtection | None:
        return self._store.key_protection if self._store is not None else None

    @property
    def revision(self) -> int:
        return self._store.revision if self._store is not None else 0

    @property
    def restart_required(self) -> bool:
        """True only when the persisted vault changed outside this process.

        A live API write updates the in-memory entries too, so it needs no
        restart. A revision written by another process is not loaded yet.
        """
        if self._store is None:
            return False
        return self._store.stored_revision() != self._store.revision

    def resolve(
        self, definition_id: str, environment_value: str | None
    ) -> ResolvedCredential:
        managed = (
            self._store.read(definition_id) if self._store is not None else None
        )
        environment = (environment_value or "").strip() or None
        if managed:
            ignored = environment is not None
            if ignored and definition_id not in self._warned_ignored:
                self._warned_ignored.add(definition_id)
                self._warn_credential(
                    "configuration.credential-both-sources",
                    (
                        f"Managed credential for '{definition_id}' is in use; "
                        "its environment value is ignored"
                    ),
                    definition_id,
                    "managed",
                )
            return ResolvedCredential(
                api_key=managed,
                source="managed",
                ignored_environment=ignored,
            )
        if environment is not None:
            if definition_id not in self._warned_environment:
                self._warned_environment.add(definition_id)
                self._warn_credential(
                    "configuration.credential-deprecated",
                    (
                        f"Environment credential for '{definition_id}' is deprecated; "
                        "store it in the managed vault and unset its environment variable"
                    ),
                    definition_id,
                    "environment",
                )
            return ResolvedCredential(api_key=environment, source="environment")
        return ResolvedCredential()

    def status(
        self, definition_id: str, environment_value: str | None
    ) -> CredentialStatus:
        resolved = self.resolve(definition_id, environment_value)
        return CredentialStatus(
            api_key_set=resolved.api_key is not None,
            api_key_source=resolved.source,
            warning=(both_sources_warning() if resolved.ignored_environment else None),
        )


def both_sources_warning() -> str:
    """The non-secret warning when a managed key hides an environment key."""
    return "A managed credential is in use; the environment credential is ignored."


def environment_fallback_warning() -> str:
    """The non-secret warning when removing a key reveals the environment key."""
    return "The managed credential was removed; the environment credential is now in use."


__all__ = [
    "ActiveConnectionCredential",
    "ConnectionCredentialMismatchError",
    "CredentialResolver",
    "active_connection_api_key",
    "current_connection_credential",
    "require_active_connection",
    "reset_active_connection_credential",
    "set_active_connection_credential",
    "CredentialStatus",
    "ResolvedCredential",
    "both_sources_warning",
    "definition_environment_key",
    "environment_fallback_warning",
    "override_api_key",
]
