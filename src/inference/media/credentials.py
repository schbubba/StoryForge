"""Credential status for media definitions, without returning a key."""

from __future__ import annotations

from collections.abc import Mapping
from dataclasses import dataclass

from ..integrations.definition import IntegrationDefinition
from ..storage.credentials import (
    CredentialResolver,
    both_sources_warning,
    definition_environment_key,
)
from ..storage.vault import CredentialSource, SecretStore
from .hosted import DEEPGRAM_DEFINITION_ID, deepgram_credential
from .rest import rest_credential

__all__ = [
    "CredentialSource",
    "MediaCredentialStatus",
    "media_credential_status",
]


@dataclass(frozen=True, slots=True)
class MediaCredentialStatus:
    """Whether one media definition has a credential, and where it comes from."""

    api_key_set: bool
    api_key_source: CredentialSource = "unset"
    warning: str | None = None


def media_credential_status(
    definition: IntegrationDefinition,
    *,
    environ: Mapping[str, str] | None = None,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
) -> MediaCredentialStatus:
    """Read the same credential the media engine would use, never its value."""
    resolver = credential_resolver or CredentialResolver(secret_store)
    if definition.id == DEEPGRAM_DEFINITION_ID:
        credential = deepgram_credential(
            environ=environ,
            credential_resolver=resolver,
        )
        return MediaCredentialStatus(
            api_key_set=credential.api_key is not None,
            api_key_source=credential.source,
            warning=(both_sources_warning() if credential.ignored_environment else None),
        )
    if definition.adapter == "rest":
        credential = rest_credential(
            definition,
            environ=environ,
            credential_resolver=resolver,
        )
        return MediaCredentialStatus(
            api_key_set=credential.api_key is not None,
            api_key_source=credential.source,
            warning=(both_sources_warning() if credential.ignored_environment else None),
        )
    environment_key = definition_environment_key(definition.id, environ=environ)
    resolved = resolver.resolve(definition.id, environment_key)
    return MediaCredentialStatus(
        api_key_set=resolved.api_key is not None,
        api_key_source=resolved.source,
        warning=(both_sources_warning() if resolved.ignored_environment else None),
    )
