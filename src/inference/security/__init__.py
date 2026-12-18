"""Request authentication.

Authentication is opt-in. When it is disabled every request is anonymous and
keeps the full scope set, preserving the original loopback behaviour. When it is
enabled a Bearer token is resolved to a stored key and checked against the scope
the route requires.
"""

from __future__ import annotations

import hmac
from dataclasses import dataclass

from ..contracts.exceptions import (
    AuthenticationRequiredError,
    ConfigurationError,
    PermissionDeniedError,
)
from ..storage.keys import ApiKeyStore, ApiScope


@dataclass(frozen=True, slots=True)
class Principal:
    key_id: str | None
    name: str
    scopes: frozenset[ApiScope]
    anonymous: bool = False


ANONYMOUS = Principal(
    key_id=None,
    name="anonymous",
    scopes=frozenset(ApiScope),
    anonymous=True,
)


class AuthService:
    def __init__(self, store: ApiKeyStore, *, enabled: bool) -> None:
        self._store = store
        self.enabled = enabled

    def ensure_bootstrap(self, token: str | None) -> None:
        """Create the first admin key or fail with an actionable message."""
        if not self.enabled:
            return
        if self._store.count() > 0:
            return
        if not token:
            raise ConfigurationError(
                "Authentication is enabled but no API key exists. Set "
                "INFERENCE_AUTH_BOOTSTRAP_TOKEN for the first start, then create "
                "further keys through /v1/admin/keys.",
                details={"setting": "auth_bootstrap_token"},
            )
        self._store.bootstrap(token)

    def identify(self, token: str | None) -> Principal | None:
        """Resolve a valid API key without checking a scope."""
        if not self.enabled or not token:
            return None
        record = self._store.authenticate(token)
        if record is None:
            return None
        return Principal(
            key_id=record.key_id,
            name=record.name,
            scopes=record.scopes,
        )

    def authorize(self, token: str | None, required: ApiScope) -> Principal:
        if not self.enabled:
            return ANONYMOUS
        if not token:
            raise AuthenticationRequiredError("An API key is required")
        record = self._store.authenticate(token)
        if record is None:
            # Do not distinguish malformed, unknown and revoked tokens.
            raise AuthenticationRequiredError("The API key is not valid")
        if not record.allows(required):
            raise PermissionDeniedError(
                f"The API key does not grant the {required.value} scope"
            )
        return Principal(
            key_id=record.key_id,
            name=record.name,
            scopes=record.scopes,
        )

    @staticmethod
    def tokens_match(left: str, right: str) -> bool:
        return hmac.compare_digest(left, right)


__all__ = ["ANONYMOUS", "AuthService", "Principal"]
