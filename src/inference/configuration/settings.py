"""Configuration models.

The environment carries two kinds of value only:

* bootstrap values the service needs before it can open the database, such as
  the bind address, the database path and the log level;
* credentials, such as an API key or a token.

Every other setting is runtime configuration. It lives in SQLite and is managed
through ``/v1/admin/config``. A variable outside that set is refused at startup
instead of being ignored.
"""

from __future__ import annotations

import ipaddress
import os
from collections.abc import Callable, Mapping
from pathlib import Path
from types import UnionType
from typing import Annotated, Literal, Union, get_args, get_origin
from urllib.parse import urlsplit

from dotenv import dotenv_values
from pydantic import (
    BaseModel,
    ConfigDict,
    Field,
    SecretStr,
    ValidationError,
    field_validator,
    model_validator,
)
from pydantic_settings import (
    BaseSettings,
    PydanticBaseSettingsSource,
    SettingsConfigDict,
)

from ..contracts.exceptions import ConfigurationError
from ..contracts.models import Locality

#: Values the service needs before it can open the database. They are the only
#: non-credential settings the environment supplies.
INFRASTRUCTURE_FIELDS: frozenset[str] = frozenset(
    {
        "host",
        "port",
        "log_level",
        "log_json",
        "log_file",
        "log_dir",
        "database_path",
        "artifact_root",
        "auth_enabled",
        "auth_bootstrap_token",
        "tls_certfile",
        "tls_keyfile",
        "trust_proxy_tls",
        # The catalog is loaded once, before providers register, so this is
        # startup topology like the bind address.
        "integrations_path",
        "capability_public_key_file",
        # The audit service is deployment topology and a service credential;
        # neither belongs in the runtime configuration or OpenAPI schema.
        "audit_service_url",
        "audit_service_token",
        "audit_service_ca_file",
    }
)

#: The credential field an adapter settings group reads from the environment.
INTEGRATION_CREDENTIAL_FIELDS: frozenset[str] = frozenset({"api_key"})
INTEGRATION_CREDENTIAL_SUFFIXES: tuple[str, ...] = ("_API_KEY", "_TOKEN")


def is_credential_field(field: str) -> bool:
    """True when a settings field is the group's API key."""
    return field.strip().lower() in INTEGRATION_CREDENTIAL_FIELDS


def is_credential_variable(name: str) -> bool:
    """True when an environment variable name holds a credential."""
    return name.strip().upper().endswith(INTEGRATION_CREDENTIAL_SUFFIXES)


class _FilteredSource:
    """Keep only the names a policy predicate accepts from a source.

    Runtime configuration lives in SQLite. The environment must not become a
    second, silent source for it, so the source drops every other name.
    :func:`check_environment` then refuses the dropped variable at startup.
    """

    def __init__(
        self, source: PydanticBaseSettingsSource, predicate: Callable[[str], bool]
    ) -> None:
        self._source = source
        self._predicate = predicate

    def __call__(self) -> dict[str, object]:
        return {
            name: value
            for name, value in self._source().items()
            if self._predicate(name)
        }

    def __getattr__(self, name: str) -> object:
        return getattr(self._source, name)


def _bootstrap_field(name: str) -> bool:
    return name in INFRASTRUCTURE_FIELDS


def _credential_field(name: str) -> bool:
    return is_credential_field(name)


class IntegrationOverride(BaseModel):
    """Runtime values for one catalog definition.

    Read from ``INFERENCE_INTEGRATIONS_<ID>__*``. Only an API key or token may
    come from the environment; a name that holds any other value is refused at
    startup. Enablement, the endpoint, the display name and the locality come
    from the definition or the runtime configuration.
    """

    model_config = ConfigDict(extra="forbid", frozen=True)

    api_key: SecretStr | None = None

    @field_validator("api_key", mode="before")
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
    token = values.pop("token", None)
    if token is not None:
        if "api_key" in values:
            raise ConfigurationError(
                f"Integration '{definition_id}' sets both API_KEY and TOKEN",
                details={"environment_prefix": prefix},
            )
        values["api_key"] = token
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


def normalise_endpoint(value: str) -> str:
    """Trim and check one base URL, raising ``ValueError`` with the reason."""
    value = value.strip().rstrip("/")
    parsed = urlsplit(value)
    if parsed.scheme not in ("http", "https"):
        raise ValueError("base_url must start with http:// or https://")
    if not parsed.hostname or "@" in parsed.netloc:
        raise ValueError("base_url must be an absolute URL with a host")
    if parsed.scheme == "http" and not is_loopback_host(parsed.hostname):
        raise ValueError("base_url must use https unless the host is loopback")
    return value


