"""Load and validate integration definitions.

One loader owns the whole catalog. It parses YAML, rejects unknown fields and
unknown adapters, checks the cross-field rules, and returns each definition with
its content hash. The catalog then applies one duplicate rule: an override with
the same kind, id and version replaces the shipped definition, and any other
collision is an error. The loader never writes to either directory.

Error text and the unknown-field walk live in ``validation.py``; this module
holds the parsing, the rules and the catalog.

The design is ``docs/design/declarative-integrations.md`` §3, §6 and §7.
"""

from __future__ import annotations

import hashlib
import re
from collections.abc import Mapping
from dataclasses import dataclass, replace
from pathlib import Path
from types import MappingProxyType
from typing import Any, Literal
from urllib.parse import urlsplit

import yaml
from pydantic import BaseModel, ValidationError

from ..configuration.settings import is_credential_variable, is_loopback_host
from ..contracts.media import SUPPORTED_MEDIA_TYPES
from ..storage.config import SECRET_PATHS
from .definition import SCHEMA_VERSION, IntegrationDefinition
from .references import ReferenceSyntaxError, contains, find, strip
from .routes import ROUTE_METHODS
from .settings_groups import SETTINGS_GROUPS
from .validation import IntegrationLoadError, find_unknown_field, validation_error

#: §2: file names are stable, so the loader reads this name and rejects others.
DEFINITION_FILE_NAME = "integration.yaml"

_PLACEHOLDER = re.compile(r"\{([A-Za-z_][A-Za-z0-9_]*)\}")

#: One segment of a result path: a key, with an optional index or wildcard.
_RESULT_SEGMENT = re.compile(r"[A-Za-z_][A-Za-z0-9_-]*(?:\[\d+\]|\[\*\])?")

#: The modality a result kind fits, when the kind is not opaque bytes.
_KIND_MODALITIES = {
    "image": frozenset({"image"}),
    "audio": frozenset({"speech", "music", "sound_effect"}),
    "video": frozenset({"video"}),
}

#: The media-type family a modality must produce, including opaque bytes.
_MODALITY_MEDIA_PREFIX = {
    "image": "image/",
    "video": "video/",
    "speech": "audio/",
    "music": "audio/",
    "sound_effect": "audio/",
}

#: Headers the transport owns; a definition may not overwrite one with a key.
_RESERVED_HEADERS = frozenset(
    {"host", "content-length", "authorization", "content-type", "accept"}
)



@dataclass(frozen=True)
class AdapterSpec:
    """What the loader must know about an adapter before it accepts a definition.

    An adapter is code, so it registers its own spec. The loader fails on any
    definition that names an adapter or a protocol that is not here.
    """

    kind: str
    protocols: frozenset[str]
    #: Capability ids the adapter needs a method and path for. A definition that
    #: omits one cannot start: the adapter would have no route to send.
    routes: frozenset[str] = frozenset()
    #: The settings model the adapter reads its own tuning from. A field the
    #: model already owns always has a value, so `required` on its name would
    #: never fail; the loader refuses the flag there.
    settings_group: type[BaseModel] | None = None


@dataclass(frozen=True)
class LoadedIntegration:
    """One validated definition, the file it came from, and its content hash."""

    definition: IntegrationDefinition
    source: str
    digest: str
    #: Which directory pass produced this entry. The loader knows, because it is
    #: where a later pass replaces an earlier one, so startup never has to infer
    #: it from file paths.
    origin: Literal["shipped", "override"] = "shipped"


@dataclass(frozen=True)
class IntegrationCatalog:
    """The definitions the process runs, keyed by ``(kind, id)``."""

    entries: Mapping[tuple[str, str], LoadedIntegration]
    digest: str

    def get(self, kind: str, integration_id: str) -> LoadedIntegration | None:
        return self.entries.get((kind, integration_id))

    def for_kind(self, kind: str) -> tuple[LoadedIntegration, ...]:
        return tuple(self.entries[key] for key in sorted(self.entries) if key[0] == kind)

    def __len__(self) -> int:
        return len(self.entries)


