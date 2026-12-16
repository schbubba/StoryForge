"""The integration definition schema, as pydantic models.

A definition names an adapter, an endpoint, auth needs and capabilities. It
holds no code. These models are the schema: unknown keys are rejected here, and
``schemas/integration.schema.json`` is generated from them so editors and CI
read the same contract. ``tests/unit/test_integrations.py`` fails when the
committed JSON Schema drifts from the models.

Cross-field rules live in the loader, not here. They need the list of registered
adapters, and they report the exact field that broke the rule.
"""

from __future__ import annotations

from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator

#: The only file format version this build reads.
SCHEMA_VERSION = 2

#: Path-safe: lower-case, digits and single hyphens. It becomes a folder name.
INTEGRATION_ID = r"^[a-z0-9][a-z0-9-]*$"

#: A name that can appear inside a ``{placeholder}``.
FIELD_NAME = r"^[A-Za-z_][A-Za-z0-9_]*$"



class _Strict(BaseModel):
    """Reject unknown keys and keep every definition immutable."""

    model_config = ConfigDict(extra="forbid", frozen=True)


class AuthField(_Strict):
    """One value the user supplies, and whether it is a secret."""

    name: Annotated[str, Field(pattern=FIELD_NAME)]
    secret: bool
    required: bool = Field(
        default=False,
        description=(
            "Needed to start. An enabled definition whose required field has no "
            "value stops startup, with the definition and the field named. "
            "Refused on 'display_name', 'locality' and any name the adapter's "
            "settings model owns (for example 'verify_tls'), which always hold "
            "a value, and on a 'kind: media' definition, whose built-in "
            "adapter checks no required value."
        ),
    )
    default: str | None = None


class Auth(_Strict):
    """The closed list of schemes, plus the fields they need."""

    schemes: tuple[Literal["none", "bearer", "api-key-header", "oauth2"], ...] = Field(
        min_length=1
    )
    fields: tuple[AuthField, ...] = ()
    #: The header an ``api-key-header`` key goes in, such as ``xi-api-key``.
    #: Required with that scheme and refused without it.
    header: str | None = Field(default=None, pattern=r"^[A-Za-z0-9-]+$")


class ConfigField(_Strict):
    """A non-secret value the user sets at run time."""

    name: Annotated[str, Field(pattern=FIELD_NAME)]
    required: bool = Field(
        default=False,
        description=(
            "Needed to start, as for an auth field. Mark it false when the "
            "definition can start without the value and report the gap at work. "
            "Refused on 'display_name', 'locality' and any name the adapter's "
            "settings model owns (for example 'verify_tls'), which always hold "
            "a value, and on a 'kind: media' definition, whose built-in "
            "adapter checks no required value."
        ),
    )
    #: A scalar, or a list of strings for a setting such as a model pattern
    #: list. A list holds literals only: no ``${...}`` reference and no
    #: ``{placeholder}``.
    default: str | int | float | bool | list[str] | None = None

    @field_validator("default")
    @classmethod
    def _check_collection(
        cls, value: str | int | float | bool | list[str] | None
    ) -> str | int | float | bool | list[str] | None:
        if not isinstance(value, list):
            return value
        for item in value:
            if not item.strip():
                raise ValueError("a list default must not hold an empty string")
            if "{" in item or "}" in item or "${" in item:
                raise ValueError(
                    "a list default holds literal strings; it cannot hold a "
                    "reference or a placeholder"
                )
        return value


class PublicConfigField(_Strict):
    """One allowed non-secret connection metadata field."""

    name: Annotated[str, Field(pattern=FIELD_NAME)]
    type: Literal["string", "integer", "number", "boolean"] | None = Field(
        default=None,
        description=(
            "The scalar JSON type the value must have. A field needs a type "
            "or at least one allowed value."
        ),
    )
    allowed: tuple[str, ...] | None = Field(
        default=None,
        description=(
            "The closed set of string values the field may hold. Use 'type' "
            "alone for non-string scalar fields."
        ),
    )


