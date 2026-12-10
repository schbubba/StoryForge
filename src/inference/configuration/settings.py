"""Environment-driven configuration.

No machine paths, GPU indices or API addresses are hardcoded. Everything that
differs between machines is read from the environment (or a ``.env`` file):

    INFERENCE_HOST / INFERENCE_PORT / INFERENCE_LOG_LEVEL
    INFERENCE_COLIBRI_ENABLED / INFERENCE_COLIBRI_BASE_URL / INFERENCE_COLIBRI_API_KEY
    INFERENCE_OPENAI_ENABLED / INFERENCE_OPENAI_API_KEY
"""

from __future__ import annotations

import ipaddress
import os
from collections.abc import Mapping
from types import UnionType
from typing import Annotated, Literal, Union, get_args, get_origin
from urllib.parse import urlsplit

from pydantic import (
    BaseModel,
    ConfigDict,
    Field,
    SecretStr,
    ValidationError,
    field_validator,
)
from pydantic_settings import BaseSettings, SettingsConfigDict

from ..contracts.exceptions import ConfigurationError
from ..contracts.models import Locality


class IntegrationOverride(BaseModel):
    """Runtime values for one catalog definition.

    Read from ``INFERENCE_INTEGRATIONS_<ID>__*``. Every field is optional: an
    unset value falls back to the legacy settings group (when the definition id
    has one) or to the definition itself. The block covers the common provider
    values; adapter tuning stays in the legacy group.
    """

    model_config = ConfigDict(extra="forbid", frozen=True)

    #: Deprecated: enablement moved to the managed ``providers`` map. Kept for
    #: one release so an existing deployment keeps working; a warning is logged.
    enabled: bool | None = None
    base_url: str | None = None
    api_key: SecretStr | None = None
    display_name: str | None = None
    locality: Locality | None = None

    @field_validator("base_url")
    @classmethod
    def _validate_url(cls, value: str | None) -> str | None:
        if value is None or not value.strip():
            return None
        value = value.strip().rstrip("/")
        parsed = urlsplit(value)
        if parsed.scheme not in ("http", "https") or not parsed.hostname:
            raise ValueError("base_url must be an absolute http:// or https:// URL")
        if "@" in parsed.netloc:
            raise ValueError("base_url must not contain credentials")
        if parsed.scheme == "http" and not is_loopback_host(parsed.hostname):
            raise ValueError("base_url must use https unless the host is loopback")
        return value

    @field_validator("api_key", "display_name", "locality", mode="before")
    @classmethod
    def _empty_is_unset(cls, value: object) -> object:
        if isinstance(value, str) and not value.strip():
            return None
        return value


INTEGRATION_ENV_PREFIX = "INFERENCE_INTEGRATIONS_"

#: The override directory shares the integration prefix but is not a
#: per-definition block, so registration skips this exact name.
INTEGRATION_PATH_ENV = f"{INTEGRATION_ENV_PREFIX}PATH"


def integration_env_prefix(definition_id: str) -> str:
    """The environment prefix for one definition.

    Two underscores separate the id from the field, e.g.
    ``..._LMSTUDIO__``. One underscore would make the ids ``a`` and ``a-b``
    share a prefix (``..._A_`` matches ``..._A_B__...``).
    """
    return f"{INTEGRATION_ENV_PREFIX}{definition_id.replace('-', '_').upper()}__"


def read_integration_override(
    definition_id: str, *, environ: Mapping[str, str] | None = None
) -> IntegrationOverride:
    """Read and validate one definition's runtime values.

    Only names under the definition's prefix are read. An unknown name is an
    error, so a typo cannot be ignored. The error never repeats a value, because
    one of the fields is a secret.
    """
    source = os.environ if environ is None else environ
    prefix = integration_env_prefix(definition_id)
    values = {
        name[len(prefix) :].lower(): value
        for name, value in source.items()
        if name.startswith(prefix)
    }
    try:
        return IntegrationOverride(**values)
    except ValidationError as exc:
        raise ConfigurationError(
            f"Invalid settings for integration '{definition_id}'",
            details={
                "environment_prefix": prefix,
                "variables": sorted(prefix + field.upper() for field in values),
            },
        ) from exc


