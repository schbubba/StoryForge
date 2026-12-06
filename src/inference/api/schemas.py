"""API-specific envelopes.

Request bodies and inference payloads are the shared contracts; these models add
only the list/summary envelopes the REST surface needs.
"""

from __future__ import annotations

from datetime import datetime
from typing import Any

from pydantic import Field

from ..contracts.models import (
    HealthReport,
    HealthStatus,
    InferenceBaseModel,
    ModelInfo,
    ProviderInfo,
    ProviderStatus,
    utc_now,
)
from ..contracts.responses import CapabilityReport  # noqa: F401 - re-exported for clarity
from ..contracts.version import CONTRACT_VERSION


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
    timestamp: datetime = Field(default_factory=utc_now)
    providers: list[ProviderHealthEntry] = Field(default_factory=list)
    details: dict[str, Any] = Field(default_factory=dict)


__all__ = [
    "CapabilityReport",
    "ModelListResponse",
    "ProviderHealthEntry",
    "ProviderListResponse",
    "ServiceHealthResponse",
]
