"""Local persistence for runtime configuration and API keys."""

from .config import REDACTED_SECRET, RuntimeConfigStore, redact_runtime_document
from .connections import (
    ConnectionSecretError,
    ConnectionSecretMissingError,
    ConnectionSecretService,
    ConnectionSecretStatus,
    ConnectionSecretUnavailableError,
    ConnectionVerificationUnsupportedError,
    connection_secret_ref,
)
from .credentials import CredentialResolver, CredentialStatus, ResolvedCredential
from .database import Database
from .keys import ApiKeyRecord, ApiKeyStore
from .vault import (
    SecretStatus,
    SecretStore,
    SecretVault,
    SecretVaultError,
    open_secret_vault,
)

__all__ = [
    "REDACTED_SECRET",
    "ApiKeyRecord",
    "ApiKeyStore",
    "ConnectionSecretError",
    "ConnectionSecretMissingError",
    "ConnectionSecretService",
    "ConnectionSecretStatus",
    "ConnectionSecretUnavailableError",
    "ConnectionVerificationUnsupportedError",
    "CredentialResolver",
    "CredentialStatus",
    "Database",
    "ResolvedCredential",
    "RuntimeConfigStore",
    "SecretStatus",
    "SecretStore",
    "SecretVault",
    "SecretVaultError",
    "connection_secret_ref",
    "open_secret_vault",
    "redact_runtime_document",
]
