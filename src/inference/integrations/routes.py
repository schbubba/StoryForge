"""The wire routes a definition declares.

A definition names the method and the path of every operation the adapter
sends. The adapter reads the paths from here, so no client holds one of its own:
the definition is the only owner of that per-provider fact.

A path is relative to ``endpoint.default``. The loader refuses a leading ``/``,
a scheme and ``..`` in any path, and a ``{placeholder}`` in one of the routes an
HTTP adapter sends, so such a route is a literal the adapter sends as written.
"""

from __future__ import annotations

from collections.abc import Mapping
from dataclasses import dataclass
from types import MappingProxyType

from ..contracts.exceptions import ConfigurationError
from .definition import IntegrationDefinition

CHAT = "chat"
MODELS = "list_models"
HEALTH = "health"

#: The capability ids an HTTP adapter sends, and the method it sends for each.
#: The loader holds a definition to this table; a capability with another
#: method is refused before any provider exists.
ROUTE_METHODS: Mapping[str, str] = MappingProxyType(
    {CHAT: "POST", MODELS: "GET", HEALTH: "GET"}
)

#: What an HTTP adapter cannot work without.
HTTP_ROUTES: frozenset[str] = frozenset(ROUTE_METHODS)


@dataclass(frozen=True, slots=True)
class Routes:
    """The three paths an HTTP adapter sends, read from one definition."""

    chat: str
    models: str
    health: str

    @classmethod
    def from_definition(cls, definition: IntegrationDefinition) -> Routes:
        """Read the paths, refusing a definition the loader should have stopped.

        The loader already holds a definition to the same rule, and reports the
        file and the field. This check stays because a definition can also reach
        an adapter in a test, and a route that cannot work must fail with the
        definition and the route named, not with a ``KeyError``.
        """
        declared = {capability.id: capability for capability in definition.capabilities}
        paths: dict[str, str] = {}
        for name, method in ROUTE_METHODS.items():
            capability = declared.get(name)
            if capability is None or capability.method != method or not capability.path:
                raise ConfigurationError(
                    f"Integration '{definition.id}' declares no '{name}' route "
                    f"sent with {method}",
                    details={"definition": definition.id, "route": name},
                )
            paths[name] = capability.path
        return cls(chat=paths[CHAT], models=paths[MODELS], health=paths[HEALTH])
