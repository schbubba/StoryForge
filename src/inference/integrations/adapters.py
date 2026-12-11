"""The adapters this build knows, and what each one accepts.

An adapter is code. This table is only the metadata the loader checks a
definition against; the adapter registry binds each entry to its factory.

The settings model beside each adapter is the tuning the adapter reads once a
provider exists. It is here, not in the provider layer, because the loader needs
the field names to refuse a `required` flag that could never fail.
"""

from __future__ import annotations

from collections.abc import Mapping
from types import MappingProxyType

from pydantic import BaseModel

from ..configuration.settings import AnthropicSettings, OpenAISettings
from .loader import AdapterSpec
from .routes import HTTP_ROUTES

#: Adapter id -> the kind, protocols, routes and settings model it accepts.
KNOWN_ADAPTERS: Mapping[str, AdapterSpec] = MappingProxyType(
    {
        # OpenAI-compatible HTTP with server-sent events for streaming. A
        # hosted API and a local engine both use it; the definition names the
        # adapter.
        "openai-compatible": AdapterSpec(
            kind="inference",
            protocols=frozenset({"sse"}),
            routes=HTTP_ROUTES,
            settings_group=OpenAISettings,
        ),
        # Anthropic's Messages API. Its own adapter keeps the system prompt,
        # content blocks and tool traffic that this contract shapes differently.
        "anthropic": AdapterSpec(
            kind="inference",
            protocols=frozenset({"sse"}),
            routes=HTTP_ROUTES,
            settings_group=AnthropicSettings,
        ),
        # Media engines run in this process. The definition describes the
        # engine; the pipeline stays in ``inference.media``.
        "built-in-media": AdapterSpec(
            kind="media",
            protocols=frozenset({"none"}),
        ),
        # Synchronous hosted media. The definition names one closed request
        # builder and one result mapping; the adapter holds no provider facts.
        "rest": AdapterSpec(
            kind="media",
            protocols=frozenset({"rest"}),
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
