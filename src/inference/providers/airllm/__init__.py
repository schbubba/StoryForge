"""AirLLM integration.

AirLLM is a Python library, not an HTTP service. This package contains the only
code that imports it, behind a narrow runtime protocol so the adapter is
testable without a GPU, torch or the library installed.
"""

from .adapter import AirLLMProvider, create_airllm_provider
from .client import AirLLMClient, AirLLMRuntime, GenerationResult

__all__ = [
    "AirLLMClient",
    "AirLLMProvider",
    "AirLLMRuntime",
    "GenerationResult",
    "create_airllm_provider",
]
