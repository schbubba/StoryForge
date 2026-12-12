"""CORS middleware whose allow-list comes from the live application settings.

Starlette's middleware is built before the lifespan runs, while the persisted
configuration is loaded during startup. Reading the allow-list per request lets
the database-backed value take effect without a second application instance.
"""

from __future__ import annotations

from collections.abc import Callable

from starlette.middleware.cors import CORSMiddleware
from starlette.types import ASGIApp

from ..configuration.settings import ServiceSettings, normalise_cors_origin


class RuntimeCORSMiddleware(CORSMiddleware):
    def __init__(
        self,
        app: ASGIApp,
        *,
        settings_provider: Callable[[], ServiceSettings],
    ) -> None:
        super().__init__(
            app,
            allow_origins=[],
            allow_methods=["GET", "POST", "PUT", "DELETE", "OPTIONS"],
            allow_headers=["*"],
        )
        self._settings_provider = settings_provider

    def is_allowed_origin(self, origin: str) -> bool:
        try:
            candidate = normalise_cors_origin(origin)
        except ValueError:
            return False
        return candidate in self._settings_provider().cors_allowed_origins


__all__ = ["RuntimeCORSMiddleware"]
