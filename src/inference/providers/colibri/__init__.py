"""Colibri integration: an HTTP adapter for an external ``coli serve`` process."""

from .adapter import ColibriProvider
from .client import ColibriHTTPClient, HTTPResult

__all__ = [
    "ColibriHTTPClient",
    "ColibriProvider",
    "HTTPResult",
]
