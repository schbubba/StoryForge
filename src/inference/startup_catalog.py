"""Startup catalog loading with warning and error occurrence reporting.

The service loads the shipped integration catalog and then an optional override
directory. This module owns the log and occurrence records that make an
operator-provided override visible during startup.
"""

from __future__ import annotations

import logging
from collections.abc import Callable
from pathlib import Path

from .configuration.settings import ServiceSettings
from .contracts.diagnostics import ErrorOccurrence
from .contracts.exceptions import ConfigurationError
from .integrations import (
    KNOWN_ADAPTERS,
    IntegrationCatalog,
    IntegrationLoadError,
    default_override_catalog,
    load_catalog,
    shipped_catalog,
)
from .monitoring.diagnostics import (
    attach_occurrence,
    build_error_occurrence,
    build_occurrence,
)
from .storage.diagnostics import DiagnosticOccurrenceStore


def _override_directory(settings: ServiceSettings) -> tuple[Path | None, bool]:
    """The directory to read, and whether an operator named it.

    Unset means the documented per-user location, so a file dropped there is
    read without setting anything. An empty value means no overrides at all.
    The second item separates a normal absence from a mistake: a default
    directory that does not exist is every fresh install, while a configured
    one that does not exist is worth saying out loud.
    """
    value = settings.integrations_path
    if value is None:
        return default_override_catalog().resolve(), False
    value = value.strip()
    if not value:
        return None, False
    # Resolve against the working directory once, so the log names the path the
    # process actually read rather than a relative name that may mean another.
    return Path(value).expanduser().resolve(), True


def _warn_catalog(
    log: logging.Logger,
    occurrence_store: DiagnosticOccurrenceStore | None,
    code: str,
    message: str,
    path: Path,
) -> None:
    log.warning(
        "%s",
        message,
        extra={
            "setting": "integrations_path",
            "path": str(path),
            "diagnostic_code": code,
            "category": "integration",
            "source_boundary": "integration.catalog",
        },
    )
    if occurrence_store is not None:
        occurrence_store.record(
            build_occurrence(
                severity="warning",
                code=code,
                operation="integration.catalog.load",
                message=message,
                source_boundary="integration.catalog",
                details={"setting": "integrations_path"},
            )
        )


def _attach_and_record(
    error: BaseException,
    occurrence: ErrorOccurrence,
    occurrence_store: DiagnosticOccurrenceStore | None,
) -> None:
    attach_occurrence(error, occurrence)
    if occurrence_store is not None:
        occurrence_store.record(occurrence)


def _invalid_override_error(
    overrides: Path, occurrence_store: DiagnosticOccurrenceStore | None
) -> ConfigurationError:
    # A named path that is not a directory is an operator mistake.
    error = ConfigurationError(
        f"The integration override path is not a directory: {overrides}",
        details={"setting": "integrations_path", "path": str(overrides)},
    )
    occurrence = build_error_occurrence(
        error,
        code="integration.override-path-invalid",
        operation="integration.catalog.load",
        source_boundary="integration.catalog",
        details={"setting": "integrations_path"},
    )
    _attach_and_record(error, occurrence, occurrence_store)
    return error


def load_startup_catalog(
    settings: ServiceSettings,
    occurrence_store: DiagnosticOccurrenceStore | None = None,
    *,
    log: logging.Logger,
    loader: Callable[..., IntegrationCatalog] = load_catalog,
) -> IntegrationCatalog:
    """Load the shipped catalog, then the override directory.

    The log line says what each directory contributed, because a definition an
    operator placed outside the package is otherwise invisible: it changes the
    catalog hash and the provider list and nothing else names it.
    """
    overrides, configured = _override_directory(settings)
    if overrides is not None and not overrides.is_dir():
        if overrides.exists():
            if configured:
                raise _invalid_override_error(overrides, occurrence_store)
            _warn_catalog(
                log,
                occurrence_store,
                "integration.override-path-invalid",
                "Integration override path is not a directory; reading none",
                overrides,
            )
        elif configured:
            _warn_catalog(
                log,
                occurrence_store,
                "integration.override-missing",
                "Integration override directory does not exist; reading none",
                overrides,
            )
        else:
            log.debug(
                "No integration override directory; reading the shipped catalog only",
                extra={"setting": "integrations_path", "path": str(overrides)},
            )
    shipped = shipped_catalog()
    if overrides is not None and shipped.resolve().is_relative_to(overrides):
        # Reading the shipped catalog again as if it were overrides would report
        # every shipped definition as an override, which is never what is meant.
        _warn_catalog(
            log,
            occurrence_store,
            "integration.override-contains-shipped",
            "The integration override directory contains the shipped catalog; reading none",
            overrides,
        )
        overrides = None
    try:
        catalog = loader(shipped, overrides, adapters=KNOWN_ADAPTERS)
    except IntegrationLoadError as error:
        occurrence = build_error_occurrence(
            error,
            code="integration.catalog-load-failed",
            operation="integration.catalog.load",
            source_boundary="integration.catalog",
        )
        _attach_and_record(error, occurrence, occurrence_store)
        raise
    from_overrides = sorted(
        f"{kind}/{integration_id}"
        for (kind, integration_id), entry in catalog.entries.items()
        if entry.origin == "override"
    )
    named = f" ({', '.join(from_overrides)})" if from_overrides else ""
    log.info(
        "Loaded the integration catalog: %d shipped, %d from the override directory%s",
        len(catalog) - len(from_overrides),
        len(from_overrides),
        named,
        extra={
            "catalog_hash": catalog.digest,
            "overrides": from_overrides,
            "override_path": str(overrides) if overrides else None,
        },
    )
    return catalog
