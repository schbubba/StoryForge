"""Provider plugins and their registry.

Adding a provider means adding a package here that implements
:class:`~inference.providers.base.InferenceProvider` and a factory function; no
common contract, service or API change is required.
"""

from .airllm import AirLLMProvider, create_airllm_provider
from .base import InferenceProvider, require_parameters_supported
from .colibri import ColibriProvider, create_colibri_provider
from .openai_compatible import OpenAICompatibleProvider, create_openai_provider
from .registry import ProviderRegistry

__all__ = [
    "AirLLMProvider",
    "ColibriProvider",
    "InferenceProvider",
    "OpenAICompatibleProvider",
    "ProviderRegistry",
    "create_airllm_provider",
    "create_colibri_provider",
    "create_openai_provider",
    "require_parameters_supported",
]
