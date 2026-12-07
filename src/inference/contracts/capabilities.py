"""Capability contracts.

Capabilities are advertised as an open set of string identifiers rather than a
fixed set of booleans. Adding a capability is additive: providers may advertise
identifiers this service does not know, and consumers must preserve them, so a new
capability does not break the wire contract.
"""

from __future__ import annotations

from collections.abc import Iterable
from enum import Enum

from pydantic import BaseModel, ConfigDict, Field


class Capability(str, Enum):
    """Capability identifiers this service currently understands.

    This enum is deliberately not exhaustive for the wire: values outside it are
    valid and are preserved by :class:`CapabilitySet`.
    """

    TEXT_GENERATION = "text_generation"
    CHAT = "chat"
    STREAMING = "streaming"
    STRUCTURED_OUTPUT = "structured_output"
    TOOL_CALLING = "tool_calling"
    MESSAGE_NAMES = "message_names"
    MODEL_LOADING = "model_loading"
    REASONING = "reasoning"
    LOGPROBS = "logprobs"
    STOP_SEQUENCES = "stop_sequences"
    SEED = "seed"
    TOP_K = "top_k"
    PENALTIES = "penalties"


class Modality(str, Enum):
    """Input or output modalities."""

    TEXT = "text"
    IMAGE = "image"
    AUDIO = "audio"


def _name(capability: Capability | str) -> str:
    return capability.value if isinstance(capability, Capability) else str(capability)


class CapabilitySet(BaseModel):
    """An open set of capability identifiers.

    Defaults claim nothing. Unknown identifiers are kept as-is, so this contract
    is forward-compatible for providers and for client code generation.
    """

    model_config = ConfigDict(extra="forbid")

    values: list[str] = Field(default_factory=list)

    def supports(self, capability: Capability | str) -> bool:
        return _name(capability) in self.values

    def supports_all(self, capabilities: Iterable[Capability | str]) -> bool:
        return all(self.supports(capability) for capability in capabilities)

    def supported(self) -> list[Capability]:
        """Known capabilities present here, in enum order."""
        return [capability for capability in Capability if self.supports(capability)]

    def unknown(self) -> list[str]:
        """Advertised identifiers this service does not understand."""
        known = {capability.value for capability in Capability}
        return [value for value in self.values if value not in known]

    def missing(self, required: Iterable[Capability | str]) -> list[str]:
        """Required identifiers this set does not advertise, without duplicates."""
        missing: list[str] = []
        for capability in required:
            name = _name(capability)
            if not self.supports(name) and name not in missing:
                missing.append(name)
        return missing

    @classmethod
    def of(cls, *capabilities: Capability | str) -> CapabilitySet:
        return cls(values=sorted({_name(capability) for capability in capabilities}))

    @classmethod
    def all_enabled(cls) -> CapabilitySet:
        return cls.of(*Capability)


class ModelCapabilities(CapabilitySet):
    """What one specific model can do, plus its input and output modalities."""

    input_modalities: set[Modality] = Field(default_factory=lambda: {Modality.TEXT})
    output_modalities: set[Modality] = Field(default_factory=lambda: {Modality.TEXT})
    notes: list[str] = Field(default_factory=list)


class ProviderCapabilities(CapabilitySet):
    """What a provider can do in principle, plus its integration traits."""

    discovers_models: bool = False
    reports_hardware: bool = False
    manages_model_lifecycle: bool = False
    max_concurrency: int = Field(default=1, ge=1)
    notes: list[str] = Field(default_factory=list)
