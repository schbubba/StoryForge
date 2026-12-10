"""The ``${...}`` reference syntax in a definition.

A definition may point at a deployment value instead of holding it:

    endpoint:
      default: https://${REGION}.example.test/v1
    config:
      - {name: timeout, default: "${settings.colibri.request_timeout_seconds}"}

Two forms exist and no third:

- ``${NAME}`` reads the environment variable ``NAME``.
- ``${settings.dotted.path}`` reads one scalar runtime setting.

A reference is a value, never code: there is no default, no arithmetic and no
nesting. Parsing is separate from resolution so the loader can reject a broken
reference without any settings, and the resolver can report a missing value
against the same parsed form.
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from typing import Literal

#: One span, whichever form it is. An empty span is a syntax error, not a match.
_REFERENCE = re.compile(r"\$\{([^{}]*)\}")

#: An environment variable name. Anything else is a setting path or a mistake.
_ENV_NAME = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")

#: A setting path starts with the namespace and has at least one segment.
_SETTING_PATH = re.compile(r"^settings(?:\.[A-Za-z_][A-Za-z0-9_]*)+$")


class ReferenceSyntaxError(ValueError):
    """A ``${...}`` span is not one of the two supported forms."""


@dataclass(frozen=True)
class Reference:
    """One parsed reference: the text as written, and where its value lives."""

    text: str
    kind: Literal["environment", "setting"]
    name: str


def find(text: str) -> tuple[Reference, ...]:
    """Return every reference in ``text``, in order.

    Raises :class:`ReferenceSyntaxError` for an unclosed ``${``, an empty span,
    an invalid environment name or a setting path that is not dotted
    identifiers. A ``$`` that does not start a reference is literal text.
    """
    references: list[Reference] = []
    index = 0
    while True:
        start = text.find("${", index)
        if start < 0:
            break
        end = text.find("}", start)
        if end < 0:
            raise ReferenceSyntaxError(
                "an unclosed '${' reference; write '${NAME}' or "
                "'${settings.path}'"
            )
        span = text[start : end + 1]
        references.append(_parse_span(span, text[start + 2 : end]))
        index = end + 1
    return tuple(references)


def strip(text: str) -> str:
    """Remove every reference from ``text``, keeping the braces of ``{name}``.

    The loader checks request placeholders on the same values, so it must not
    read a reference's inner braces as one.
    """
    return _REFERENCE.sub("", text)


def contains(text: str) -> bool:
    """True when ``text`` holds at least one ``${...}`` span.

    This is a cheap test for a span, not a syntax check: ``${1BAD}`` matches it
    and :func:`find` then rejects it. Use it where a span only changes which
    other rule applies.
    """
    return bool(_REFERENCE.search(text))


def _parse_span(text: str, inner: str) -> Reference:
    if not inner:
        raise ReferenceSyntaxError("an empty '${}' reference")
    if _ENV_NAME.match(inner):
        return Reference(text=text, kind="environment", name=inner)
    if _SETTING_PATH.match(inner):
        return Reference(text=text, kind="setting", name=inner)
    if inner.startswith("settings."):
        raise ReferenceSyntaxError(
            f"'{text}' is not a setting path; use dotted identifiers, e.g. "
            "'${settings.colibri.request_timeout_seconds}'"
        )
    raise ReferenceSyntaxError(
        f"'{text}' is not a reference; use '${{NAME}}' for an environment "
        "variable or '${settings.path}' for a runtime setting"
    )


__all__ = [
    "Reference",
    "ReferenceSyntaxError",
    "contains",
    "find",
    "strip",
]