def load_text(
    text: str, *, source: str, adapters: Mapping[str, AdapterSpec]
) -> LoadedIntegration:
    """Parse and validate one definition from text."""
    document = _parse(text, source)
    _check_schema_version(document, source)

    problem = find_unknown_field(document, IntegrationDefinition, "")
    if problem is not None:
        field, message = problem
        raise IntegrationLoadError(source, field, message)

    try:
        definition = IntegrationDefinition.model_validate(document)
    except ValidationError as exc:
        raise validation_error(exc, source) from exc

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
            if loaded.definition.legacySettings is not None:
                raise IntegrationLoadError(
                    loaded.source,
                    "legacySettings",
                    (
                        f"integration '{loaded.definition.id}' names settings "
                        "group, and only a shipped definition may name one"
                    ),
                )
            entries[key] = replace(loaded, origin="override")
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


# -- cross-field rules -----------------------------------------------------


def _check_rules(
    definition: IntegrationDefinition,
    *,
    source: str,
    adapters: Mapping[str, AdapterSpec],
) -> None:
    _check_adapter(definition, source=source, adapters=adapters)
    _check_settings_group(definition, source)
    _check_auth(definition, source)
    _check_fields(definition, source)
    _check_public_config(definition, source)
    _check_required(definition, source=source, adapters=adapters)
    _check_secret_names(definition, source)
    _check_references(definition, source)
    _check_capabilities(definition, source)
    _check_routes(definition, source=source, adapters=adapters)
    _check_endpoint(definition, source)
    _check_media(definition, source)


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


