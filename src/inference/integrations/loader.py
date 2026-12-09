"""Load and validate integration definitions.

One loader owns the whole catalog. It parses YAML, rejects unknown fields and
unknown adapters, checks the cross-field rules, and returns each definition with
its content hash. The catalog then applies one duplicate rule: an override with
the same kind, id and version replaces the shipped definition, and any other
collision is an error. The loader never writes to either directory.

The design is ``docs/design/declarative-integrations.md`` §3, §6 and §7.
"""

from __future__ import annotations

import difflib
import hashlib
import re
import types
from collections.abc import Mapping, Sequence
from dataclasses import dataclass
from pathlib import Path
from types import MappingProxyType
from typing import Any, Union, get_args, get_origin, get_type_hints
from urllib.parse import urlsplit

import yaml
from pydantic import BaseModel, ValidationError

from .definition import SCHEMA_VERSION, IntegrationDefinition

#: §2: file names are stable, so the loader reads this name and rejects others.
DEFINITION_FILE_NAME = "integration.yaml"

_PLACEHOLDER = re.compile(r"\{([A-Za-z_][A-Za-z0-9_]*)\}")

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


@dataclass(frozen=True)
class AdapterSpec:
    """What the loader must know about an adapter before it accepts a definition.

    An adapter is code, so it registers its own spec. The loader fails on any
    definition that names an adapter, a protocol or a quirk that is not here.
    """

    kind: str
    protocols: frozenset[str]
    quirks: frozenset[str] = frozenset()


@dataclass(frozen=True)
class LoadedIntegration:
    """One validated definition, the file it came from, and its content hash."""

    definition: IntegrationDefinition
    source: str
    digest: str


@dataclass(frozen=True)
class IntegrationCatalog:
    """The definitions the process runs, keyed by ``(kind, id)``."""

    entries: Mapping[tuple[str, str], LoadedIntegration]
    digest: str

    def get(self, kind: str, integration_id: str) -> LoadedIntegration | None:
        return self.entries.get((kind, integration_id))

    def for_kind(self, kind: str) -> tuple[LoadedIntegration, ...]:
        return tuple(
            self.entries[key] for key in sorted(self.entries) if key[0] == kind
        )

    def __len__(self) -> int:
        return len(self.entries)


def load_text(
    text: str, *, source: str, adapters: Mapping[str, AdapterSpec]
) -> LoadedIntegration:
    """Parse and validate one definition from text."""
    document = _parse(text, source)
    _check_schema_version(document, source)

    problem = _unknown_field(document, IntegrationDefinition, "")
    if problem is not None:
        field, message = problem
        raise IntegrationLoadError(source, field, message)

    try:
        definition = IntegrationDefinition.model_validate(document)
    except ValidationError as exc:
        raise _validation_error(exc, source) from exc

    _check_rules(definition, source=source, adapters=adapters)
    return LoadedIntegration(
        definition=definition,
        source=source,
        digest=hashlib.sha256(text.encode("utf-8")).hexdigest(),
    )


def load_file(path: Path, *, adapters: Mapping[str, AdapterSpec]) -> LoadedIntegration:
    """Parse and validate one defined file. The content hash covers its bytes."""
    try:
        text = path.read_bytes().decode("utf-8")
    except UnicodeDecodeError as exc:
        raise IntegrationLoadError(
            str(path), "", f"the file is not valid UTF-8: {exc}"
        ) from exc
    return load_text(text, source=str(path), adapters=adapters)


def load_directory(
    directory: Path, *, adapters: Mapping[str, AdapterSpec]
) -> tuple[LoadedIntegration, ...]:
    """Load every ``integration.yaml`` below ``directory``, in path order.

    A missing directory is not an error: an installation may ship no overrides.
    """
    if not directory.is_dir():
        return ()
    loaded: list[LoadedIntegration] = []
    for path in sorted({*directory.rglob("*.yaml"), *directory.rglob("*.yml")}):
        if path.name != DEFINITION_FILE_NAME:
            raise IntegrationLoadError(
                str(path),
                "",
                (
                    f"a definition must be named '{DEFINITION_FILE_NAME}', "
                    f"not '{path.name}'"
                ),
            )
        loaded.append(load_file(path, adapters=adapters))
    return tuple(loaded)


def load_catalog(
    shipped: Path,
    overrides: Path | None = None,
    *,
    adapters: Mapping[str, AdapterSpec],
) -> IntegrationCatalog:
    """Build the catalog from the shipped directory, then the override directory."""
    entries: dict[tuple[str, str], LoadedIntegration] = {}
    for loaded in load_directory(shipped, adapters=adapters):
        key = _key(loaded.definition)
        if key in entries:
            raise IntegrationLoadError(
                loaded.source,
                "id",
                (
                    f"a shipped definition for {key[0]} '{key[1]}' already exists; "
                    "shipped definitions must be unique"
                ),
            )
        entries[key] = loaded

    if overrides is not None:
        replaced: set[tuple[str, str]] = set()
        for loaded in load_directory(overrides, adapters=adapters):
            key = _key(loaded.definition)
            if key in replaced:
                raise IntegrationLoadError(
                    loaded.source,
                    "id",
                    (
                        f"a second definition for {key[0]} '{key[1]}' exists in the "
                        "override directory; remove one"
                    ),
                )
            existing = entries.get(key)
            if (
                existing is not None
                and existing.definition.version != loaded.definition.version
            ):
                raise IntegrationLoadError(
                    loaded.source,
                    "version",
                    (
                        f"version '{loaded.definition.version}' conflicts with "
                        f"'{existing.definition.version}' in {existing.source}; "
                        "remove one"
                    ),
                )
            entries[key] = loaded
            replaced.add(key)

    return IntegrationCatalog(
        entries=MappingProxyType(dict(entries)),
        digest=_catalog_digest(entries),
    )


