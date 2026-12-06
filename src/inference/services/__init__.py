"""Services that compose providers into a coherent inference capability."""

from .capability_service import CapabilityService
from .container import ServiceContainer, build_container
from .inference_service import InferenceService, required_capabilities
from .model_registry import ModelRegistry
from .model_selection import ModelSelectionService, SelectionCandidate
from .provider_discovery import ProviderDiscoveryService

__all__ = [
    "CapabilityService",
    "InferenceService",
    "ModelRegistry",
    "ModelSelectionService",
    "ProviderDiscoveryService",
    "SelectionCandidate",
    "ServiceContainer",
    "build_container",
    "required_capabilities",
]
