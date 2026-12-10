"""Environment-driven configuration.

No machine paths, GPU indices or API addresses are hardcoded. Everything that
differs between machines is read from the environment (or a ``.env`` file):

    INFERENCE_HOST / INFERENCE_PORT / INFERENCE_LOG_LEVEL
    INFERENCE_AIRLLM_ENABLED / INFERENCE_AIRLLM_MODELS (JSON array) / ...
    INFERENCE_COLIBRI_ENABLED / INFERENCE_COLIBRI_BASE_URL / INFERENCE_COLIBRI_API_KEY
    INFERENCE_OPENAI_ENABLED / INFERENCE_OPENAI_API_KEY
"""

from __future__ import annotations

import ipaddress
import os
from collections.abc import Mapping
from typing import Literal
from urllib.parse import urlsplit

from pydantic import (
    BaseModel,
    ConfigDict,
    Field,
    SecretStr,
    ValidationError,
    field_validator,
    model_validator,
)
from pydantic_settings import BaseSettings, SettingsConfigDict

from ..contracts.exceptions import ConfigurationError
from ..contracts.models import Locality


class AirLLMModelConfig(BaseModel):
    """One AirLLM-loadable model.

    AirLLM has no model registry: models are Hugging Face repository ids or
    local checkpoint paths. The catalogue is therefore explicit configuration,
    and this service does not pretend to discover models the library cannot
    enumerate.
    """

    model_id: str = Field(min_length=1)
    #: Hugging Face repo id (e.g. ``Qwen/Qwen3-32B``) or a local checkpoint path.
    reference: str = Field(min_length=1)
    display_name: str | None = None
    context_window: int = Field(default=512, ge=1)
    max_output_tokens: int = Field(default=256, ge=1)
    parameter_count: int | None = Field(default=None, ge=0)
    quantization: str | None = None
    memory_requirement_bytes: int | None = Field(default=None, ge=0)
    supports_chat: bool = True
    metadata: dict[str, str] = Field(default_factory=dict)