def is_loopback_host(host: str | None) -> bool:
    """True for a literal loopback address or ``localhost``.

    No name resolution happens during validation, so a name that could point
    anywhere must use https.
    """
    if not host:
        return False
    if host.lower().rstrip(".") == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


#: Settings the definition's ``config`` must supply. The adapter reads them as
#: plain values, so an enabled definition that leaves one unset is refused at
#: startup. The marker lives here, next to the fields that own it.
DEFINITION_TUNING_FIELDS: frozenset[str] = frozenset(
    {
        "max_tokens_field",
        "json_schema_supported",
        "degraded_on_503",
        "per_model_capabilities",
        "excluded_model_patterns",
    }
)


class OpenAISettings(BaseSettings):
    """A hosted or local OpenAI-compatible endpoint. Off by default."""

    # The provider is remote, metered and sends its key to a third party, so an
    # operator opts in. The integration definition supplies the endpoint, display
    # name and locality; a value here is an explicit operator choice. A loopback
    # endpoint may use http and needs no key, which is how a local server such as
    # LM Studio is reached.

    model_config = SettingsConfigDict(
        env_prefix="INFERENCE_OPENAI_",
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    enabled: bool = False
    #: Where the provider runs, when the operator states it. The definition's
    #: ``endpoint.local`` decides otherwise; locality is never inferred from a URL.
    locality: Locality | None = None
    #: Includes the API version segment. Unset means the definition endpoint.
    base_url: str | None = None
    #: Marked secret because the runtime store redacts it. The adapter sends a
    #: plain string, so it is not ``SecretStr`` here. The marker is ordinary
    #: annotation metadata, so the public schema does not change.
    api_key: Annotated[str | None, "secret"] = None
    #: Unset means the definition ``name``.
    display_name: str | None = None
    request_timeout_seconds: float = Field(default=300.0, gt=0)
    #: Model listing also serves as the health probe, so it gets its own bound.
    discovery_timeout_seconds: float = Field(default=10.0, gt=0)
    connect_timeout_seconds: float = Field(default=5.0, gt=0)
    verify_tls: bool = True
    #: Concurrent requests this service sends to the hosted API. It is not one
    #: model process, so the single-engine admission rule would throttle batches.
    max_concurrency: int = Field(default=8, ge=1)
    #: Health probes must not inherit the long inference timeout.
    health_timeout_seconds: float = Field(default=10.0, gt=0)
    #: Per-model capability gating. Unset means the definition's ``config``
    #: supplies it. Off: every model behind this adapter speaks the whole chat
    #: contract, which is what a hosted API offers. On: a model claims the base
    #: set plus only the optional features its pattern matches.
    per_model_capabilities: bool | None = None
    #: fnmatch patterns per optional feature, read only when
    #: ``per_model_capabilities`` is on.
    tool_capable_models: list[str] = Field(default_factory=list)
    stop_sequence_capable_models: list[str] = Field(default_factory=list)
    structured_output_capable_models: list[str] = Field(default_factory=list)
    reasoning_capable_models: list[str] = Field(default_factory=list)
    logprob_capable_models: list[str] = Field(default_factory=list)
    message_name_capable_models: list[str] = Field(default_factory=list)
    #: The request field that carries the output token cap. Unset means the
    #: definition's ``config`` supplies it: OpenAI uses
    #: ``max_completion_tokens``, an older compatible server uses ``max_tokens``.
    max_tokens_field: Literal["max_completion_tokens", "max_tokens"] | None = None
    #: Whether a schema response format is verified. Unset means the
    #: definition's ``config`` supplies it. When false, a ``json_schema``
    #: request is refused instead of being sent.
    json_schema_supported: bool | None = None
    #: Whether a 503 on the health route means "between states" (degraded)
    #: rather than "gone" (unhealthy). Unset means the definition's ``config``
    #: supplies it.
    degraded_on_503: bool | None = None
    #: fnmatch patterns for catalogue entries that are not chat models. Unset
    #: means the definition's ``config`` supplies the list; an operator who sets
    #: it replaces that list.
    excluded_model_patterns: list[str] | None = None

    @field_validator("base_url")
    @classmethod
    def _validate_url(cls, value: str | None) -> str | None:
        if value is None or not value.strip():
            return None
        value = value.strip().rstrip("/")
        parsed = urlsplit(value)
        if parsed.scheme not in ("http", "https"):
            raise ValueError("base_url must start with http:// or https://")
        if not parsed.hostname or "@" in parsed.netloc:
            raise ValueError("base_url must be an absolute URL with a host")
        if parsed.scheme == "http" and not is_loopback_host(parsed.hostname):
            raise ValueError("base_url must use https unless the host is loopback")
        return value

    @field_validator("api_key")
    @classmethod
    def _normalise_key(cls, value: str | None) -> str | None:
        if value is None:
            return None
        value = value.strip()
        return value or None

    @property
    def loopback(self) -> bool:
        """True when the endpoint is a loopback address.

        This decides whether a key is required, not the reported locality.
        """
        hostname = urlsplit(self.base_url).hostname if self.base_url else None
        return is_loopback_host(hostname)

    def configuration_problem(self) -> tuple[str, str] | None:
        """What stops this adapter from working, and the variable that fixes it.

        One owner for the rule: an endpoint is always needed, and a key is
        needed unless the server runs on this machine.
        """
        if not self.base_url:
            return ("endpoint is not configured", "INFERENCE_OPENAI_BASE_URL")
        if not self.api_key and not self.loopback:
            return ("API key is not configured", "INFERENCE_OPENAI_API_KEY")
        return None

    @property
    def configured(self) -> bool:
        """A remote endpoint needs a key; a loopback endpoint does not."""
        return self.configuration_problem() is None


class ColibriSettings(OpenAISettings):
    """Colibri's settings group: the shared HTTP adapter tuned for a local engine."""

    # Only deployment tuning stays here: timeouts and concurrency. The values
    # that describe the engine's wire contract - the token field, JSON schema,
    # per-model gating, a 503 meaning and the model exclusions - live in the
    # definition's ``config`` section, and an operator can override them here.

    model_config = SettingsConfigDict(
        env_prefix="INFERENCE_COLIBRI_",
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    #: The definition supplies the endpoint, display name and locality, as it
    #: does for every other provider. Every shipped provider starts disabled, so
    #: a fresh installation does not contact an engine that may not be running.
    #: An existing deployment keeps its stored or environment enablement.
    enabled: bool = False
    #: Health probes must not inherit the long inference timeout.
    health_timeout_seconds: float = Field(default=2.0, gt=0)
    #: Model-list/metadata requests (including startup discovery) are bounded too.
    discovery_timeout_seconds: float = Field(default=5.0, gt=0)
    connect_timeout_seconds: float = Field(default=5.0, gt=0)
    max_concurrency: int = Field(default=1, ge=1)

    @field_validator("base_url")
    @classmethod
    def _validate_url(cls, value: str | None) -> str | None:
        if value is None or value.strip() == "":
            return None
        value = value.strip().rstrip("/")
        if not value.startswith(("http://", "https://")):
            raise ValueError("base_url must start with http:// or https://")
        return value

    def configuration_problem(self) -> tuple[str, str] | None:
        """The engine is local: a base URL is the only thing it needs."""
        if not self.base_url:
            return ("endpoint is not configured", "INFERENCE_COLIBRI_BASE_URL")
        return None


class ModelPricing(BaseModel):
    """Per-million-token prices in US dollars for one model entry."""

    input_per_million_tokens: float = Field(default=0.0, ge=0)
    output_per_million_tokens: float = Field(default=0.0, ge=0)


class PricingSettings(BaseSettings):
    """Operator-supplied price book.

    Keys match a qualified ``provider:model`` id first, then a bare model id,
    then a ``provider:*`` wildcard. A model without an entry has no cost, which
    keeps local and unpriced deployments honest rather than defaulting to zero.
    """

    model_config = SettingsConfigDict(
        env_prefix="INFERENCE_PRICING_",
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    models: dict[str, ModelPricing] = Field(default_factory=dict)
    currency: str = "USD"

    def resolve(self, provider_id: str, model_id: str) -> tuple[str, ModelPricing] | None:
        for key in (
            f"{provider_id}:{model_id}",
            model_id,
            f"{provider_id}:*",
            "*",
        ):
            if key in self.models:
                return key, self.models[key]
        return None


#: Levels the service accepts. ``NOTSET`` is valid for Python logging but has no
#: uvicorn entry; ``main`` translates it before starting the server.
LOG_LEVELS: frozenset[str] = frozenset(
    {"CRITICAL", "ERROR", "WARNING", "INFO", "DEBUG", "NOTSET"}
)


class ServiceSettings(BaseSettings):
    """Service-level configuration."""

    model_config = SettingsConfigDict(
        env_prefix="INFERENCE_",
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    service_name: str = "python-inference"
    host: str = "127.0.0.1"
    port: int = Field(default=8080, ge=1, le=65535)
    log_level: str = "INFO"
    log_json: bool = False
    cors_allowed_origins: list[str] = Field(default_factory=list)

    #: SQLite file holding runtime configuration and API keys. The parent
    #: directory is created on first use; an empty value disables the store.
    database_path: str = "data/inference.db"
    #: Extra definition directory, read after the shipped catalog. Unset uses
    #: the documented per-user location; a path names another directory; an
    #: empty value reads no overrides at all.
    integrations_path: str | None = None
    #: Opt-in request authentication. Off by default so existing loopback
    #: deployments keep working until an operator provisions a key.
    auth_enabled: bool = False
    #: Seeds the first admin key when the key table is empty. Ignored once any
    #: key exists; the value is never written to logs or API responses.
    auth_bootstrap_token: SecretStr | None = None

    model_cache_ttl_seconds: float = Field(default=30.0, ge=0)
    #: Loading a NOT_LOADED model can download multi-gigabyte weights: a local
    #: engine may fetch a model from Hugging Face when it is first loaded. The
    #: service therefore never loads on a request's behalf unless the operator
    #: opts in. Prefetch it out of band or warm one model through the explicit
    #: load endpoint instead.
    auto_load_models: bool = False
    #: Cache provider health reports. Concurrent probes share one request; 0
    #: disables caching but not single-flight coalescing.
    provider_health_cache_seconds: float = Field(default=2.0, ge=0)
    expose_metrics: bool = True

    #: Admission control in front of single-generation engines. A provider's
    #: advertised max_concurrency is enforced; the waiting queue is bounded by
    #: depth and by how long a waiter may wait before receiving 429.
    admission_queue_depth: int = Field(default=2, ge=0)
    admission_wait_seconds: float = Field(default=5.0, gt=0)
    admission_retry_after_seconds: float = Field(default=5.0, gt=0)

    #: Largest accepted request body in bytes, checked before parsing. Message
    #: count and content length are fixed contract limits (see contracts/models).
    max_request_bytes: int = Field(default=1_048_576, ge=1)

    #: Per-definition enablement, managed through the runtime configuration and
    #: the admin API: definition id -> enabled. This is the supported way to
    #: turn a provider on or off. An id without an entry falls back to the
    #: legacy settings group (when one exists) and then to the definition.
    providers: dict[str, bool] = Field(default_factory=dict)

    colibri: ColibriSettings = Field(default_factory=ColibriSettings)
    openai: OpenAISettings = Field(default_factory=OpenAISettings)
    pricing: PricingSettings = Field(default_factory=PricingSettings)

    @field_validator("database_path")
    @classmethod
    def _database_path(cls, value: str) -> str:
        return value.strip()

    @field_validator("auth_bootstrap_token")
    @classmethod
    def _bootstrap_token(cls, value: SecretStr | None) -> SecretStr | None:
        if value is None:
            return None
        token = value.get_secret_value().strip()
        return SecretStr(token) if token else None

    @field_validator("log_level")
    @classmethod
    def _log_level(cls, value: str) -> str:
        normalised = value.strip().upper()
        if normalised not in LOG_LEVELS:
            raise ValueError(f"log_level must be one of {sorted(LOG_LEVELS)}")
        return normalised


def _is_secret_type(annotation: object) -> bool:
    """True for ``SecretStr`` itself."""
    return annotation is SecretStr


def _is_marked_secret(field: object) -> bool:
    """True when the field carries the ``secret`` annotation marker.

    A plain string needs this marker when it holds a credential but must stay a
    string for storage and the adapter. The comparison ignores case so a
    mistyped marker still fails safe; the marker is not part of the schema.
    """
    metadata = getattr(field, "metadata", ())
    return any(isinstance(item, str) and item.casefold() == "secret" for item in metadata)


def _unwrap(annotation: object) -> object:
    """Drop an ``Annotated`` wrapper."""
    if get_origin(annotation) is Annotated:
        return get_args(annotation)[0]
    return annotation


def _is_secret_scalar(annotation: object) -> bool:
    """True for ``SecretStr`` with an optional ``None`` beside it."""
    annotation = _unwrap(annotation)
    if _is_secret_type(annotation):
        return True
    if get_origin(annotation) in (Union, UnionType):
        arguments = [arg for arg in get_args(annotation) if arg is not type(None)]
        return bool(arguments) and all(_is_secret_scalar(arg) for arg in arguments)
    return False


def _section_models(annotation: object) -> tuple[type[BaseModel], ...]:
    """The settings-model types an annotation can hold, through a union."""
    annotation = _unwrap(annotation)
    if isinstance(annotation, type) and issubclass(annotation, BaseModel):
        return (annotation,)
    if get_origin(annotation) in (Union, UnionType):
        models: list[type[BaseModel]] = []
        for argument in get_args(annotation):
            models.extend(_section_models(argument))
        return tuple(models)
    return ()


def _holds_secret(
    annotation: object, seen: frozenset[type[BaseModel]] = frozenset()
) -> bool:
    """True for a secret scalar, a container of one, or a model that holds one."""
    annotation = _unwrap(annotation)
    if _is_secret_scalar(annotation):
        return True
    origin = get_origin(annotation)
    if origin in (Union, UnionType, list, set, frozenset, tuple, dict):
        return any(_holds_secret(argument, seen) for argument in get_args(annotation))
    if isinstance(annotation, type) and issubclass(annotation, BaseModel):
        return _contains_secret(annotation, seen)
    return False


def _contains_secret(
    model: type[BaseModel], seen: frozenset[type[BaseModel]] = frozenset()
) -> bool:
    """True when this model, or any model it holds, declares a secret."""
    if model in seen:
        return False
    seen = seen | {model}
    for field in model.model_fields.values():
        if _is_secret_scalar(field.annotation) or _is_marked_secret(field):
            return True
        if _holds_secret(field.annotation, seen):
            return True
    return False


def derive_secret_paths(
    model: type[BaseModel] = ServiceSettings,
) -> tuple[tuple[str, str], ...]:
    """Every ``section.field`` the settings model declares as secret.

    The runtime document is one level deep. A secret scalar in a section field
    has a path to redact. A secret inside a union, a container or another model
    has none, so it stops the build instead of being missed.
    """
    paths: list[tuple[str, str]] = []
    for section, outer in model.model_fields.items():
        for section_model in _section_models(outer.annotation):
            for field_name, field in section_model.model_fields.items():
                if _is_secret_scalar(field.annotation) or _is_marked_secret(field):
                    paths.append((section, field_name))
                elif _holds_secret(field.annotation):
                    raise RuntimeError(
                        f"Secret settings below '{section}.{field_name}' have no "
                        "runtime-document path to redact"
                    )
    return tuple(sorted(paths))


#: Derived, so a new secret-typed settings field is redacted without a list edit.
SECRET_PATHS: tuple[tuple[str, str], ...] = derive_secret_paths()

