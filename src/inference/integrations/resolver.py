"""Resolve ``${...}`` references into one effective configuration.

The definition stays read-only. Resolution returns a separate
:class:`ResolvedIntegration`; the frozen pydantic model it came from is never
mutated, so the same definition resolves to different values on two machines
without either one being written back.

Sources, in the order a value is looked up for one declared field:

1. the field's declared ``default``, which may itself be a reference;
2. an environment variable, for ``${NAME}``, when ``NAME`` holds a credential;
3. the runtime settings the service started with, for ``${settings.path}``.

There is no fallback chain inside a field: a declared reference must resolve,
or startup fails naming the definition, the field and the reference. A value
that is not available is an error, not an empty string, because a silently
empty endpoint or timeout is worse than a refusal to start.

Secrets are out of reach on purpose. A definition may not carry a secret
default (the loader refuses one), and a reference may not name a secret
setting, so no resolved value is ever a secret.
"""

from __future__ import annotations

import os
from collections.abc import Mapping
from dataclasses import dataclass
from dataclasses import field as dataclass_field
from types import MappingProxyType, UnionType
from typing import Union, get_args, get_origin
from urllib.parse import urlsplit

from pydantic import BaseModel, SecretStr

from ..configuration.settings import (
    ServiceSettings,
    is_credential_variable,
    is_loopback_host,
)
from ..contracts.exceptions import ConfigurationError
from ..storage.config import SECRET_PATHS
from .definition import IntegrationDefinition
from .loader import LoadedIntegration
from .references import Reference, ReferenceSyntaxError, find

#: A resolved scalar. An environment value is text; a setting keeps its type.
Scalar = str | int | float | bool

#: A resolved value: a scalar, or the literal list a config field declares.
Value = Scalar | tuple[str, ...]


@dataclass(frozen=True)
class ResolvedValue:
    """One resolved field value, and the reference it came from, if any.

    ``value`` is kept out of the repr: a definition can name its field whatever
    it likes, and the safe rule is that no resolved value is printable, not that
    a blocklist guessed every spelling of a secret.
    """

    value: Value = dataclass_field(repr=False)
    reference: Reference | None = None

    @property
    def from_reference(self) -> bool:
        return self.reference is not None


@dataclass(frozen=True)
class ResolvedIntegration:
    """One definition plus the values it holds on this machine."""

    definition: IntegrationDefinition
    source: str
    endpoint: str | None
    values: Mapping[str, ResolvedValue]

    def reference_values(self) -> dict[str, Scalar]:
        """Only the values a reference supplied.

        A literal default is the definition's own opinion; it must not override
        a setting the operator already chose. These are the values a consumer
        may apply over its own configuration.
        """
        return {
            name: resolved.value
            for name, resolved in self.values.items()
            if resolved.from_reference
        }


def resolve_integration(
    loaded: LoadedIntegration,
    *,
    settings: ServiceSettings,
    environ: Mapping[str, str] | None = None,
) -> ResolvedIntegration:
    """Resolve every reference in one definition.

    Raises :class:`ConfigurationError` when a declared reference has no value,
    and never repeats a resolved value in the error.
    """
    source = os.environ if environ is None else environ
    definition = loaded.definition
    context = _Context(definition=definition, settings=settings, environ=source)

    endpoint = None
    if definition.endpoint is not None:
        endpoint = context.text(
            definition.endpoint.default, field="endpoint.default"
        )
        _check_endpoint(
            endpoint,
            local=definition.endpoint.local,
            definition_id=definition.id,
        )

    values: dict[str, ResolvedValue] = {}
    for index, field in enumerate(definition.config):
        resolved = context.value(field.default, field=f"config[{index}].default")
        if resolved is not None:
            values[field.name] = resolved
    for index, field in enumerate(definition.auth.fields):
        if field.secret:
            # The loader already refuses a secret default; skipping here keeps
            # a resolved value from ever holding one.
            continue
        resolved = context.value(field.default, field=f"auth.fields[{index}].default")
        if resolved is not None:
            values[field.name] = resolved

    return ResolvedIntegration(
        definition=definition,
        source=loaded.source,
        endpoint=endpoint,
        values=MappingProxyType(values),
    )


