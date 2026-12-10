"""API-specific envelopes.

Request bodies and inference payloads are the shared contracts; these models add
only the list/summary envelopes the REST surface needs.
"""

from __future__ import annotations

from datetime import datetime
from typing import TYPE_CHECKING, Any

from pydantic import Field, field_validator, model_validator

from ..configuration.runtime import INFRASTRUCTURE_FIELDS, unknown_runtime_setting
from ..configuration.settings import ColibriSettings, OpenAISettings, PricingSettings
from ..contracts.models import (
    HealthReport,
    HealthStatus,
    InferenceBaseModel,
    Locality,
    ModelInfo,
    ProviderInfo,
    ProviderStatus,
    utc_now,
)
from ..contracts.responses import CapabilityReport  # noqa: F401 - re-exported for clarity
from ..contracts.version import CONTRACT_VERSION

if TYPE_CHECKING:
    from ..providers.registration import ProviderConfig
from ..storage.config import REDACTED_SECRET
from ..storage.keys import ApiScope


class ProviderListResponse(InferenceBaseModel):
    providers: list[ProviderInfo] = Field(default_factory=list)


class ModelListResponse(InferenceBaseModel):
    models: list[ModelInfo] = Field(default_factory=list)
    count: int = 0


class ProviderHealthEntry(InferenceBaseModel):
    provider_id: str
    display_name: str
    status: ProviderStatus
    health: HealthReport


class ServiceHealthResponse(InferenceBaseModel):
    status: HealthStatus
    service: str
    version: str
    #: Wire contract the client must speak, independent of the build version.
    contract_version: str = CONTRACT_VERSION
    #: Content hash of the shipped integration catalog loaded at startup.
    catalog_hash: str
    timestamp: datetime = Field(default_factory=utc_now)
    providers: list[ProviderHealthEntry] = Field(default_factory=list)
    details: dict[str, Any] = Field(default_factory=dict)


class RuntimeConfig(InferenceBaseModel):
    """The subset of settings persisted in SQLite and editable by an admin."""

    service_name: str = Field(default="python-inference", min_length=1)
    cors_allowed_origins: list[str] = Field(default_factory=list)
    model_cache_ttl_seconds: float = Field(default=30.0, ge=0)
    #: Opt-in: on-demand loading can download multi-gigabyte model weights.
    auto_load_models: bool = False
    provider_health_cache_seconds: float = Field(default=2.0, ge=0)
    expose_metrics: bool = True
    admission_queue_depth: int = Field(default=2, ge=0)
    admission_wait_seconds: float = Field(default=5.0, gt=0)
    admission_retry_after_seconds: float = Field(default=5.0, gt=0)
    max_request_bytes: int = Field(default=1_048_576, ge=1)
    #: Definition id -> enabled. The supported way to turn a provider on or off;
    #: an id without an entry falls back to its settings group and definition.
    providers: dict[str, bool] = Field(default_factory=dict)
    colibri: ColibriSettings = Field(default_factory=ColibriSettings)
    openai: OpenAISettings = Field(default_factory=OpenAISettings)
    pricing: PricingSettings = Field(default_factory=PricingSettings)

    @model_validator(mode="before")
    @classmethod
    def _reject_unknown_settings(cls, value: Any) -> Any:
        # The provider sections ignore unknown environment variables, so the body
        # is checked here where every key the client sent is still visible.
        if isinstance(value, dict):
            unknown = unknown_runtime_setting(value)
            if unknown is not None:
                raise ValueError(f"unknown setting: {unknown}")
        return value

    @classmethod
    def from_settings(cls, settings) -> RuntimeConfig:
        return cls.model_validate(
            settings.model_dump(mode="json", exclude=set(INFRASTRUCTURE_FIELDS))
        )


class IntegrationConfigView(InferenceBaseModel):
    """One definition's resolved settings, as the environment supplied them.

    Read-only: these values come from the environment and the definition, so a
    PUT cannot change them. A key value is never included, only whether one is set.
    """

    definition_id: str
    adapter: str
    display_name: str
    enabled: bool
    base_url: str | None = None
    api_key_set: bool = False
    locality: Locality

    @classmethod
    def from_config(cls, definition: ProviderConfig) -> IntegrationConfigView:
        """The wire view of one resolved definition. The key value never leaves."""
        return cls(
            definition_id=definition.definition_id,
            adapter=definition.adapter,
            display_name=definition.display_name,
            enabled=definition.enabled,
            base_url=definition.base_url,
            api_key_set=definition.api_key is not None,
            locality=definition.locality,
        )


class RuntimeConfigResponse(InferenceBaseModel):
    config: RuntimeConfig
    redacted_fields: list[str] = Field(default_factory=list)
    restart_required: bool = False
    #: Read-only, environment-only settings of every inference definition, as
    #: resolved at startup. None when no catalog was resolved, so an empty list
    #: never stands in for "not known here".
    integrations: list[IntegrationConfigView] | None = None


class RuntimeConfigUpdateResponse(InferenceBaseModel):
    restart_required: bool = True
    updated_at: datetime


class ApiKeyView(InferenceBaseModel):
    key_id: str
    name: str
    scopes: list[ApiScope]
    created_at: datetime
    last_used_at: datetime | None = None
    revoked_at: datetime | None = None


class ApiKeyListResponse(InferenceBaseModel):
    keys: list[ApiKeyView] = Field(default_factory=list)


class ApiKeyCreateRequest(InferenceBaseModel):
    name: str = Field(min_length=1, max_length=100)
    scopes: list[ApiScope] = Field(min_length=1)

    @field_validator("name", mode="before")
    @classmethod
    def _trim_name(cls, value: object) -> object:
        # Trim before the length rules, so surrounding space neither passes as a
        # name nor counts against the 100-character limit.
        if isinstance(value, str):
            value = value.strip()
            if not value:
                raise ValueError("API key name must not be blank")
        return value


class ApiKeyCreateResponse(ApiKeyView):
    #: Returned exactly once. It cannot be retrieved again.
    token: str


class PrincipalResponse(InferenceBaseModel):
    key_id: str | None = None
    name: str
    scopes: list[ApiScope]
    anonymous: bool = False


__all__ = [
    "ApiKeyCreateRequest",
    "ApiKeyCreateResponse",
    "ApiKeyListResponse",
    "ApiKeyView",
    "CapabilityReport",
    "IntegrationConfigView",
    "ModelListResponse",
    "PrincipalResponse",
    "ProviderHealthEntry",
    "ProviderListResponse",
    "RuntimeConfig",
    "RuntimeConfigResponse",
    "RuntimeConfigUpdateResponse",
    "REDACTED_SECRET",
    "ServiceHealthResponse",
]
