"""Startup preparation helpers for the inference service.

The application factory in :mod:`inference.main` owns routes, middleware and
exception handlers. This module owns the startup work it delegates: storage and
vault initialization, auth setup and audit startup. Loopback bind rules live in
:mod:`inference.security.loopback`, and catalog loading and reporting live in
:mod:`inference.startup_catalog`.
"""

from __future__ import annotations

import logging
from dataclasses import dataclass

from .audit import AuditEmitter
from .configuration.runtime import load_runtime_settings
from .configuration.settings import ServiceSettings
from .contracts.exceptions import ConfigurationError
from .security import AuthService
from .storage.config import RuntimeConfigStore
from .storage.database import Database
from .storage.diagnostics import DiagnosticOccurrenceStore
from .storage.keys import ApiKeyStore
from .storage.vault import SecretStore, open_secret_vault
from .storage.verification import IntegrationVerificationStore


@dataclass(frozen=True)
class StartupResources:
    """Effective settings and the stores resolved while the app starts."""

    settings: ServiceSettings
    config_store: RuntimeConfigStore | None
    api_keys: ApiKeyStore | None
    verifications: IntegrationVerificationStore | None
    secret_store: SecretStore | None
    diagnostic_store: DiagnosticOccurrenceStore | None


def prepare_startup(
    settings: ServiceSettings,
    *,
    enable_database: bool,
    config_store: RuntimeConfigStore | None,
    api_keys: ApiKeyStore | None,
    verifications: IntegrationVerificationStore | None,
    secret_store: SecretStore | None,
    log: logging.Logger,
) -> StartupResources:
    """Open vault and database stores and load stored runtime settings."""
    effective = settings
    resolved_config_store = config_store
    resolved_api_keys = api_keys
    resolved_verifications = verifications
    resolved_secret_store = secret_store
    diagnostic_store: DiagnosticOccurrenceStore | None = None
    if enable_database and effective.database_path:
        # Open and validate the vault before touching the database so a
        # corrupt vault fails startup without writing runtime state.
        if resolved_secret_store is None:
            resolved_secret_store = open_secret_vault(effective.database_path)
        database = Database(effective.database_path)
        database.initialize()
        diagnostic_store = DiagnosticOccurrenceStore(database)
        diagnostic_store.cleanup()
        resolved_config_store = RuntimeConfigStore(database)
        resolved_api_keys = ApiKeyStore(database)
        resolved_verifications = IntegrationVerificationStore(database)
        effective, _ = load_runtime_settings(
            effective, resolved_config_store, occurrence_store=diagnostic_store
        )
    elif enable_database:
        # An empty path deliberately keeps the service environment-only, as
        # the local engine harness needs when it changes provider settings
        # between starts.
        log.warning(
            "Runtime configuration database disabled; using environment settings",
            extra={
                "setting": "database_path",
                "diagnostic_code": "configuration.database-disabled",
                "category": "configuration",
                "source_boundary": "inference.service",
            },
        )
    return StartupResources(
        settings=effective,
        config_store=resolved_config_store,
        api_keys=resolved_api_keys,
        verifications=resolved_verifications,
        secret_store=resolved_secret_store,
        diagnostic_store=diagnostic_store,
    )


def build_auth_service(
    settings: ServiceSettings,
    api_keys: ApiKeyStore | None,
    *,
    network_bind: bool,
    log: logging.Logger,
) -> AuthService | None:
    """Create authentication when enabled and ensure its bootstrap key."""
    if not settings.auth_enabled:
        return None
    if api_keys is None:
        raise ConfigurationError(
            "Authentication requires a SQLite API-key store",
            details={"setting": "auth_enabled"},
        )
    auth = AuthService(api_keys, enabled=True)
    bootstrap = (
        settings.auth_bootstrap_token.get_secret_value()
        if settings.auth_bootstrap_token is not None
        else None
    )
    auth.ensure_bootstrap(bootstrap)
    if network_bind:
        log.warning(
            "Inference service bound to %s; health stays public and every "
            "other request needs an API key",
            settings.host,
            extra={"setting": "host", "host": settings.host},
        )
    return auth


async def start_audit_emitter(
    settings: ServiceSettings,
    audit_emitter: AuditEmitter | None,
) -> AuditEmitter | None:
    """Resolve and start the configured audit emitter, when present."""
    resolved_audit = (
        audit_emitter
        if audit_emitter is not None
        else AuditEmitter.from_settings(settings)
    )
    if resolved_audit is not None:
        await resolved_audit.start()
    return resolved_audit
