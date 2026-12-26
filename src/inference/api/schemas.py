"""API-specific envelopes.

Request bodies and inference payloads are the shared contracts; these models add
only the list/summary envelopes the REST surface needs.
"""

from __future__ import annotations

from datetime import datetime
from typing import TYPE_CHECKING, Any, Literal

from pydantic import Field, field_validator, model_validator

from ..configuration.runtime import INFRASTRUCTURE_FIELDS, unknown_runtime_setting
from ..configuration.settings import (
    OpenAISettings,
    PricingSettings,
    normalise_cors_origin,
)
from ..contracts.diagnostics import ErrorOccurrence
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
    artifact_max_bytes: int = Field(default=67_108_864, ge=1)
    artifact_store_max_bytes: int = Field(default=1_073_741_824, ge=1)
    #: Definition id -> enabled. The supported way to turn a provider on or off;
    #: an id without an entry falls back to its settings group and definition.
    providers: dict[str, bool] = Field(default_factory=dict)
    #: Definition id -> the endpoint the operator chose. Unset means the
    #: definition's endpoint, or the base URL its settings group holds.
    integration_endpoints: dict[str, str] = Field(default_factory=dict)
    openai: OpenAISettings = Field(default_factory=OpenAISettings)
    pricing: PricingSettings = Field(default_factory=PricingSettings)

    @field_validator("cors_allowed_origins")
    @classmethod
    def _cors_origins(cls, values: list[str]) -> list[str]:
        return [normalise_cors_origin(value) for value in values]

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


class PublicConfigFieldView(InferenceBaseModel):
    """One allowed non-secret connection metadata field declared by a definition."""

    name: str
    type: Literal["string", "integer", "number", "boolean"] | None = None
    allowed: list[str] | None = None


class IntegrationConfigView(InferenceBaseModel):
    """One definition's settings as a restart will read them.

    The endpoint follows the runtime document, so a PUT can move it. The rest -
    the adapter, display name and locality - comes from the definition or the
    legacy settings group. A key value is never included, only whether one is set.
    """

    definition_id: str
    adapter: str
    display_name: str
    enabled: bool
    #: The endpoint a restart will use: the operator's entry, the settings
    #: group's base URL, or the definition's own endpoint.
    base_url: str | None = None
    accepts_api_key: bool = False
    api_key_set: bool = False
    api_key_source: Literal["managed", "environment", "unset"] = "unset"
    restart_required: bool = False
    warning: str | None = None
    locality: Locality
    #: The declared health probe, as `<method> <path>`.
    health_route: str = ""
    #: Whether the definition lets an operator replace its endpoint.
    endpoint_configurable: bool = False
    #: True when a successful test describes this endpoint and health route.
    verified: bool = False
    verified_at: datetime | None = None
    #: Allowed non-secret connection metadata fields for this definition.
    public_config: list[PublicConfigFieldView] = Field(default_factory=list)

    @classmethod
    def from_config(
        cls,
        definition: ProviderConfig,
        *,
        enabled: bool | None = None,
        accepts_api_key: bool = False,
        api_key_set: bool | None = None,
        api_key_source: Literal["managed", "environment", "unset"] | None = None,
        restart_required: bool = False,
        warning: str | None = None,
        base_url: str | None = None,
        health_route: str = "",
        endpoint_configurable: bool = False,
        verification=None,
        public_config: list[PublicConfigFieldView] | None = None,
    ) -> IntegrationConfigView:
        """The wire view of one resolved definition. The key value never leaves.

        ``enabled`` and ``api_key_set`` follow the stored document when the
        caller supplies them; otherwise they keep the startup snapshot.
        """
        return cls(
            definition_id=definition.definition_id,
            adapter=definition.adapter,
            display_name=definition.display_name,
            enabled=definition.enabled if enabled is None else enabled,
            base_url=base_url if base_url is not None else definition.base_url,
            accepts_api_key=accepts_api_key,
            api_key_set=(
                definition.api_key is not None
                if api_key_set is None
                else api_key_set
            ),
            api_key_source=(
                ("managed" if definition.api_key is not None else "unset")
                if api_key_source is None
                else api_key_source
            ),
            restart_required=restart_required,
            warning=warning,
            locality=definition.locality,
            health_route=health_route,
            endpoint_configurable=endpoint_configurable,
            verified=verification is not None,
            verified_at=None if verification is None else verification.verified_at,
            public_config=public_config or [],
        )


