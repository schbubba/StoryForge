"""The OpenAI-compatible provider and its HTTP client."""

from .adapter import OpenAICompatibleProvider
from .client import OpenAIHTTPClient

__all__ = ["OpenAICompatibleProvider", "OpenAIHTTPClient"]
