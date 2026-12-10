"""The adapters this build knows, and what each one accepts.

An adapter is code. This table is only the metadata the loader checks a
definition against; it runs nothing and is not wired into the service.
"""

from __future__ import annotations

from collections.abc import Mapping
from types import MappingProxyType

from .loader import AdapterSpec
from .routes import HTTP_ROUTES

#: Adapter id -> the kind, protocols and quirks it accepts.
KNOWN_ADAPTERS: Mapping[str, AdapterSpec] = MappingProxyType(
    {
        # In-process: the engine runs inside this service and has no endpoint.
        "airllm": AdapterSpec(kind="inference", protocols=frozenset({"none"})),
        # OpenAI-compatible HTTP with server-sent events for streaming.
        "colibri": AdapterSpec(
            kind="inference", protocols=frozenset({"sse"}), routes=HTTP_ROUTES
        ),
        # The hosted implementation of the same wire contract.
        "openai-compatible": AdapterSpec(
            kind="inference", protocols=frozenset({"sse"}), routes=HTTP_ROUTES
        ),
    }
)
