"""One tolerant parser for a JSON object in model text.

A model may return a bare object, a fenced object, or an object after light
prose. This module owns that policy so the provider adapter and the workflow
runtime cannot drift. It never accepts an array or a partial object.
"""

from __future__ import annotations

import json
from typing import Any


class JsonObjectParseError(ValueError):
    """The text does not contain one complete JSON object."""


def parse_json_object(text: str) -> dict[str, Any]:
    """Return the JSON object in ``text`` or raise :class:`JsonObjectParseError`."""
    stripped = text.strip()
    if not stripped:
        raise JsonObjectParseError("The text is empty.")

    fenced = _fence_body(stripped)
    if fenced is not None and fenced.startswith("["):
        raise JsonObjectParseError("The text contains a JSON array, not an object.")
    candidates = [stripped]
    if fenced:
        candidates.append(fenced)
    start = stripped.find("{")
    end = stripped.rfind("}")
    if start != -1 and end > start:
        if _inside_array(stripped[:start]) or _has_json_array(stripped[:start]):
            raise JsonObjectParseError("The text contains a JSON array, not an object.")
        candidates.append(stripped[start : end + 1])

    for candidate in candidates:
        if not candidate:
            continue
        try:
            parsed = json.loads(candidate)
        except json.JSONDecodeError:
            continue
        if isinstance(parsed, dict):
            return parsed

    raise JsonObjectParseError("The text does not contain one complete JSON object.")


def _inside_array(prefix: str) -> bool:
    """Whether an unclosed `[` before the object marks it as an array item."""
    depth = 0
    for character in prefix:
        if character == "[":
            depth += 1
        elif character == "]" and depth:
            depth -= 1
    return depth > 0


def _has_json_array(prefix: str) -> bool:
    """Whether a complete JSON array appears before the object."""
    start = prefix.find("[")
    while start != -1:
        end = prefix.find("]", start + 1)
        if end == -1:
            return False
        try:
            parsed = json.loads(prefix[start : end + 1])
        except json.JSONDecodeError:
            start = prefix.find("[", start + 1)
            continue
        if isinstance(parsed, list):
            return True
        start = prefix.find("[", end + 1)
    return False


def _fence_body(text: str) -> str | None:
    """Return the content of a leading code fence, without its closing fence."""
    if not text.startswith("```"):
        return None
    newline = text.find("\n")
    if newline == -1:
        return None
    body = text[newline + 1 :]
    if body.rstrip().endswith("```"):
        body = body.rstrip()[:-3]
    return body.strip()


__all__ = ["JsonObjectParseError", "parse_json_object"]
