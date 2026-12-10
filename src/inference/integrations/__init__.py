"""Declarative integration definitions.

A definition is YAML that names an adapter; the adapter is code. The loader is
the only validator, so the service, the tools and the tests agree on what a
valid definition is. See ``docs/design/declarative-integrations.md``.
"""

from .adapters import KNOWN_ADAPTERS
from .definition import SCHEMA_VERSION, IntegrationDefinition
from .loader import (
    DEFINITION_FILE_NAME,
    AdapterSpec,
    IntegrationCatalog,
    LoadedIntegration,
    load_catalog,
    load_directory,
    load_file,
    load_text,
)
from .paths import (
    ShippedCatalogMissing,
    default_override_catalog,
    override_catalog_for,
    shipped_catalog,
)
from .references import Reference, ReferenceSyntaxError
from .resolver import ResolvedIntegration, ResolvedValue, resolve_integration
from .validation import IntegrationLoadError

__all__ = [
    "DEFINITION_FILE_NAME",
    "KNOWN_ADAPTERS",
    "SCHEMA_VERSION",
    "AdapterSpec",
    "IntegrationCatalog",
    "IntegrationDefinition",
    "IntegrationLoadError",
    "LoadedIntegration",
    "Reference",
    "ReferenceSyntaxError",
    "ResolvedIntegration",
    "ResolvedValue",
    "load_catalog",
    "load_directory",
    "load_file",
    "load_text",
    "resolve_integration",
    "ShippedCatalogMissing",
    "default_override_catalog",
    "override_catalog_for",
    "shipped_catalog",
]
