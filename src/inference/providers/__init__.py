"""Provider plugins and their registry.

Adding a provider means adding a package here that implements
:class:`~inference.providers.base.InferenceProvider` and a factory function; no
common contract, service or API change is required.
"""

from .airllm import AirLLMProvider, create_airllm_provider
from .base import InferenceProvider, require_parameters_supported
from .colibri import ColibriProvider, create_colibri_provider
from .registry import ProviderRegistry

__all__ = [
    "AirLLMProvider",
    "ColibriProvider",
    "InferenceProvider",
    "ProviderRegistry",
    "create_airllm_provider",
    "create_colibri_provider",
    "require_parameters_supported",
]