class _Context:
    """One resolution pass: where values come from and how an error reads."""

    def __init__(
        self,
        *,
        definition: IntegrationDefinition,
        settings: ServiceSettings,
        environ: Mapping[str, str],
    ) -> None:
        self.definition = definition
        self.settings = settings
        self.environ = environ

    def value(
        self, declared: Scalar | list[str] | None, *, field: str
    ) -> ResolvedValue | None:
        """Resolve a declared default, which may be a literal or a reference."""
        if declared is None:
            return None
        if isinstance(declared, list):
            return ResolvedValue(value=tuple(declared))
        if not isinstance(declared, str):
            return ResolvedValue(value=declared)
        references = self._references(declared, field=field)
        if not references:
            return ResolvedValue(value=declared)
        values: list[Scalar] = []
        pieces: list[str] = []
        cursor = 0
        for reference in references:
            start = declared.index(reference.text, cursor)
            pieces.append(declared[cursor:start])
            resolved = self._one(reference, field=field)
            values.append(resolved)
            pieces.append(str(resolved))
            cursor = start + len(reference.text)
        pieces.append(declared[cursor:])
        if len(references) == 1 and declared == references[0].text:
            # A whole value keeps its source type; an embedded one is text.
            return ResolvedValue(value=values[0], reference=references[0])
        return ResolvedValue(value="".join(pieces), reference=references[0])

    def text(self, declared: str, *, field: str) -> str:
        """Resolve a field that must stay text, such as an endpoint."""
        resolved = self.value(declared, field=field)
        return "" if resolved is None else str(resolved.value)

    def _references(self, declared: str, *, field: str) -> tuple[Reference, ...]:
        try:
            return find(declared)
        except ReferenceSyntaxError as exc:
            raise ConfigurationError(
                f"Integration '{self.definition.id}' has a bad reference in {field}",
                details={
                    "definition": self.definition.id,
                    "field": field,
                    "reference": _span(declared),
                },
                cause=exc,
            ) from exc

    def _one(self, reference: Reference, *, field: str) -> Scalar:
        if reference.kind == "environment":
            if not is_credential_variable(reference.name):
                raise ConfigurationError(
                    (
                        f"Integration '{self.definition.id}' reads environment "
                        f"variable '{reference.name}' in {field}; only an API key "
                        "or token can come from the environment"
                    ),
                    details={
                        "definition": self.definition.id,
                        "field": field,
                        "reference": reference.text,
                    },
                )
            value = self.environ.get(reference.name)
            if value is None or value == "":
                raise self._missing(
                    reference,
                    field=field,
                    what=f"environment variable '{reference.name}' is not set",
                )
            return value
        return self._setting(reference, field=field)

    def _setting(self, reference: Reference, *, field: str) -> Scalar:
        path = reference.name[len("settings.") :]
        segments = path.split(".")
        current: object = self.settings
        for index, segment in enumerate(segments):
            declared = _field_annotation(current, segment)
            walked = tuple(segments[: index + 1])
            if declared is None:
                raise self._missing(
                    reference,
                    field=field,
                    what=f"setting '{path}' does not exist",
                )
            if _is_secret(declared) or walked in _SECRET_PATHS:
                raise self._missing(
                    reference,
                    field=field,
                    what=(
                        f"setting '{path}' is a secret; a reference may not read "
                        "a secret, supply it through the environment instead"
                    ),
                )
            current = getattr(current, segment)
        if current is None:
            raise self._missing(
                reference, field=field, what=f"setting '{path}' is not set"
            )
        if isinstance(current, (str, int, float, bool)):
            return current
        raise self._missing(
            reference,
            field=field,
            what=f"setting '{path}' is not a single value",
        )

    def _missing(self, reference: Reference, *, field: str, what: str) -> ConfigurationError:
        return ConfigurationError(
            (
                f"Integration '{self.definition.id}' cannot resolve "
                f"'{reference.text}' in {field}: {what}"
            ),
            details={
                "definition": self.definition.id,
                "field": field,
                "reference": reference.text,
            },
        )


#: Every path the runtime-configuration store already treats as a secret.
_SECRET_PATHS = frozenset(SECRET_PATHS)


def _field_annotation(model: object, name: str) -> object | None:
    """The declared type of one model field, or None when there is no field."""
    if not isinstance(model, BaseModel) or name not in type(model).model_fields:
        return None
    return type(model).model_fields[name].annotation


def _is_secret(annotation: object) -> bool:
    """True for a ``SecretStr`` field, however it is declared."""
    if get_origin(annotation) in (Union, UnionType):
        return any(_is_secret(argument) for argument in get_args(annotation))
    return annotation is SecretStr


def _span(text: str) -> str:
    """The offending reference text, bounded so an error stays readable."""
    start = text.find("${")
    return text[start : start + 80] if start >= 0 else text[:80]


def _check_endpoint(endpoint: str, *, local: bool, definition_id: str) -> None:
    """Refuse a resolved endpoint that is not a usable address.

    The loader already checks the declared text, but a reference can turn a good
    template into a bad address at startup, and that must fail here.
    """
    parsed = urlsplit(endpoint)
    problem: str | None = None
    if parsed.scheme not in ("http", "https"):
        problem = "the resolved endpoint must start with http:// or https://"
    elif any(character.isspace() for character in endpoint):
        problem = "the resolved endpoint must not contain whitespace"
    elif not parsed.hostname:
        problem = "the resolved endpoint must be an absolute URL with a host"
    elif parsed.username is not None or parsed.password is not None:
        problem = "the resolved endpoint must not carry credentials"
    elif local and not is_loopback_host(parsed.hostname):
        problem = (
            "the resolved endpoint must use a loopback host when "
            "endpoint.local is true"
        )
    elif parsed.scheme == "http" and not local:
        problem = (
            "the resolved endpoint must use https unless endpoint.local is true"
        )
    else:
        try:
            port = parsed.port
        except ValueError:
            # A non-numeric or out-of-range port raises here.
            problem = "the resolved endpoint must have a numeric port in 1-65535"
        else:
            if port is not None and not 1 <= port <= 65535:
                problem = "the resolved endpoint must have a numeric port in 1-65535"
    if problem is not None:
        raise ConfigurationError(
            f"Integration '{definition_id}' has an unusable resolved endpoint"
            f": {problem}",
            details={"definition": definition_id, "field": "endpoint.default"},
        )


__all__ = [
    "ResolvedIntegration",
    "ResolvedValue",
    "resolve_integration",
]