class AirLLMSettings(BaseSettings):
    model_config = SettingsConfigDict(
        env_prefix="INFERENCE_AIRLLM_",
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    enabled: bool = True
    models: list[AirLLMModelConfig] = Field(default_factory=list)
    #: Torch device string. Unset lets AirLLM pick the best available device.
    device: str | None = None
    #: ``None``, ``4bit`` or ``8bit``.
    compression: str | None = None
    #: Directory for layer shards. Unset uses AirLLM's own cache location.
    layer_shards_path: str | None = None
    hf_token: str | None = None
    generation_timeout_seconds: float = Field(default=600.0, gt=0)
    load_timeout_seconds: float = Field(default=900.0, gt=0)

    @field_validator("compression")
    @classmethod
    def _compression(cls, value: str | None) -> str | None:
        if value is None or value == "":
            return None
        normalised = value.strip().lower()
        if normalised not in {"4bit", "8bit"}:
            raise ValueError("compression must be '4bit', '8bit' or unset")
        return normalised

    @model_validator(mode="after")
    def _unique_models(self) -> AirLLMSettings:
        seen: set[str] = set()
        for model in self.models:
            if model.model_id in seen:
                raise ValueError(f"duplicate AirLLM model_id: {model.model_id}")
            seen.add(model.model_id)
        return self


class IntegrationOverride(BaseModel):
    """Runtime values for one catalog definition.

    Read from ``INFERENCE_INTEGRATIONS_<ID>__*``. Every field is optional: an
    unset value falls back to the legacy settings group (when the definition id
    has one) or to the definition itself. The block covers the common provider
    values; adapter tuning stays in the legacy group.
    """

    model_config = ConfigDict(extra="forbid", frozen=True)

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


class OpenAISettings(BaseSettings):
    """A hosted or local OpenAI-compatible endpoint. Off by default."""

    # The provider is remote, metered and sends its key to a third party, so an
    # operator opts in. The default endpoint is OpenAI itself; a compatible
    # server only needs its own base_url. A loopback endpoint may use http and
    # needs no key, which is how a local server such as LM Studio is reached.

    model_config = SettingsConfigDict(
        env_prefix="INFERENCE_OPENAI_",
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    enabled: bool = False
    #: Where the provider runs. Explicit deployment posture, never inferred from
    #: the URL: a tunnel can point at localhost and a LAN address can still be
    #: local. Set it to ``local`` for a server on this machine.
    locality: Locality = Locality.CLOUD
    #: Includes the API version segment, e.g. https://api.openai.com/v1.
    base_url: str = "https://api.openai.com/v1"
    api_key: str | None = None
    display_name: str = "OpenAI"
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
    #: Per-model capability gating. Off: every model behind this adapter speaks
    #: the whole chat contract, which is what a hosted API offers. On: a model
    #: claims the base set plus only the optional features its pattern matches,
    #: which is what an engine with several builds needs.
    per_model_capabilities: bool = False
    #: fnmatch patterns per optional feature, read only when
    #: ``per_model_capabilities`` is on.
    tool_capable_models: list[str] = Field(default_factory=list)
    stop_sequence_capable_models: list[str] = Field(default_factory=list)
    structured_output_capable_models: list[str] = Field(default_factory=list)
    reasoning_capable_models: list[str] = Field(default_factory=list)
    logprob_capable_models: list[str] = Field(default_factory=list)
    message_name_capable_models: list[str] = Field(default_factory=list)
    #: The request field that carries the output token cap. OpenAI moved to
    #: ``max_completion_tokens``; an older compatible server keeps ``max_tokens``.
    max_tokens_field: Literal["max_completion_tokens", "max_tokens"] = (
        "max_completion_tokens"
    )
    #: Whether a schema response format is verified. When false, a
    #: ``json_schema`` request is refused instead of being sent.
    json_schema_supported: bool = True
    #: Whether a 503 on the health route means "between states" (degraded)
    #: rather than "gone" (unhealthy).
    degraded_on_503: bool = False
    #: fnmatch patterns for catalogue entries that are not chat models. OpenAI's
    #: model list includes embeddings, audio, image and moderation models, which
    #: this chat contract cannot use.
    excluded_model_patterns: list[str] = Field(
        default_factory=lambda: [
            "*embedding*",
            "*moderation*",
            "*whisper*",
            "*transcribe*",
            "*tts*",
            "*dall-e*",
            "*gpt-image*",
            "*realtime*",
            "*computer-use*",
            "*sora*",
            "*diarize*",
            "*codex*",
            "*deep-research*",
            "*-pro",
            "gpt-*instruct*",
            "davinci*",
            "babbage*",
        ]
    )

    @field_validator("base_url")
    @classmethod
    def _validate_url(cls, value: str) -> str:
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

    # Every value overridden below is a fact about the engine, not a branch in
    # the code: only some of its models carry the optional chat features, it
    # caps output with ``max_tokens``, it does not verify a JSON schema, and a
    # 503 from its health route means it is restarting.

    model_config = SettingsConfigDict(
        env_prefix="INFERENCE_COLIBRI_",
        env_file=".env",
        env_file_encoding="utf-8",
        extra="ignore",
    )

    enabled: bool = True
    #: Root URL of ``coli serve``, e.g. http://127.0.0.1:8000. The definition's
    #: routes carry ``v1`` themselves, so the root is the address to use.
    base_url: str | None = None
    display_name: str = "Colibri"
    #: Explicit deployment posture, never inferred from base_url. A tunnel can
    #: point at localhost and a LAN address can still be local.
    locality: Locality = Locality.LOCAL
    #: Health probes must not inherit the long inference timeout.
    health_timeout_seconds: float = Field(default=2.0, gt=0)
    #: Model-list/metadata requests (including startup discovery) are bounded too.
    discovery_timeout_seconds: float = Field(default=5.0, gt=0)
    connect_timeout_seconds: float = Field(default=5.0, gt=0)
    max_concurrency: int = Field(default=1, ge=1)
    #: The engine serves only the models it was started with, all of them chat
    #: models, so nothing needs hiding.
    excluded_model_patterns: list[str] = Field(default_factory=list)
    #: Optional engine features are claimed per model, never globally: support
    #: depends on the engine build and the model's chat template, and a wrong
    #: claim turns into a request the engine silently ignores.
    per_model_capabilities: bool = True
    max_tokens_field: Literal["max_completion_tokens", "max_tokens"] = "max_tokens"
    json_schema_supported: bool = False
    degraded_on_503: bool = True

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
    #: Loading a NOT_LOADED model can download multi-gigabyte weights: an AirLLM
    #: model is fetched from Hugging Face when it is first loaded. The service
    #: therefore never loads on a request's behalf unless the operator opts in.
    #: Prefetch with ``scripts/engines.py install <engine> --download-models`` or
    #: warm one model through the explicit load endpoint instead.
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

    airllm: AirLLMSettings = Field(default_factory=AirLLMSettings)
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

