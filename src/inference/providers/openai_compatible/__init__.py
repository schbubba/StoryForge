"""The hosted OpenAI-compatible provider and its factory."""

from __future__ import annotations

from ...configuration.settings import ServiceSettings
from ...monitoring.logging import get_logger
from .adapter import OpenAICompatibleProvider
from .client import OpenAIHTTPClient

logger = get_logger(__name__)

__all__ = ["OpenAICompatibleProvider", "OpenAIHTTPClient", "create_openai_provider"]


def create_openai_provider(settings: ServiceSettings) -> OpenAICompatibleProvider | None:
    """Register the hosted provider only when the operator enabled it."""
    if not settings.openai.enabled:
        logger.info("OpenAI provider disabled by configuration")
        return None
    return OpenAICompatibleProvider(settings.openai)
