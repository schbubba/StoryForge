"""Credential status for media definitions, without returning a key."""

from __future__ import annotations

from collections.abc import Mapping
from dataclasses import dataclass
from typing import Literal

from ..configuration.settings import read_integration_override
from ..integrations.definition import IntegrationDefinition
from .hosted import DEEPGRAM_DEFINITION_ID, deepgram_credential
from .rest import rest_api_key

CredentialSource = Literal["managed", "environment", "unset"]


@dataclass(frozen=True, slots=True)
class MediaCredentialStatus:
    """Whether one media definition has a credential, and where it comes from."""

    api_key_set: bool
    api_key_source: CredentialSource = "unset"


def media_credential_status(
    definition: IntegrationDefinition,
    *,
    environ: Mapping[str, str] | None = None,
) -> MediaCredentialStatus:
    """Read the same credential the media engine would use, never its value."""
    if definition.id == DEEPGRAM_DEFINITION_ID:
        credential = deepgram_credential(environ=environ)
        return MediaCredentialStatus(
            api_key_set=credential.api_key is not None,
            api_key_source=credential.source,
        )
    if definition.adapter == "rest":
        present = rest_api_key(definition, environ=environ) is not None
    else:
        override = read_integration_override(definition.id, environ=environ)
        present = override.api_key is not None
    return MediaCredentialStatus(
        api_key_set=present,
        api_key_source="environment" if present else "unset",
    )


__all__ = [
    "CredentialSource",
    "MediaCredentialStatus",
    "media_credential_status",
]
