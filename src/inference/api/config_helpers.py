"""Shared runtime configuration and verification helpers for API routes."""

from __future__ import annotations

import os
import sqlite3
from collections.abc import Mapping
from typing import Any

from ..configuration.runtime import (
    runtime_settings_from_document,
    updated_runtime_document,
    with_config_version,
)
from ..configuration.settings import ServiceSettings
from ..contracts.exceptions import ConfigurationError, InvalidRequestError
from ..integrations import IntegrationCatalog
from ..providers.registration import check_managed_integrations, effective_enabled
from ..services.container import ServiceContainer
from ..services.provider_verification import endpoint_state, provider_api_key
from ..storage.config import RuntimeConfigStore, clean_runtime_secret_update
from ..storage.verification import VerificationRecord
from .auditing import restore_verification
from .schemas import RuntimeConfig


def updated_document(
    container: ServiceContainer,
    stored: dict[str, Any] | None,
    supplied: dict[str, Any],
) -> dict[str, Any]:
    """The complete document an update produces, or an ``invalid_request`` (400)."""
    try:
        return updated_runtime_document(stored, container.settings, supplied)
    except ConfigurationError as exc:
        raise InvalidRequestError(exc.message, details=exc.details) from exc


def stored_settings(
    container: ServiceContainer, stored: dict[str, Any] | None
) -> ServiceSettings:
    """The settings a restart would use, from the stored document."""
    return runtime_settings_from_document(
        container.settings, updated_document(container, stored, {})
    )


def credential_settings(container: ServiceContainer) -> ServiceSettings:
    if container.config_store is None:
        return container.settings
    return stored_settings(container, container.config_store.load())


def check_verification(
    container: ServiceContainer,
    catalog: IntegrationCatalog,
    stored: dict[str, Any] | None,
    supplied: dict[str, Any],
    after: ServiceSettings,
) -> list[str]:
    """Refuse an enable the endpoint has not passed, and list stale records.

    A provider that a request turns on, or whose endpoint a request moves, needs
    a successful test of the endpoint that request would leave in place. A
    record that no longer describes the configuration is returned so the caller
    clears it after the document is saved.
    """
    verifications = container.verifications
    if verifications is None:
        return []
    before = stored_settings(container, stored)
    submitted = supplied.get("providers") or {}
    invalidated: list[str] = []
    for loaded in catalog.for_kind("inference"):
        definition = loaded.definition
        name = definition.id
        state_before = endpoint_state(loaded, before, None, os.environ)
        state_after = endpoint_state(loaded, after, verifications, os.environ)
        # Enablement has two channels: the managed map and a legacy group's own
        # ``enabled`` flag. Reading the effective value keeps the gate on the
        # same path registration takes.
        enabled_before = effective_enabled(definition, before)
        enabled_after = effective_enabled(definition, after)
        moved = state_before.base_url != state_after.base_url
        turned_on = enabled_after and not enabled_before
        # A key the request leaves unchanged would follow the endpoint. A key it
        # supplies, replaces or removes does not carry the old secret away.
        key_before = provider_api_key(
            definition,
            before,
            os.environ,
            credential_resolver=container.credential_resolver,
        )
        key_after = provider_api_key(
            definition,
            after,
            os.environ,
            credential_resolver=container.credential_resolver,
        )
        key_carried = key_after is not None and key_after == key_before
        verification = state_after.verification
        needs_pass = enabled_after and (
            turned_on or submitted.get(name) is True or moved
        )
        if needs_pass and verification is None:
            raise InvalidRequestError(
                (
                    f"Integration '{name}' has not passed endpoint verification; "
                    "test the connection before enabling or moving it"
                ),
                details={
                    "definition": name,
                    "field": (
                        f"integration_endpoints.{name}"
                        if moved
                        else f"providers.{name}"
                    ),
                },
            )
        if key_carried and (needs_pass or moved):
            if verification is None or not verification.credential_sent:
                raise InvalidRequestError(
                    (
                        f"Integration '{name}' has not passed a verification that "
                        "used its credential; "
                        + (
                            "remove or replace the credential before moving its endpoint"
                            if moved
                            else "test the endpoint with its credential before enabling it"
                        )
                    ),
                    details={
                        "definition": name,
                        "field": (
                            f"integration_endpoints.{name}"
                            if moved
                            else f"providers.{name}"
                        ),
                    },
                )
        if state_after.stale:
            invalidated.append(name)
    return invalidated