class Endpoint(_Strict):
    """The base address, and whether the user may replace it."""

    default: str = Field(min_length=1)
    configurable: bool = False
    local: bool = False


class ResponseMapping(_Strict):
    """Where one result sits in the provider reply, and how to read it.

    A media definition names one closed result kind. ``result`` is one dot
    path with an optional ``[n]`` or ``[*]``, and no other grammar.
    """

    kind: Literal["image", "audio", "video", "bytes"]
    #: One path, e.g. ``data[*].b64_json``. Absent when ``encoding`` is
    #: ``bytes``, because the whole body is the artifact.
    result: str | None = None
    encoding: Literal["base64", "url", "bytes"]
    media_type: str = Field(min_length=1)


class Capability(_Strict):
    """One operation callers can ask for."""

    id: str = Field(
        min_length=1,
        description=(
            "The operation name. An HTTP adapter sends 'chat', 'list_models' "
            "and 'health', and refuses a definition that does not declare "
            "each one with a method and a path."
        ),
    )
    method: Literal["GET", "POST", "PUT", "PATCH", "DELETE"] | None = Field(
        default=None,
        description="The HTTP method the adapter sends. It appears with 'path'.",
    )
    path: str | None = Field(
        default=None,
        description=(
            "The wire path, relative to endpoint.default. The adapter sends "
            "this path; a leading '/', a scheme and '..' are refused."
        ),
    )
    #: A closed body builder for the ``rest`` media adapter. Refused on the
    #: adapters that do not read it.
    request: Literal["openai-image", "openai-speech", "prompt-json"] | None = None
    #: The result mapping for the ``rest`` media adapter.
    response: ResponseMapping | None = None


class UnsupportedFeature(_Strict):
    """A real provider feature this integration does not carry."""

    feature: str = Field(min_length=1)
    reason: str = Field(min_length=1)


class MediaFacts(_Strict):
    """The identity a media engine reports, declared by its definition.

    The engine class keeps the pipeline. These are the values the capability
    report publishes: the same fields a ``MediaEngineDescriptor`` carries.
    """

    modality: Literal["image", "speech", "music", "sound_effect", "video"]
    model: str = Field(min_length=1)
    licence: str = Field(min_length=1)
    attribution: str | None = None
    execution: Literal["local", "hosted"]
    #: Extra capability ids beyond the adapter contract, such as ``fake``.
    capabilities: tuple[str, ...] = ()


class IntegrationDefinition(_Strict):
    """One ``integration.yaml``."""

    schemaVersion: Literal[2]
    kind: Literal["inference", "media"]
    id: Annotated[str, Field(pattern=INTEGRATION_ID)]
    name: str = Field(min_length=1)
    description: str = Field(min_length=1)
    version: str = Field(min_length=1)
    adapter: str = Field(min_length=1)
    #: The settings group that supplies this shipped definition's common values
    #: (enabled, address, key, display name, locality). An override definition
    #: may not name one, and an unknown name is a startup error.
    legacySettings: str | None = Field(
        default=None,
        title="Legacy settings group",
        pattern=r"^[a-z][a-z0-9_]*$",
    )
    protocol: Literal["rest", "sse", "none"]
    #: Required unless the protocol is ``none``: an in-process engine has none.
    endpoint: Endpoint | None = None
    auth: Auth
    capabilities: tuple[Capability, ...] = Field(min_length=1)
    config: tuple[ConfigField, ...] = ()
    #: Allowed non-secret connection metadata fields. The host validates a
    #: connection's publicConfig against this list; secret and endpoint names
    #: stay refused.
    publicConfig: tuple[PublicConfigField, ...] = ()
    unsupported: tuple[UnsupportedFeature, ...] = ()
    #: Present on a ``kind: media`` definition and refused on inference.
    media: MediaFacts | None = None
