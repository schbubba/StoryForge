"""Error text and the unknown-field walk for integration definitions.

The loader decides what is valid. This module owns how a rejection reads: the
error type both modules raise, the message for each pydantic failure, and the
walk that finds a key the schema does not declare. Keeping them here leaves the
cross-field rules and the catalog in ``loader.py``.
"""

from __future__ import annotations

import difflib
import types
from collections.abc import Mapping, Sequence
from typing import Any, Union, get_args, get_origin, get_type_hints

from pydantic import BaseModel, ValidationError

#: Pydantic tags the branch it failed on at the end of a union error location.
_UNION_TAGS = frozenset({"str", "int", "float", "bool", "list", "dict", "none", "tuple"})


class IntegrationLoadError(ValueError):
    """A definition broke a named rule.

    The message names the file, the field and the rule, because that is the only
    thing an operator sees when a definition is wrong.
    """

    def __init__(self, source: str, field: str, message: str) -> None:
        self.source = source
        self.field = field
        self.message = message
        location = f"{source}: {field}" if field else source
        super().__init__(f"{location}: {message}")


# -- pydantic failures -----------------------------------------------------


def validation_error(exc: ValidationError, source: str) -> IntegrationLoadError:
    """Turn the first pydantic failure into an error that names the field."""
    error = exc.errors()[0]
    return IntegrationLoadError(
        source, _format_location(error["loc"]), _describe_error(error)
    )


def _format_location(location: Sequence[Any]) -> str:
    parts = list(location)
    if len(parts) > 1 and isinstance(parts[-1], str) and parts[-1] in _UNION_TAGS:
        parts.pop()
    rendered = ""
    for part in parts:
        if isinstance(part, int):
            rendered += f"[{part}]"
        else:
            rendered += f".{part}" if rendered else str(part)
    return rendered


def _describe_error(error: Mapping[str, Any]) -> str:
    kind = error["type"]
    context = error.get("ctx") or {}
    if kind == "missing":
        return "required field is missing"
    if kind == "extra_forbidden":
        return "unknown field"
    if kind in {"tuple_type", "list_type"}:
        return "must be a list"
    if kind in {"model_type", "dict_type"}:
        return "must be a mapping"
    if kind == "literal_error":
        return f"must be one of {context.get('expected', '')}"
    if kind == "string_pattern_mismatch":
        return f"must match {context.get('pattern', '')}"
    if kind == "greater_than":
        return f"must be greater than {context.get('gt', '')}"
    return str(error["msg"]).lower()


# -- unknown fields --------------------------------------------------------

_HINTS: dict[type[BaseModel], dict[str, Any]] = {}


def find_unknown_field(
    value: Any, annotation: Any, path: str
) -> tuple[str, str] | None:
    """Find the first key the schema does not declare, with a close-match hint."""
    model = _model_of(annotation)
    if model is not None:
        if not isinstance(value, dict):
            return None  # the type error is pydantic's to report
        for key, item in value.items():
            if key not in model.model_fields:
                return _join(path, key), _unknown_message(key, model)
            problem = find_unknown_field(item, _hints(model)[key], _join(path, key))
            if problem is not None:
                return problem
        return None

    item_annotation = _sequence_item(annotation)
    if item_annotation is not None and isinstance(value, (list, tuple)):
        for index, item in enumerate(value):
            problem = find_unknown_field(item, item_annotation, f"{path}[{index}]")
            if problem is not None:
                return problem
    return None


def _hints(model: type[BaseModel]) -> dict[str, Any]:
    cached = _HINTS.get(model)
    if cached is None:
        cached = get_type_hints(model)
        _HINTS[model] = cached
    return cached


def _model_of(annotation: Any) -> type[BaseModel] | None:
    if isinstance(annotation, type) and issubclass(annotation, BaseModel):
        return annotation
    # Only a union hides a model behind its annotation; a tuple does not, or the
    # walk would treat the list of capabilities as one capability.
    if get_origin(annotation) in (types.UnionType, Union):
        for argument in get_args(annotation):
            if isinstance(argument, type) and issubclass(argument, BaseModel):
                return argument
    return None


def _sequence_item(annotation: Any) -> Any | None:
    if get_origin(annotation) in (tuple, list):
        arguments = get_args(annotation)
        return arguments[0] if arguments else None
    return None


def _unknown_message(key: str, model: type[BaseModel]) -> str:
    candidates = difflib.get_close_matches(key, list(model.model_fields), n=1)
    if candidates:
        return f"unknown field (did you mean '{candidates[0]}'?)"
    return "unknown field"


def _join(path: str, key: str) -> str:
    return f"{path}.{key}" if path else key