def apply_admin_config_update(
    config: RuntimeConfig,
    container: ServiceContainer,
    catalog: IntegrationCatalog,
    invalidated: list[str],
    stored: dict[str, Any] | None,
) -> tuple[dict[str, Any], dict[str, Any]]:
    # Only the supplied fields are serialised, so a client can send the one
    # setting it changes; the rest of the stored document is kept, field by
    # field, including inside a provider section. ``null`` clears a setting.
    raw_supplied = config.model_dump(mode="json", exclude_unset=True)
    # Provider credentials are not stored in this document. A placeholder
    # or null is a no-op; a plaintext key is rejected and points the caller
    # at the write-only credential endpoint instead of the environment.
    supplied, rejected_secrets = clean_runtime_secret_update(raw_supplied)
    if rejected_secrets:
        raise InvalidRequestError(
            "Provider API keys are not set through /v1/admin/config; use "
            "PUT /v1/admin/integrations/{integration_id}/credential or set "
            "the provider environment variable and restart",
            details={"setting": rejected_secrets[0]},
        )
    # Persist the validated, complete document, so GET returns exactly what
    # took effect and cleared settings cannot fall back to the environment.
    # The store strips provider credentials before the write.
    document = updated_document(container, stored, supplied)
    candidate = runtime_settings_from_document(container.settings, document)
    try:
        check_managed_integrations(candidate, catalog)
    except ConfigurationError as exc:
        raise InvalidRequestError(exc.message, details=exc.details) from exc
    invalidated.extend(
        check_verification(container, catalog, stored, supplied, candidate)
    )
    return with_config_version(document), document


def clear_invalidated_verifications(
    container: ServiceContainer,
    invalidated: list[str],
    connection: sqlite3.Connection | None,
    _document: dict[str, Any],
) -> None:
    verifications = container.verifications
    if verifications is None:
        return
    for name in invalidated:
        verifications.clear(name, connection=connection)


def restore_invalidated_verifications(
    container: ServiceContainer,
    invalidated: list[str],
    previous_verifications: Mapping[str, VerificationRecord],
) -> None:
    verifications = container.verifications
    if verifications is None:
        return
    for name in invalidated:
        restore_verification(verifications, name, previous_verifications.get(name))


def rollback_admin_config(
    store: RuntimeConfigStore,
    container: ServiceContainer,
    previous_document: dict[str, Any],
    invalidated: list[str],
    previous_verifications: Mapping[str, VerificationRecord],
) -> None:
    store.restore(previous_document)
    restore_invalidated_verifications(container, invalidated, previous_verifications)


def changed_settings(config: RuntimeConfig) -> list[str]:
    """The supplied setting paths, including one level of nested section."""
    changed: set[str] = set()
    for name in config.model_fields_set:
        value = getattr(config, name)
        if isinstance(value, dict):
            if value:
                changed.update(f"{name}.{key}" for key in value)
            else:
                changed.add(name)
            continue
        nested = getattr(value, "model_fields_set", None)
        if nested:
            changed.update(f"{name}.{field}" for field in nested)
        else:
            changed.add(name)
    return sorted(changed)


__all__ = [
    "apply_admin_config_update",
    "changed_settings",
    "check_verification",
    "clear_invalidated_verifications",
    "credential_settings",
    "restore_invalidated_verifications",
    "rollback_admin_config",
    "stored_settings",
    "updated_document",
]