class MediaIntegrationConfigView(InferenceBaseModel):
    """One keyed media definition's credential status.

    Media definitions are not inference providers, so they stay out of the
    provider settings map and the inference ``integrations`` list. The key value
    is never included, only whether one is set and its source.
    """

    definition_id: str
    adapter: str
    display_name: str
    api_key_set: bool = False
    api_key_source: Literal["managed", "environment", "unset"] = "unset"
    restart_required: bool = False
    warning: str | None = None
    #: Allowed non-secret connection metadata fields for this definition.
    public_config: list[PublicConfigFieldView] = Field(default_factory=list)


class IntegrationCredentialUpdateRequest(InferenceBaseModel):
    """Set or remove one definition credential. The value is write-only."""

    api_key: str | None

    @field_validator("api_key")
    @classmethod
    def _trim_api_key(cls, value: str | None) -> str | None:
        if value is None:
            return None
        trimmed = value.strip()
        if not trimmed:
            raise ValueError("api_key must not be blank")
        return trimmed


class IntegrationCredentialStatusResponse(InferenceBaseModel):
    """Non-secret credential state after an update. It never carries a key."""

    api_key_set: bool
    api_key_source: Literal["managed", "environment", "unset"] = "unset"
    restart_required: bool = False
    warning: str | None = None


class CalendarSecretUpdateRequest(InferenceBaseModel):
    """Set or remove one Google Calendar connection secret bundle."""

    secret: str | None

    @field_validator("secret")
    @classmethod
    def _trim_secret(cls, value: str | None) -> str | None:
        if value is None:
            return None
        trimmed = value.strip()
        if not trimmed:
            raise ValueError("secret must not be blank")
        return trimmed


class CalendarSecretStatusResponse(InferenceBaseModel):
    """Non-secret calendar secret state after an update."""

    secret_set: bool
    removed: bool = False
    restart_required: bool = False
    warning: str | None = None


class CalendarSecretValueResponse(InferenceBaseModel):
    """OAuth secret bundle resolved for the host runtime only."""

    secret: str = Field(repr=False)


class IntegrationSecretUpdateRequest(InferenceBaseModel):
    """Set or remove one Operations integration connection secret."""

    secret: str | None

    @field_validator("secret")
    @classmethod
    def _trim_secret(cls, value: str | None) -> str | None:
        if value is None:
            return None
        trimmed = value.strip()
        if not trimmed:
            raise ValueError("secret must not be blank")
        return trimmed


class IntegrationSecretStatusResponse(InferenceBaseModel):
    """Non-secret Operations integration secret state after an update."""

    secret_set: bool
    removed: bool = False
    restart_required: bool = False
    warning: str | None = None


class IntegrationSecretValueResponse(InferenceBaseModel):
    """Operations integration secret resolved for the host runtime only."""

    secret: str = Field(repr=False)


class RuntimeConfigResponse(InferenceBaseModel):
    config: RuntimeConfig
    redacted_fields: list[str] = Field(default_factory=list)
    restart_required: bool = False
    #: Settings and endpoint verification of every inference definition, as a
    #: restart will read them. None when no catalog was resolved, so an empty
    #: list never stands in for "not known here".
    integrations: list[IntegrationConfigView] | None = None
    #: Credential status of every keyed media definition. Media definitions are
    #: separate from inference providers; no entry ever includes a key value.
    media_integrations: list[MediaIntegrationConfigView] | None = None


class RuntimeConfigUpdateResponse(InferenceBaseModel):
    restart_required: bool = True
    updated_at: datetime


class IntegrationVerificationRequest(InferenceBaseModel):
    """A connection test, optionally against an endpoint not saved yet."""

    #: Unset tests the endpoint the service would use for this definition.
    base_url: str | None = None


