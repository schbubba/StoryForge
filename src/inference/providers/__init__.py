"""Provider plugins and their registry.

Adding a provider means adding a package here that implements
:class:`~inference.providers.base.InferenceProvider`, a factory in
``registration.py`` and a definition in the integration catalog. The catalog is
the only registration path: a provider that no definition names is never built.
"""

from .airllm import AirLLMProvider
from .base import InferenceProvider, require_parameters_supported
from .colibri import ColibriProvider
from .openai_compatible import OpenAICompatibleProvider
from .registry import ProviderRegistry

__all__ = [
    "AirLLMProvider",
    "ColibriProvider",
    "InferenceProvider",
    "OpenAICompatibleProvider",
    "ProviderRegistry",
    "require_parameters_supported",
]