def normalise_cors_origin(value: str) -> str:
    """Return one explicit CORS origin, without a path or a trailing slash.

    A browser sends ``scheme://host[:port]``. A wildcard, a path, userinfo or a
    different case never matches the raw string the middleware sees, so reject
    or normalise it at load instead of failing silently per request.
    """
    origin = value.strip()
    if not origin or origin == "*":
        raise ValueError(
            "cors_allowed_origins must list explicit origins, not '*'"
        )
    parsed = urlsplit(origin)
    if parsed.scheme not in ("http", "https") or not parsed.hostname:
        raise ValueError(
            "cors_allowed_origins entries must be absolute http(s) origins"
        )
    if parsed.username is not None or parsed.password is not None:
        raise ValueError("cors_allowed_origins entries must not carry credentials")
    if parsed.path not in ("", "/") or parsed.query or parsed.fragment:
        raise ValueError(
            "cors_allowed_origins entries must not carry a path, query or fragment"
        )
    return f"{parsed.scheme.lower()}://{parsed.netloc.lower()}"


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
    #: Where the provider runs, when the operator states it. Locality follows the
    #: effective endpoint; an explicit local value is refused for a remote one.
    locality: Locality | None = None
    #: Includes the API version segment. Unset means the definition endpoint.
    base_url: str | None = None
    #: Marked secret because the runtime redacts it in responses and never
    #: persists it; the adapter sends a plain string, so it is not ``SecretStr``
    #: here. The marker is ordinary annotation metadata, so the public schema
    #: does not change.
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
        return normalise_endpoint(value)

    @field_validator("api_key")
    @classmethod
    def _normalise_key(cls, value: str | None) -> str | None:
        if value is None:
            return None
        value = value.strip()
        return value or None

    @classmethod
    def settings_customise_sources(
        cls,
        settings_cls: type[BaseSettings],
        init_settings: PydanticBaseSettingsSource,
        env_settings: PydanticBaseSettingsSource,
        dotenv_settings: PydanticBaseSettingsSource,
        file_secret_settings: PydanticBaseSettingsSource,
    ) -> tuple[PydanticBaseSettingsSource, ...]:
        """Keep only a credential from the environment.

        The group still holds every adapter setting, because the runtime
        configuration writes them and the adapter reads them. Only a key or a
        token may arrive from outside that store.
        """
        return (
            init_settings,
            _FilteredSource(env_settings, _credential_field),
            _FilteredSource(dotenv_settings, _credential_field),
            file_secret_settings,
        )

    @property
    def loopback(self) -> bool:
        """True when the endpoint is a loopback address.

        This decides whether a key is required, not the reported locality.
        """
        hostname = urlsplit(self.base_url).hostname if self.base_url else None
        return is_loopback_host(hostname)

    def configuration_problem(self) -> tuple[str, str] | None:
        """What stops this adapter from working, and the setting that fixes it.

        One owner for the rule: an endpoint is always needed, and a key is
        needed unless the server runs on this machine.
        """
        if not self.base_url:
            return ("endpoint is not configured", self._setting_path("base_url"))
        if not self.api_key and not self.loopback:
            return ("API key is not configured", self._setting_path("api_key"))
        return None

    def _setting_path(self, field: str) -> str:
        """The runtime-configuration path for one field of this group."""
        prefix = str(self.model_config.get("env_prefix", ""))
        section = prefix.removeprefix("INFERENCE_").removesuffix("_").lower()
        return f"{section}.{field}"

    @property
    def configured(self) -> bool:
        """A remote endpoint needs a key; a loopback endpoint does not."""
        return self.configuration_problem() is None