def _check_settings_group(definition: IntegrationDefinition, source: str) -> None:
    """Refuse a group name this build cannot resolve, or one on a media file."""
    name = definition.legacySettings
    if name is None:
        return
    if definition.kind != "inference":
        raise IntegrationLoadError(
            source,
            "legacySettings",
            (
                f"integration '{definition.id}' is kind '{definition.kind}', and "
                "only an inference definition registers a provider"
            ),
        )
    if name in SETTINGS_GROUPS:
        return
    registered = ", ".join(sorted(SETTINGS_GROUPS)) or "none"
    raise IntegrationLoadError(
        source,
        "legacySettings",
        (
            f"integration '{definition.id}' names settings group '{name}', but no "
            f"such group exists; registered: {registered}"
        ),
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

    if definition.adapter != "rest":
        return
    schemes = set(definition.auth.schemes)
    if "oauth2" in schemes:
        raise IntegrationLoadError(
            source,
            "auth.schemes",
            (
                "the 'rest' adapter has no OAuth handshake; use bearer, "
                "api-key-header or none"
            ),
        )
    if "api-key-header" in schemes:
        if not definition.auth.header:
            raise IntegrationLoadError(
                source,
                "auth.header",
                "the 'api-key-header' scheme needs the header name",
            )
    elif definition.auth.header is not None:
        raise IntegrationLoadError(
            source,
            "auth.header",
            "'auth.header' applies to the 'api-key-header' scheme only",
        )
    if (
        definition.auth.header is not None
        and definition.auth.header.lower() in _RESERVED_HEADERS
    ):
        raise IntegrationLoadError(
            source,
            "auth.header",
            (
                f"'{definition.auth.header}' is a transport header; choose "
                "another name"
            ),
        )
    if schemes & {"bearer", "api-key-header"} and not any(
        field.name == "api_key" and field.secret for field in definition.auth.fields
    ):
        raise IntegrationLoadError(
            source,
            "auth.fields",
            (
                "a keyed 'rest' definition needs an 'api_key' field with "
                "secret: true; that is the name its environment value uses"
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


#: Names a definition always supplies. `name` fills `display_name`, and the
#: endpoint or the id's settings group fills `locality`, so a `required` flag
#: on either could never fail.
_ALWAYS_SUPPLIED = frozenset({"display_name", "locality"})

#: Names registration still checks even when an adapter's settings model owns
#: them. A definition whose named group holds no address can lack `base_url`,
#: and a remote endpoint can lack `api_key`, so both flags can fail. A group
#: that always supplies one makes its flag inert.
ENFORCEABLE_REQUIRED_FIELDS = frozenset({"base_url", "api_key"})


def _check_required(
    definition: IntegrationDefinition,
    *,
    source: str,
    adapters: Mapping[str, AdapterSpec],
) -> None:
    """Refuse `required` where nothing could enforce it.

    `required` means "needed to start", and registration checks it against the
    values a definition and its channels hold. The two names above always hold
    a value, so a flag on either would be a lie. A field the adapter's settings
    model owns always holds a value too, so a flag on one of those names is
    refused. `base_url` and `api_key` keep the flag because both can be missing:
    an id whose settings group holds no address is refused at startup with the
    variable to set, and a remote endpoint with no key stops the definition.

    A built-in media definition checks none of its required fields, so the flag
    is refused there. A ``rest`` definition may carry it: its engine leaves the
    catalog when a value is missing, and the unavailable row names the variable.
    """
    spec = adapters.get(definition.adapter)
    group_fields = (
        frozenset(spec.settings_group.model_fields)
        if spec is not None and spec.settings_group is not None
        else frozenset()
    )
    rest_supplied: set[str] = set()
    if definition.kind == "media" and definition.adapter == "rest":
        rest_supplied = _rest_supplied_values(definition)
    for section, fields in (
        ("auth.fields", definition.auth.fields),
        ("config", definition.config),
    ):
        for index, field in enumerate(fields):
            if not field.required:
                continue
            # A media field named `base_url` gets this reason, not the one below:
            # nothing at all checks it, so that is the fact to report.
            if definition.kind == "media" and definition.adapter != "rest":
                raise IntegrationLoadError(
                    source,
                    f"{section}[{index}].required",
                    (
                        "this media adapter checks no required value; only "
                        "'rest' enforces it, so set the flag to false"
                    ),
                )
            if field.name in _ALWAYS_SUPPLIED:
                raise IntegrationLoadError(
                    source,
                    f"{section}[{index}].required",
                    (
                        f"'{field.name}' always has a value from the definition "
                        "or its settings group, so 'required: true' cannot fail; "
                        "remove it"
                    ),
                )
            if (
                field.name in group_fields
                and field.name not in ENFORCEABLE_REQUIRED_FIELDS
            ):
                raise IntegrationLoadError(
                    source,
                    f"{section}[{index}].required",
                    (
                        f"'{field.name}' always has a value from adapter "
                        f"'{definition.adapter}' settings, so 'required: true' "
                        "cannot fail; remove it"
                    ),
                )
            if (
                rest_supplied
                and field.required
                and field.name != "api_key"
                and field.name not in rest_supplied
            ):
                raise IntegrationLoadError(
                    source,
                    f"{section}[{index}].required",
                    (
                        f"'{field.name}' is required, but no default supplies "
                        "it"
                    ),
                )


def _check_public_config(definition: IntegrationDefinition, source: str) -> None:
    """Every public-config field has a type or allowed values, and stays safe."""
    declared = {
        field.name for field in definition.auth.fields
    } | {field.name for field in definition.config}
    seen: set[str] = set()
    for index, field in enumerate(definition.publicConfig):
        location = f"publicConfig[{index}]"
        if field.name in seen:
            raise IntegrationLoadError(
                source,
                f"{location}.name",
                f"public-config field '{field.name}' is declared twice",
            )
        if field.name in declared:
            raise IntegrationLoadError(
                source,
                f"{location}.name",
                (
                    f"field '{field.name}' is already declared under auth.fields "
                    "or config; choose name-specific publicConfig fields"
                ),
            )
        seen.add(field.name)
        normalized = _normalize_key(field.name)
        if _is_sensitive_public_name(normalized):
            raise IntegrationLoadError(
                source,
                f"{location}.name",
                (
                    f"'{field.name}' looks like a secret; publicConfig cannot "
                    "allow a credential field"
                ),
            )
        if _is_endpoint_public_name(normalized):
            raise IntegrationLoadError(
                source,
                f"{location}.name",
                (
                    f"'{field.name}' looks like an endpoint; publicConfig "
                    "cannot allow an address field"
                ),
            )
        if field.type is None and field.allowed is None:
            raise IntegrationLoadError(
                source,
                location,
                "public-config field needs a type or at least one allowed value",
            )
        if field.allowed is None:
            continue
        if not field.allowed:
            raise IntegrationLoadError(
                source,
                f"{location}.allowed",
                "allowed values must not be empty; omit 'allowed' to allow any value of the type",
            )
        if field.type not in (None, "string"):
            raise IntegrationLoadError(
                source,
                f"{location}.allowed",
                (
                    "allowed values are strings; use 'type' alone for "
                    f"'{field.type}' fields"
                ),
            )
        seen_values: set[str] = set()
        for value in field.allowed:
            if not value:
                raise IntegrationLoadError(
                    source,
                    f"{location}.allowed",
                    "an allowed value must not be empty",
                )
            if value in seen_values:
                raise IntegrationLoadError(
                    source,
                    f"{location}.allowed",
                    f"allowed value {value!r} is repeated",
                )
            seen_values.add(value)


def _normalize_key(key: str) -> str:
    return key.replace("_", "").replace("-", "").lower()


def _is_sensitive_public_name(normalized: str) -> bool:
    return (
        "secret" in normalized
        or "token" in normalized
        or "password" in normalized
        or "passphrase" in normalized
        or "apikey" in normalized
        or "credential" in normalized
        or "authorization" in normalized
        or "privatekey" in normalized
        or normalized == "key"
    )


def _is_endpoint_public_name(normalized: str) -> bool:
    return "endpoint" in normalized or normalized in {
        "baseurl",
        "url",
        "host",
        "origin",
        "path",
        "uri",
    }


def _check_capabilities(definition: IntegrationDefinition, source: str) -> None:
    declared = _declared_names(definition)
    is_rest = definition.adapter == "rest"
    if is_rest:
        # The media contract has one operation, and `media.model` is the one
        # model fact a path may name.
        declared = declared | {"model"}
        if [capability.id for capability in definition.capabilities] != ["generate"]:
            raise IntegrationLoadError(
                source,
                "capabilities",
                (
                    "a 'rest' media definition declares one capability, "
                    "'generate'; the media contract has one operation"
                ),
            )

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
        if is_rest:
            _check_rest_capability(definition, index, source)
        elif capability.request is not None or capability.response is not None:
            raise IntegrationLoadError(
                source,
                f"capabilities[{index}].request",
                (
                    f"adapter '{definition.adapter}' does not read a request "
                    "builder or a response block"
                ),
            )
        if capability.path is not None:
            if capability.path.startswith("/"):
                raise IntegrationLoadError(
                    source,
                    f"capabilities[{index}].path",
                    "the path is relative to the endpoint; remove the leading '/'",
                )
            if "://" in capability.path or ".." in capability.path:
                raise IntegrationLoadError(
                    source,
                    f"capabilities[{index}].path",
                    (
                        "the path is relative to the endpoint; it must carry no "
                        "scheme and no '..'"
                    ),
                )
            _check_placeholders(
                capability.path,
                f"capabilities[{index}].path",
                declared,
                source,
                allow_references=False,
            )
            if is_rest:
                _check_rest_path_values(
                    definition,
                    capability.path,
                    f"capabilities[{index}].path",
                    source,
                )


def _check_rest_capability(
    definition: IntegrationDefinition, index: int, source: str
) -> None:
    capability = definition.capabilities[index]
    field = f"capabilities[{index}]"
    if capability.method is None or capability.path is None:
        raise IntegrationLoadError(
            source,
            f"{field}.path",
            "a 'rest' capability needs a method and a path",
        )
    if capability.request is None:
        raise IntegrationLoadError(
            source,
            f"{field}.request",
            "a 'rest' capability needs a request builder",
        )
    if capability.response is None:
        raise IntegrationLoadError(
            source,
            f"{field}.response",
            "a 'rest' capability needs a response block",
        )
    modality = definition.media.modality if definition.media is not None else None
    if (
        modality is not None
        and capability.request == "openai-image"
        and modality != "image"
    ):
        raise IntegrationLoadError(
            source,
            f"{field}.request",
            (
                "'openai-image' builds an image body; the modality is "
                f"'{modality}'"
            ),
        )
    if (
        modality is not None
        and capability.request == "openai-speech"
        and modality != "speech"
    ):
        raise IntegrationLoadError(
            source,
            f"{field}.request",
            (
                "'openai-speech' builds a speech body; the modality is "
                f"'{modality}'"
            ),
        )
    if modality == "speech" and capability.request == "prompt-json":
        raise IntegrationLoadError(
            source,
            f"{field}.request",
            (
                "a speech definition needs the 'openai-speech' builder, which "
                "sends text and a voice"
            ),
        )
    _check_response(definition, index, source)


def _rest_supplied_values(definition: IntegrationDefinition) -> set[str]:
    """Every name a ``rest`` engine holds a value for at startup."""
    supplied = {"model"}
    supplied.update(
        field.name for field in definition.config if field.default is not None
    )
    supplied.update(
        field.name
        for field in definition.auth.fields
        if not field.secret and field.default is not None
    )
    return supplied


def _check_rest_path_values(
    definition: IntegrationDefinition, path: str, field: str, source: str
) -> None:
    """Every ``rest`` path placeholder must have a value at startup."""
    supplied = _rest_supplied_values(definition)
    for name in _PLACEHOLDER.findall(path):
        if name not in supplied:
            raise IntegrationLoadError(
                source,
                field,
                (
                    f"placeholder '{{{name}}}' has no value; give the field a "
                    "default"
                ),
            )


def _check_response(
    definition: IntegrationDefinition, index: int, source: str
) -> None:
    response = definition.capabilities[index].response
    if response is None:  # the caller checked; this keeps the type honest
        return
    field = f"capabilities[{index}].response"
    if response.encoding == "bytes":
        if response.result is not None:
            raise IntegrationLoadError(
                source,
                f"{field}.result",
                "encoding 'bytes' reads the whole body; remove 'result'",
            )
    else:
        if not response.result:
            raise IntegrationLoadError(
                source,
                f"{field}.result",
                f"encoding '{response.encoding}' needs a result path",
            )
        _check_result_path(response.result, f"{field}.result", source)

    if (
        response.encoding == "url"
        and definition.endpoint is not None
        and definition.endpoint.local
    ):
        raise IntegrationLoadError(
            source,
            f"{field}.encoding",
            "a local endpoint cannot fetch a result URL; use base64 or bytes",
        )

    if response.media_type not in SUPPORTED_MEDIA_TYPES:
        supported = ", ".join(sorted(SUPPORTED_MEDIA_TYPES))
        raise IntegrationLoadError(
            source,
            f"{field}.media_type",
            f"unsupported media type '{response.media_type}'; supported: {supported}",
        )

    if definition.media is None:
        return
    modality = definition.media.modality
    prefix = _MODALITY_MEDIA_PREFIX[modality]
    if not response.media_type.startswith(prefix):
        raise IntegrationLoadError(
            source,
            f"{field}.media_type",
            (
                f"modality '{modality}' needs a '{prefix}...' media type, "
                f"not '{response.media_type}'"
            ),
        )
    if response.kind == "bytes":
        return
    allowed = _KIND_MODALITIES[response.kind]
    if modality not in allowed:
        raise IntegrationLoadError(
            source,
            f"{field}.kind",
            (
                f"'{response.kind}' results do not fit modality "
                f"'{modality}'; use {sorted(allowed)} or 'bytes'"
            ),
        )


def _check_result_path(path: str, field: str, source: str) -> None:
    """One dot path, with an optional ``[n]`` or ``[*]``, and no other grammar."""
    if path.startswith(".") or path.endswith(".") or ".." in path:
        raise IntegrationLoadError(
            source,
            field,
            "a result path is keys separated by '.', with no empty key",
        )
    wildcards = 0
    after_wildcard = False
    for part in path.split("."):
        if not _RESULT_SEGMENT.fullmatch(part):
            raise IntegrationLoadError(
                source,
                field,
                (
                    f"'{part}' is not a key with an optional [n] or [*]; "
                    "the path has no other grammar"
                ),
            )
        if part.endswith("[*]"):
            wildcards += 1
            after_wildcard = True
        elif after_wildcard and part.endswith("]"):
            raise IntegrationLoadError(
                source,
                field,
                "no index may follow [*] in a result path",
            )
    if wildcards > 1:
        raise IntegrationLoadError(
            source,
            field,
            "a result path holds at most one [*]",
        )


def _check_routes(
    definition: IntegrationDefinition,
    *,
    source: str,
    adapters: Mapping[str, AdapterSpec],
) -> None:
    """Every route the adapter sends must be declared, with its own method.

    This is the only place the rule is enforced. The adapter reads the paths
    from the definition, so a missing route or a wrong method would reach the
    wire as a request to the wrong place.
    """
    spec = adapters.get(definition.adapter)
    if spec is None or not spec.routes:
        return
    declared = {
        capability.id: (index, capability)
        for index, capability in enumerate(definition.capabilities)
        if capability.method is not None and capability.path is not None
    }
    missing = sorted(set(spec.routes) - set(declared))
    if missing:
        names = ", ".join(f"'{name}'" for name in missing)
        raise IntegrationLoadError(
            source,
            "capabilities",
            (
                f"adapter '{definition.adapter}' sends {names}; declare each one "
                "as a capability with a method and a path"
            ),
        )
    for name in sorted(set(spec.routes) & set(declared)):
        index, capability = declared[name]
        if capability.path is not None and "{" in capability.path:
            raise IntegrationLoadError(
                source,
                f"capabilities[{index}].path",
                (
                    f"'{name}' is a route the adapter sends as written; it "
                    "cannot carry a '{placeholder}'"
                ),
            )
        expected = ROUTE_METHODS.get(name)
        if expected is not None and capability.method != expected:
            raise IntegrationLoadError(
                source,
                f"capabilities[{index}].method",
                (
                    f"'{name}' is sent with {expected}, not "
                    f"{capability.method}"
                ),
            )


def _check_media(definition: IntegrationDefinition, source: str) -> None:
    """Only a media definition may carry engine facts.

    A media definition without the block still loads, because it may describe an
    engine this build does not ship. A registered engine needs the block; its
    loader reports the definition that lacks one. A ``rest`` definition always
    describes a real engine, so it needs the block here.
    """
    if definition.adapter == "rest" and definition.media is None:
        raise IntegrationLoadError(
            source,
            "media",
            "a 'rest' media definition must declare the media block",
        )
    if definition.adapter == "rest":
        if any(field.name == "model" for field in definition.config):
            raise IntegrationLoadError(
                source,
                "config",
                (
                    "a 'rest' definition takes its model from the media block; "
                    "remove 'config.model'"
                ),
            )
        _check_rest_settings(definition, source)
    if definition.kind != "media" and definition.media is not None:
        raise IntegrationLoadError(
            source,
            "media",
            f"'{definition.id}' is kind '{definition.kind}', so it cannot carry media facts",
        )


def _check_rest_settings(definition: IntegrationDefinition, source: str) -> None:
    """The two adapter settings a definition may declare, checked at load."""
    for index, field in enumerate(definition.config):
        if field.name == "request_timeout_seconds" and field.default is not None:
            value = field.default
            if (
                isinstance(value, bool)
                or not isinstance(value, (int, float))
                or value <= 0
            ):
                raise IntegrationLoadError(
                    source,
                    f"config[{index}].default",
                    "'request_timeout_seconds' must be a positive number",
                )
        if (
            field.name == "verify_tls"
            and field.default is not None
            and not isinstance(field.default, bool)
        ):
            raise IntegrationLoadError(
                source,
                f"config[{index}].default",
                "'verify_tls' must be true or false",
            )


def _check_endpoint(definition: IntegrationDefinition, source: str) -> None:
    if definition.protocol == "none":
        if definition.endpoint is not None:
            raise IntegrationLoadError(
                source,
                "endpoint",
                (
                    "an in-process integration (protocol 'none') must not declare "
                    "an endpoint"
                ),
            )
        return
    if definition.endpoint is None:
        raise IntegrationLoadError(
            source,
            "endpoint",
            f"endpoint is required when protocol is '{definition.protocol}'",
        )
    if definition.adapter == "rest" and definition.endpoint.configurable:
        raise IntegrationLoadError(
            source,
            "endpoint.configurable",
            (
                "the 'rest' adapter has no runtime endpoint override; set "
                "configurable: false"
            ),
        )
    endpoint = definition.endpoint.default
    if endpoint != endpoint.strip():
        raise IntegrationLoadError(
            source, "endpoint.default", "the endpoint must not start or end with whitespace"
        )
    if endpoint.startswith("${") and not strip(endpoint):
        # The whole address is a reference; the resolver checks it once it has
        # a value. There is nothing else to parse here.
        return
    if contains(endpoint) and not endpoint.lower().startswith(("https://", "http://")):
        # A referenced scheme cannot be checked before it has a value, and an
        # address is not allowed to silently become plain http.
        raise IntegrationLoadError(
            source,
            "endpoint.default",
            (
                "the scheme must be literal: start the endpoint with https:// "
                "or http://, or make the whole address one '${...}' reference"
            ),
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
    if definition.endpoint.local and not is_loopback_host(parsed.hostname):
        raise IntegrationLoadError(
            source,
            "endpoint.default",
            "a local endpoint must use a literal loopback host",
        )
    _check_placeholders(endpoint, "endpoint.default", _declared_names(definition), source)


def _check_placeholders(
    value: str,
    field: str,
    declared: set[str],
    source: str,
    *,
    allow_references: bool = True,
) -> None:
    if contains(value) and not allow_references:
        raise IntegrationLoadError(
            source,
            field,
            (
                "a '${...}' reference is not allowed here; a capability path "
                "fills '{name}' from the request"
            ),
        )
    remainder = strip(value)
    for match in _PLACEHOLDER.finditer(remainder):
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
    remainder = _PLACEHOLDER.sub("", remainder)
    if "{" in remainder or "}" in remainder:
        raise IntegrationLoadError(
            source,
            field,
            "every brace must form a '{name}' placeholder",
        )


#: Field names the runtime configuration already treats as secrets. A resolved
#: value is readable, so a definition may not invent a non-secret field with one
#: of these names.
_SECRET_NAMES = frozenset(key for _, key in SECRET_PATHS)


def _check_secret_names(definition: IntegrationDefinition, source: str) -> None:
    """Refuse a secret name declared as an ordinary field."""
    sections = (
        ("config", definition.config, False),
        ("auth.fields", definition.auth.fields, True),
    )
    for section, fields, has_secret_flag in sections:
        for index, field in enumerate(fields):
            if has_secret_flag and field.secret:
                continue
            if field.name in _SECRET_NAMES:
                raise IntegrationLoadError(
                    source,
                    f"{section}[{index}].name",
                    (
                        f"'{field.name}' is a secret name; declare it under "
                        "auth.fields with secret: true"
                    ),
                )


def _check_references(definition: IntegrationDefinition, source: str) -> None:
    """Reject a broken ``${...}`` span before any value is looked up."""
    candidates: list[tuple[str, str]] = []
    if definition.endpoint is not None:
        candidates.append(("endpoint.default", definition.endpoint.default))
    for index, field in enumerate(definition.config):
        if isinstance(field.default, str):
            candidates.append((f"config[{index}].default", field.default))
    for index, field in enumerate(definition.auth.fields):
        if isinstance(field.default, str):
            candidates.append((f"auth.fields[{index}].default", field.default))
    for field, value in candidates:
        try:
            references = find(value)
        except ReferenceSyntaxError as exc:
            raise IntegrationLoadError(source, field, str(exc)) from exc
        for reference in references:
            if reference.kind != "environment" or is_credential_variable(
                reference.name
            ):
                continue
            raise IntegrationLoadError(
                source,
                field,
                (
                    f"'{reference.text}' names an environment variable; only an "
                    "API key or token can come from the environment"
                ),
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