class IntegrationVerificationResponse(InferenceBaseModel):
    """The result of one successful health request."""

    definition_id: str
    base_url: str
    health_method: str
    health_path: str
    status_code: int
    latency_ms: float
    verified_at: datetime


class ConnectionVerificationRequest(InferenceBaseModel):
    """Verify one user connection through its definition's health route."""

    service_kind: str = Field(
        pattern=r"^(inference|media):[a-z0-9][a-z0-9-]*$",
        max_length=100,
    )


class ConnectionVerificationResponse(InferenceBaseModel):
    """Non-secret pass/fail summary of one connection health request."""

    service_kind: str
    passed: bool
    status_code: int
    latency_ms: float
    checked_at: datetime
    detail: str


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


class DiagnosticOccurrenceListResponse(InferenceBaseModel):
    """Redacted direct-runtime occurrence page for admin support queries."""

    items: list[ErrorOccurrence] = Field(default_factory=list)
    total: int = 0
    limit: int = 50
    offset: int = 0


class DiagnosticOccurrenceIdsResponse(InferenceBaseModel):
    """Matching direct-runtime occurrence ids for cross-store de-duplication."""

    items: list[str] = Field(default_factory=list)
    total: int = 0


class DiagnosticFingerprintSummary(InferenceBaseModel):
    """One aggregated direct-runtime fingerprint group."""

    fingerprint: str
    fingerprint_version: str
    code: str
    severity: str
    category: str
    message: str
    count: int
    first_seen_at: datetime
    last_seen_at: datetime


class DiagnosticFingerprintListResponse(InferenceBaseModel):
    items: list[DiagnosticFingerprintSummary] = Field(default_factory=list)


class DiagnosticFingerprintQueryRequest(InferenceBaseModel):
    """Filtered runtime fingerprint query with optional id exclusions."""

    since: datetime | None = None
    until: datetime | None = None
    severity: Literal["error", "warning"] | None = None
    category: str | None = Field(default=None, max_length=64)
    boundary: str | None = Field(default=None, max_length=64)
    code: str | None = Field(default=None, max_length=128)
    operation: str | None = Field(default=None, max_length=128)
    run: str | None = Field(default=None, max_length=128)
    step: str | None = Field(default=None, max_length=128)
    attempt: int | None = Field(default=None, ge=0)
    project: str | None = Field(default=None, max_length=128)
    workflow: str | None = Field(default=None, max_length=192)
    provider: str | None = Field(default=None, max_length=128)
    integration: str | None = Field(default=None, max_length=128)
    connection: str | None = Field(default=None, max_length=128)
    fingerprint: str | None = Field(default=None, max_length=128)
    trace: str | None = Field(default=None, max_length=128)
    limit: int = Field(default=50, ge=1, le=500)
    exclude_occurrence_ids: list[str] = Field(default_factory=list, max_length=50_000)


__all__ = [
    "ApiKeyCreateRequest",
    "ApiKeyCreateResponse",
    "ApiKeyListResponse",
    "ApiKeyView",
    "CalendarSecretStatusResponse",
    "CalendarSecretUpdateRequest",
    "CalendarSecretValueResponse",
    "CapabilityReport",
    "ConnectionVerificationRequest",
    "ConnectionVerificationResponse",
    "DiagnosticFingerprintListResponse",
    "DiagnosticFingerprintQueryRequest",
    "DiagnosticFingerprintSummary",
    "DiagnosticOccurrenceIdsResponse",
    "DiagnosticOccurrenceListResponse",
    "IntegrationConfigView",
    "IntegrationCredentialStatusResponse",
    "IntegrationCredentialUpdateRequest",
    "IntegrationSecretStatusResponse",
    "IntegrationSecretUpdateRequest",
    "IntegrationSecretValueResponse",
    "IntegrationVerificationRequest",
    "IntegrationVerificationResponse",
    "MediaIntegrationConfigView",
    "ModelListResponse",
    "PrincipalResponse",
    "ProviderHealthEntry",
    "PublicConfigFieldView",
    "ProviderListResponse",
    "RuntimeConfig",
    "RuntimeConfigResponse",
    "RuntimeConfigUpdateResponse",
    "REDACTED_SECRET",
    "ServiceHealthResponse",
]
