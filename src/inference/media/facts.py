"""Media engine identity, read from the shipped integration definitions.

An engine class owns its pipeline. The name, version, model, licence,
attribution, execution, modality, description and extra capabilities come from
``integrations/media/<id>/integration.yaml``. A code engine with no definition
cannot start, so the two cannot disagree.
"""

from __future__ import annotations

from dataclasses import dataclass
from functools import lru_cache

from ..contracts.media import MediaExecution, MediaModality
from ..integrations.adapters import KNOWN_ADAPTERS
from ..integrations.definition import IntegrationDefinition
from ..integrations.loader import IntegrationCatalog, load_catalog
from ..integrations.paths import shipped_catalog


@dataclass(frozen=True, slots=True)
class MediaEngineFacts:
    """Everything a media engine reports about itself."""

    engine_id: str
    display_name: str
    version: str
    model_id: str
    licence: str
    attribution: str | None
    execution: MediaExecution
    description: str
    capabilities: tuple[str, ...]
    modality: MediaModality


def _facts(definition: IntegrationDefinition) -> MediaEngineFacts:
    media = definition.media
    if definition.kind != "media" or media is None:
        raise ValueError(f"integration '{definition.id}' is not a media definition")
    return MediaEngineFacts(
        engine_id=definition.id,
        display_name=definition.name,
        version=definition.version,
        model_id=media.model,
        licence=media.licence,
        attribution=media.attribution,
        execution=MediaExecution(media.execution),
        description=definition.description,
        capabilities=media.capabilities,
        modality=MediaModality(media.modality),
    )


def media_facts_from_catalog(catalog) -> dict[str, MediaEngineFacts]:
    """Read one facts row per media definition from an already loaded catalog.

    Both shipped and override entries count: a merged catalog is the source the
    running service reads. A definition without the block describes an engine
    this build does not ship, so it has no facts row and no engine registers.
    """
    facts: dict[str, MediaEngineFacts] = {}
    for entry in catalog.for_kind("media"):
        if entry.definition.media is None:
            continue
        try:
            row = _facts(entry.definition)
        except ValueError as exc:
            raise ValueError(f"{entry.source}: {exc}") from exc
        facts[row.engine_id] = row
    return facts


@lru_cache(maxsize=1)
def shipped_media_catalog() -> IntegrationCatalog:
    """The shipped catalog, loaded once per process."""
    return load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)


@lru_cache(maxsize=1)
def shipped_media_facts() -> dict[str, MediaEngineFacts]:
    """The shipped media definitions, loaded once per process."""
    return media_facts_from_catalog(shipped_media_catalog())


def rest_media_definitions(
    catalog: IntegrationCatalog,
) -> list[tuple[IntegrationDefinition, MediaEngineFacts]]:
    """Every ``rest`` media definition, with the facts its engine reports."""
    rows: list[tuple[IntegrationDefinition, MediaEngineFacts]] = []
    for entry in catalog.for_kind("media"):
        if entry.definition.adapter != "rest" or entry.definition.media is None:
            continue
        rows.append((entry.definition, _facts(entry.definition)))
    return rows


def facts_for(engine_id: str) -> MediaEngineFacts:
    """The shipped definition for one engine, or a clear startup error."""
    try:
        return shipped_media_facts()[engine_id]
    except KeyError:
        known = ", ".join(sorted(shipped_media_facts())) or "none"
        raise LookupError(
            f"Media engine '{engine_id}' has no shipped definition; "
            f"defined engines: {known}"
        ) from None


__all__ = [
    "MediaEngineFacts",
    "facts_for",
    "media_facts_from_catalog",
    "rest_media_definitions",
    "shipped_media_catalog",
    "shipped_media_facts",
]
