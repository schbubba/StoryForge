"""The adapters this build knows, and what each one accepts.

An adapter is code. This table is only the metadata the loader checks a
definition against; it runs nothing and is not wired into the service.

The settings model beside each adapter is the tuning the adapter reads once a
provider exists. It is here, not in the provider layer, because the loader needs
the field names to refuse a `required` flag that could never fail.
"""

from __future__ import annotations

from collections.abc import Mapping
from types import MappingProxyType

from pydantic import BaseModel

from ..configuration.settings import AirLLMSettings, OpenAISettings
from .loader import AdapterSpec
from .routes import HTTP_ROUTES

#: Adapter id -> the kind, protocols, quirks and settings model it accepts.
KNOWN_ADAPTERS: Mapping[str, AdapterSpec] = MappingProxyType(
    {
        # In-process: the engine runs inside this service and has no endpoint.
        "airllm": AdapterSpec(
            kind="inference",
            protocols=frozenset({"none"}),
            settings_group=AirLLMSettings,
        ),
        # OpenAI-compatible HTTP with server-sent events for streaming. A
        # hosted API and a local engine both use it; the definition names the
        # adapter.
        "openai-compatible": AdapterSpec(
            kind="inference",
            protocols=frozenset({"sse"}),
            routes=HTTP_ROUTES,
            settings_group=OpenAISettings,
        ),
    }
)

#: Adapter id -> the settings model its definition's references feed.
ADAPTER_SETTINGS: Mapping[str, type[BaseModel]] = MappingProxyType(
    {
        name: spec.settings_group
        for name, spec in KNOWN_ADAPTERS.items()
        if spec.settings_group is not None
    }
)
