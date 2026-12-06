"""Shape the generated OpenAPI document for the .NET client.

Two JSON Schema shapes are unfriendly to Kiota:

* An optional scalar is emitted as ``anyOf: [{"type": "string"}, {"type": "null"}]``.
  Kiota maps that composition to a generated wrapper class, so callers must write
  ``new ChatMessage_content { String = "..." }`` instead of ``Content = "..."``.
  OpenAPI 3.1 allows a type array, ``"type": ["string", "null"]``, which Kiota
  maps to a nullable scalar. ``$ref`` nullables keep ``anyOf``: a reference
  cannot carry a type array.
* ``StreamEvent`` is the SSE frame body, but SSE has no schema slot in OpenAPI,
  so FastAPI never adds the model to ``components``. It is published explicitly
  and referenced from the streaming operation.

The rewrite is applied by :func:`inference.main.create_app`, and therefore by
``scripts/export_openapi.py`` too, so the served document and the committed
artifact stay identical. It is idempotent.
"""

from __future__ import annotations

import copy
from typing import Any

from pydantic.json_schema import models_json_schema

from ..contracts.responses import StreamEvent

STREAM_EVENT_REF = "#/components/schemas/StreamEvent"
_NULL_SCHEMA = {"type": "null"}


def _nullable_type_array(node: dict[str, Any]) -> dict[str, Any] | None:
    """Rewrite a scalar ``anyOf: [T, null]`` as ``type: [T, "null"]``."""
    any_of = node.get("anyOf")
    if not isinstance(any_of, list) or len(any_of) != 2:
        return None
    if _NULL_SCHEMA not in any_of:
        return None
    remaining = [part for part in any_of if part != _NULL_SCHEMA]
    if len(remaining) != 1:
        return None
    other = remaining[0]
    if not isinstance(other, dict) or "$ref" in other:
        return None
    base = other.get("type")
    if not isinstance(base, str):
        return None
    merged = {**node, **other}
    merged.pop("anyOf", None)
    merged["type"] = [base, "null"]
    return merged


def _rewrite_nullables(node: Any) -> Any:
    if isinstance(node, dict):
        rewritten = _nullable_type_array(node)
        if rewritten is not None:
            return _rewrite_nullables(rewritten)
        return {key: _rewrite_nullables(value) for key, value in node.items()}
    if isinstance(node, list):
        return [_rewrite_nullables(item) for item in node]
    return node


def _publish_stream_event_schema(document: dict[str, Any]) -> None:
    schemas = document.setdefault("components", {}).setdefault("schemas", {})
    generated, definitions = models_json_schema(
        [(StreamEvent, "serialization")],
        ref_template="#/components/schemas/{model}",
    )
    published = generated.get("$defs") or (definitions or {}).get("$defs") or {}
    for name, definition in published.items():
        schemas.setdefault(name, definition)


def normalise_openapi(document: dict[str, Any]) -> dict[str, Any]:
    """Return a copy of ``document`` shaped for client generation."""
    document = copy.deepcopy(document)
    _publish_stream_event_schema(document)
    return _rewrite_nullables(document)


__all__ = ["STREAM_EVENT_REF", "normalise_openapi"]