# -- parsing ---------------------------------------------------------------


class _UniqueKeyLoader(yaml.SafeLoader):
    """A SafeLoader that rejects a mapping which declares a key twice.

    PyYAML keeps the last value silently, which hides an authoring error.
    """


def _construct_unique_mapping(
    loader: _UniqueKeyLoader, node: yaml.MappingNode, deep: bool = False
) -> dict[Any, Any]:
    mapping: dict[Any, Any] = {}
    for key_node, value_node in node.value:
        if key_node.tag == "tag:yaml.org,2002:merge":
            raise yaml.constructor.ConstructorError(
                "while constructing a mapping",
                node.start_mark,
                "merge keys ('<<') are not supported; write the fields in full",
                key_node.start_mark,
            )
        key = loader.construct_object(key_node, deep=deep)
        try:
            duplicate = key in mapping
        except TypeError as exc:
            raise yaml.constructor.ConstructorError(
                "while constructing a mapping",
                node.start_mark,
                f"found an unhashable key {key!r}",
                key_node.start_mark,
            ) from exc
        if duplicate:
            raise yaml.constructor.ConstructorError(
                "while constructing a mapping",
                node.start_mark,
                f"found a duplicate key '{key}'",
                key_node.start_mark,
            )
        mapping[key] = loader.construct_object(value_node, deep=deep)
    return mapping


_UniqueKeyLoader.add_constructor(
    yaml.resolver.BaseResolver.DEFAULT_MAPPING_TAG, _construct_unique_mapping
)


def _parse(text: str, source: str) -> dict[str, Any]:
    try:
        document = yaml.load(text, Loader=_UniqueKeyLoader)
    except yaml.YAMLError as exc:
        raise IntegrationLoadError(source, "", f"invalid YAML: {exc}") from exc
    if not isinstance(document, dict):
        raise IntegrationLoadError(source, "", "a definition must be a YAML mapping")
    return document


def _check_schema_version(document: Mapping[str, Any], source: str) -> None:
    if "schemaVersion" not in document:
        return  # pydantic names the missing field
    declared = document["schemaVersion"]
    if isinstance(declared, int) and not isinstance(declared, bool):
        if declared > SCHEMA_VERSION:
            raise IntegrationLoadError(
                source,
                "schemaVersion",
                (
                    f"version {declared} needs a newer build; this build reads "
                    f"version {SCHEMA_VERSION}"
                ),
            )
        if declared == SCHEMA_VERSION:
            return
    raise IntegrationLoadError(
        source, "schemaVersion", f"must be the integer {SCHEMA_VERSION}"
    )


def _validation_error(exc: ValidationError, source: str) -> IntegrationLoadError:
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


def _unknown_field(value: Any, annotation: Any, path: str) -> tuple[str, str] | None:
    """Find the first key the schema does not declare, with a close-match hint."""
    model = _model_of(annotation)
    if model is not None:
        if not isinstance(value, dict):
            return None  # the type error is pydantic's to report
        for key, item in value.items():
            if key not in model.model_fields:
                return _join(path, key), _unknown_message(key, model)
            problem = _unknown_field(item, _hints(model)[key], _join(path, key))
            if problem is not None:
                return problem
        return None

    item_annotation = _sequence_item(annotation)
    if item_annotation is not None and isinstance(value, (list, tuple)):
        for index, item in enumerate(value):
            problem = _unknown_field(item, item_annotation, f"{path}[{index}]")
            if problem is not None:
                return problem
    return None


def _unknown_message(key: str, model: type[BaseModel]) -> str:
    candidates = difflib.get_close_matches(key, list(model.model_fields), n=1)
    if candidates:
        return f"unknown field (did you mean '{candidates[0]}'?)"
    return "unknown field"


def _join(path: str, key: str) -> str:
    return f"{path}.{key}" if path else key


# -- cross-field rules -----------------------------------------------------


def _check_rules(
    definition: IntegrationDefinition,
    *,
    source: str,
    adapters: Mapping[str, AdapterSpec],
) -> None:
    _check_adapter(definition, source=source, adapters=adapters)
    _check_auth(definition, source)
    _check_fields(definition, source)
    _check_capabilities(definition, source)
    _check_endpoint(definition, source)


