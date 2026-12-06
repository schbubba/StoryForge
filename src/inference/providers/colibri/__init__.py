"""Colibri integration: an HTTP adapter for an external ``coli serve`` process."""

from .adapter import ColibriProvider, create_colibri_provider
from .client import ColibriHTTPClient, HTTPResult

__all__ = [
    "ColibriHTTPClient",
    "ColibriProvider",
    "HTTPResult",
    "create_colibri_provider",
]