class AnthropicSettings(BaseSettings):
    """Anthropic Messages API tuning.

    This is not a legacy settings group: it has no section in
    ``/v1/admin/config``. The shipped definition supplies these values, the
    endpoint comes from ``integration_endpoints``, and the key comes from
    ``INFERENCE_INTEGRATIONS_ANTHROPIC__API_KEY``. The model reads no
    environment value of its own, so runtime configuration cannot arrive here
    by a second path.
    """

    model_config = SettingsConfigDict(
        env_prefix="INFERENCE_ANTHROPIC_",
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    enabled: bool = False
    #: Where the provider runs, when the definition states it. Never inferred
    #: from a URL.
    locality: Locality | None = None
    base_url: str | None = None
    #: Marked secret because the runtime redacts marked fields and never
    #: persists them. The adapter sends a plain string, so it is not
    #: ``SecretStr`` here.
    api_key: Annotated[str | None, "secret"] = None
    display_name: str | None = None
    #: The Messages API version header. The client keeps the same value; a test
    #: holds the two together.
    api_version: str = "2023-06-01"
    #: Anthropic requires an output cap on every request. This one applies when
    #: the caller sets none.
    default_max_tokens: int = Field(default=4096, ge=1)
    request_timeout_seconds: float = Field(default=300.0, gt=0)
    connect_timeout_seconds: float = Field(default=5.0, gt=0)
    health_timeout_seconds: float = Field(default=10.0, gt=0)
    discovery_timeout_seconds: float = Field(default=10.0, gt=0)
    verify_tls: bool = True
    #: A hosted API, not one engine process, so the single-engine admission
    #: rule would throttle batches.
    max_concurrency: int = Field(default=8, ge=1)

    @field_validator("base_url")
    @classmethod
    def _validate_url(cls, value: str | None) -> str | None:
        if value is None or not value.strip():
            return None
        return normalise_endpoint(value)

    @field_validator("api_key")
    @classmethod
    def _normalise_key(cls, value: str | None) -> str | None:
        if value is None:
            return None
        value = value.strip()
        return value or None

    @classmethod
    def settings_customise_sources(
        cls,
        settings_cls: type[BaseSettings],
        init_settings: PydanticBaseSettingsSource,
        env_settings: PydanticBaseSettingsSource,
        dotenv_settings: PydanticBaseSettingsSource,
        file_secret_settings: PydanticBaseSettingsSource,
    ) -> tuple[PydanticBaseSettingsSource, ...]:
        """Read only explicit values.

        The endpoint and the key reach this model through registration, not
        through a variable. A runtime setting in the environment would be a
        second source, which the environment policy refuses.
        """
        return (init_settings, file_secret_settings)

    @property
    def loopback(self) -> bool:
        """True when the endpoint is a loopback address."""
        hostname = urlsplit(self.base_url).hostname if self.base_url else None
        return is_loopback_host(hostname)

    def configuration_problem(self) -> tuple[str, str] | None:
        """What stops this adapter from working, and the setting that fixes it."""
        if not self.base_url:
            return ("endpoint is not configured", "integration_endpoints")
        if not self.api_key and not self.loopback:
            return ("API key is not configured", "api_key")
        return None

    @property
    def configured(self) -> bool:
        """A remote endpoint needs a key; a loopback endpoint does not."""
        return self.configuration_problem() is None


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

    @classmethod
    def settings_customise_sources(
        cls,
        settings_cls: type[BaseSettings],
        init_settings: PydanticBaseSettingsSource,
        env_settings: PydanticBaseSettingsSource,
        dotenv_settings: PydanticBaseSettingsSource,
        file_secret_settings: PydanticBaseSettingsSource,
    ) -> tuple[PydanticBaseSettingsSource, ...]:
        """The price book is runtime configuration, so it reads no environment."""
        return (init_settings, file_secret_settings)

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
    #: Optional redacted JSONL runtime support log file. Unset writes stdout
    #: only; log_dir writes runtime-YYYYMMDD.jsonl there instead.
    log_file: str | None = None
    log_dir: str | None = None
    cors_allowed_origins: list[str] = Field(default_factory=list)
    #: TLS terminates in this process when both files are set. A non-loopback
    #: authenticated bind requires them, or an explicit proxy acknowledgement.
    tls_certfile: Path | None = None
    tls_keyfile: Path | None = None
    #: The operator confirms that a TLS-terminating proxy fronts this process.
    trust_proxy_tls: bool = False

    #: SQLite file holding runtime configuration and API keys. The parent
    #: directory is created on first use; an empty value disables the store.
    database_path: str = "data/inference.db"
    #: Directory for workflow media artifacts. Content-addressed files, written
    #: once and referenced by hash from the run record. Startup topology, like
    #: the database path, so it is read from the environment.
    artifact_root: str = "data/artifacts"
    #: Extra definition directory, read after the shipped catalog. Unset uses
    #: the documented per-user location; a path names another directory; an
    #: empty value reads no overrides at all.
    integrations_path: str | None = None
    #: Host public JWK set for workflow connection capability tokens. Unset
    #: disables capability verification for direct local step calls; when set,
    #: a missing or invalid file fails startup.
    capability_public_key_file: str | None = None
    #: Opt-in request authentication. Off by default so existing loopback
    #: deployments keep working until an operator provisions a key.
    auth_enabled: bool = False
    #: Seeds the first admin key when the key table is empty. Ignored once any
    #: key exists; the value is never written to logs or API responses.
    auth_bootstrap_token: SecretStr | None = None
    #: Base URL of the host's isolated audit service, for example
    #: ``http://127.0.0.1:<port>/v1``. Infrastructure-only: it never enters
    #: the runtime configuration document or the published OpenAPI schema.
    audit_service_url: str | None = None
    #: Producer token issued by the host for the workflow runtime. It is a
    #: service credential and is never logged, returned or persisted in SQLite.
    audit_service_token: SecretStr | None = None
    #: Optional CA certificate file used to verify the audit service TLS peer.
    audit_service_ca_file: str | None = None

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
    #: Artifact limits are read when the store is built at startup. A change
    #: through /v1/admin/config therefore needs a restart.
    artifact_max_bytes: int = Field(default=67_108_864, ge=1)
    artifact_store_max_bytes: int = Field(default=1_073_741_824, ge=1)

    #: Per-definition enablement, managed through the runtime configuration and
    #: the admin API: definition id -> enabled. This is the supported way to
    #: turn a provider on or off. An id without an entry falls back to the
    #: legacy settings group (when one exists) and then to the definition.
    providers: dict[str, bool] = Field(default_factory=dict)

    #: Per-definition endpoint, managed through the runtime configuration:
    #: definition id -> the operator's base URL. Unset means the definition's
    #: endpoint, or the base URL the named settings group holds.
    integration_endpoints: dict[str, str] = Field(default_factory=dict)

    @field_validator("integration_endpoints")
    @classmethod
    def _validate_endpoints(cls, value: dict[str, str]) -> dict[str, str]:
        return {name: normalise_endpoint(url) for name, url in value.items()}

    openai: OpenAISettings = Field(default_factory=OpenAISettings)
    pricing: PricingSettings = Field(default_factory=PricingSettings)

    @field_validator("database_path")
    @classmethod
    def _database_path(cls, value: str) -> str:
        return value.strip()

    @field_validator("artifact_root")
    @classmethod
    def _artifact_root(cls, value: str) -> str:
        value = value.strip()
        if not value:
            raise ValueError("artifact_root must not be empty")
        return value

    @field_validator("capability_public_key_file")
    @classmethod
    def _capability_public_key_file(cls, value: str | None) -> str | None:
        if value is None:
            return None
        value = value.strip()
        return value or None

    @field_validator("auth_bootstrap_token")
    @classmethod
    def _bootstrap_token(cls, value: SecretStr | None) -> SecretStr | None:
        if value is None:
            return None
        token = value.get_secret_value().strip()
        return SecretStr(token) if token else None

    @field_validator("audit_service_url")
    @classmethod
    def _audit_service_url(cls, value: str | None) -> str | None:
        if value is None:
            return None
        trimmed = value.strip()
        if not trimmed:
            return None
        return normalise_endpoint(trimmed)

    @field_validator("audit_service_token")
    @classmethod
    def _audit_service_token(cls, value: SecretStr | None) -> SecretStr | None:
        if value is None:
            return None
        token = value.get_secret_value().strip()
        return SecretStr(token) if token else None

    @field_validator("audit_service_ca_file")
    @classmethod
    def _audit_service_ca_file(cls, value: str | None) -> str | None:
        if value is None:
            return None
        trimmed = value.strip()
        if not trimmed:
            return None
        path = Path(trimmed)
        if not path.is_file():
            raise ValueError(f"audit_service_ca_file does not exist: {trimmed}")
        return str(path)

    @field_validator("log_level")
    @classmethod
    def _log_level(cls, value: str) -> str:
        normalised = value.strip().upper()
        if normalised not in LOG_LEVELS:
            raise ValueError(f"log_level must be one of {sorted(LOG_LEVELS)}")
        return normalised

    @field_validator("log_file", "log_dir")
    @classmethod
    def _optional_log_path(cls, value: str | None) -> str | None:
        if value is None:
            return None
        trimmed = value.strip()
        return trimmed or None

    @field_validator("cors_allowed_origins")
    @classmethod
    def _cors_origins(cls, values: list[str]) -> list[str]:
        return [normalise_cors_origin(value) for value in values]

    @model_validator(mode="after")
    def _validate_tls(self) -> ServiceSettings:
        if (self.audit_service_url is None) != (self.audit_service_token is None):
            raise ValueError(
                "audit_service_url and audit_service_token must be set together"
            )
        if self.audit_service_ca_file is not None and self.audit_service_url is None:
            raise ValueError("audit_service_ca_file requires audit_service_url")
        if (self.tls_certfile is None) != (self.tls_keyfile is None):
            raise ValueError("tls_certfile and tls_keyfile must be set together")
        for name, path in (
            ("tls_certfile", self.tls_certfile),
            ("tls_keyfile", self.tls_keyfile),
        ):
            if path is not None and not path.is_file():
                raise ValueError(f"{name} does not exist: {path}")
        return self

    @classmethod
    def settings_customise_sources(
        cls,
        settings_cls: type[BaseSettings],
        init_settings: PydanticBaseSettingsSource,
        env_settings: PydanticBaseSettingsSource,
        dotenv_settings: PydanticBaseSettingsSource,
        file_secret_settings: PydanticBaseSettingsSource,
    ) -> tuple[PydanticBaseSettingsSource, ...]:
        """Read only bootstrap values from the environment.

        Runtime settings come from SQLite. A value supplied here instead would
        be a silent second source, so the source drops it and
        :func:`check_environment` refuses it at startup.
        """
        return (
            init_settings,
            _FilteredSource(env_settings, _bootstrap_field),
            _FilteredSource(dotenv_settings, _bootstrap_field),
            file_secret_settings,
        )


def _integration_group_prefixes() -> tuple[str, ...]:
    """The environment prefixes the integration settings groups declare."""
    prefixes: list[str] = []
    for field in ServiceSettings.model_fields.values():
        annotation = _unwrap(field.annotation)
        if isinstance(annotation, type) and issubclass(annotation, OpenAISettings):
            prefix = str(annotation.model_config.get("env_prefix", ""))
            if prefix and prefix not in prefixes:
                prefixes.append(prefix)
    return tuple(prefixes)


def check_environment(environ: Mapping[str, str] | None = None) -> None:
    """Refuse an environment variable outside the bootstrap and credential sets.

    The environment carries values needed before the database opens, an API key
    for each adapter settings group, and an API key or token for a definition.
    Every other setting lives in the runtime configuration, so a stray variable
    is an error rather than a silent no-op. A group ``*_TOKEN`` is refused with
    the ``*_API_KEY`` form named, because the group model has one key field.
    """
    source: dict[str, str] = dict(os.environ if environ is None else environ)
    if environ is None:
        # ``.env`` is the deployment's environment file too. A runtime setting
        # there would be ignored by the models, so it must be reported as well.
        for name, value in dotenv_values(".env").items():
            if value is not None and value != "":
                source.setdefault(name, value)
    group_prefixes = _integration_group_prefixes()
    allowed = {f"INFERENCE_{name.upper()}" for name in INFRASTRUCTURE_FIELDS}
    allowed.update(f"{prefix}API_KEY" for prefix in group_prefixes)
    for name in sorted(source):
        if not name.startswith("INFERENCE_") or name in allowed:
            continue
        if name.startswith(INTEGRATION_ENV_PREFIX) and name.endswith(
            ("__API_KEY", "__TOKEN")
        ):
            continue
        for prefix in group_prefixes:
            if name == f"{prefix}TOKEN":
                raise ConfigurationError(
                    f"Environment variable '{name}' is not a group setting; "
                    f"use {prefix}API_KEY for the group credential.",
                    details={"setting": name},
                )
        if name.endswith(INTEGRATION_CREDENTIAL_SUFFIXES):
            raise ConfigurationError(
                f"Environment variable '{name}' is not a credential this build "
                "reads; use INFERENCE_INTEGRATIONS_<ID>__API_KEY for a "
                "definition's key.",
                details={"setting": name},
            )
        raise ConfigurationError(
            f"Environment variable '{name}' is not a bootstrap value or a "
            "credential. Set it in /v1/admin/config instead.",
            details={"setting": name},
        )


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