def _check_adapter(
    definition: IntegrationDefinition,
    *,
    source: str,
    adapters: Mapping[str, AdapterSpec],
) -> None:
    spec = adapters.get(definition.adapter)
    if spec is None:
        registered = ", ".join(sorted(adapters)) or "none"
        raise IntegrationLoadError(
            source,
            "adapter",
            f"unknown adapter '{definition.adapter}'; registered: {registered}",
        )
    if spec.kind != definition.kind:
        raise IntegrationLoadError(
            source,
            "kind",
            (
                f"adapter '{definition.adapter}' handles kind '{spec.kind}', "
                f"not '{definition.kind}'"
            ),
        )
    if definition.protocol not in spec.protocols:
        supported = ", ".join(sorted(spec.protocols))
        raise IntegrationLoadError(
            source,
            "protocol",
            (
                f"adapter '{definition.adapter}' does not support protocol "
                f"'{definition.protocol}'; it supports: {supported}"
            ),
        )
    for index, quirk in enumerate(definition.quirks):
        if quirk not in spec.quirks:
            registered = ", ".join(sorted(spec.quirks)) or "none"
            raise IntegrationLoadError(
                source,
                f"quirks[{index}]",
                f"unknown quirk '{quirk}'; registered: {registered}",
            )


def _check_auth(definition: IntegrationDefinition, source: str) -> None:
    for index, field in enumerate(definition.auth.fields):
        if field.secret and field.default is not None:
            raise IntegrationLoadError(
                source,
                f"auth.fields[{index}].default",
                (
                    "a secret field must not carry a default; the value belongs "
                    "in the secret store"
                ),
            )


def _check_fields(definition: IntegrationDefinition, source: str) -> None:
    seen: dict[str, str] = {}
    for section, names in (
        ("auth.fields", [field.name for field in definition.auth.fields]),
        ("config", [field.name for field in definition.config]),
    ):
        for index, name in enumerate(names):
            if name in seen:
                raise IntegrationLoadError(
                    source,
                    f"{section}[{index}].name",
                    f"field '{name}' is already declared in {seen[name]}",
                )
            seen[name] = f"{section}[{index}]"


def _check_capabilities(definition: IntegrationDefinition, source: str) -> None:
    declared = _declared_names(definition)

    seen: set[str] = set()
    for index, capability in enumerate(definition.capabilities):
        if capability.id in seen:
            raise IntegrationLoadError(
                source,
                f"capabilities[{index}].id",
                f"duplicate capability '{capability.id}'",
            )
        seen.add(capability.id)

        if (capability.method is None) != (capability.path is None):
            raise IntegrationLoadError(
                source,
                f"capabilities[{index}].method",
                "method and path must appear together",
            )
        if capability.path is not None:
            _check_placeholders(
                capability.path, f"capabilities[{index}].path", declared, source
            )


def _check_endpoint(definition: IntegrationDefinition, source: str) -> None:
    endpoint = definition.endpoint.default
    if endpoint != endpoint.strip():
        raise IntegrationLoadError(
            source, "endpoint.default", "the endpoint must not start or end with whitespace"
        )
    parsed = urlsplit(endpoint)
    if not definition.endpoint.local and parsed.scheme.lower() != "https":
        raise IntegrationLoadError(
            source,
            "endpoint.default",
            "an endpoint must use https; set endpoint.local: true for a local address",
        )
    if parsed.username is not None or parsed.password is not None:
        raise IntegrationLoadError(
            source,
            "endpoint.default",
            "the endpoint must not carry credentials; declare them under auth.fields",
        )
    if not parsed.hostname:
        raise IntegrationLoadError(
            source, "endpoint.default", "the endpoint must be an absolute URL with a host"
        )
    _check_placeholders(endpoint, "endpoint.default", _declared_names(definition), source)


def _check_placeholders(
    value: str, field: str, declared: set[str], source: str
) -> None:
    for match in _PLACEHOLDER.finditer(value):
        name = match.group(1)
        if name not in declared:
            raise IntegrationLoadError(
                source,
                field,
                (
                    f"undeclared field '{name}' in '{{{name}}}'; declare it under "
                    "auth.fields or config"
                ),
            )
    remainder = _PLACEHOLDER.sub("", value)
    if "{" in remainder or "}" in remainder:
        raise IntegrationLoadError(
            source,
            field,
            "every brace must form a '{name}' placeholder",
        )


def _declared_names(definition: IntegrationDefinition) -> set[str]:
    """Every name a ``{placeholder}`` may use."""
    names = {field.name for field in definition.auth.fields}
    names.update(field.name for field in definition.config)
    return names


# -- catalog ---------------------------------------------------------------


def _key(definition: IntegrationDefinition) -> tuple[str, str]:
    return definition.kind, definition.id


def _catalog_digest(entries: Mapping[tuple[str, str], LoadedIntegration]) -> str:
    lines = [
        f"{key[0]}/{key[1]}@{entry.definition.version} {entry.digest}"
        for key, entry in sorted(entries.items())
    ]
    return hashlib.sha256("\n".join(lines).encode("utf-8")).hexdigest()
