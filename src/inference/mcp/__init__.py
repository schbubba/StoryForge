"""Inbound MCP stdio gateway for StoryForge.

The gateway is an optional process that translates MCP calls into existing
StoryForge host API requests. It owns no workflow catalog, run state, database,
or credential.
"""

from __future__ import annotations

from .configuration import (
    McpConfigurationError,
    McpSettings,
    load_settings,
)

__all__ = ["McpConfigurationError", "McpSettings", "load_settings"]
