"""Local persistence for runtime configuration and API keys."""

from .config import REDACTED_SECRET, RuntimeConfigStore, redact_runtime_document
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
    "CredentialResolver",
    "CredentialStatus",
    "Database",
    "ResolvedCredential",
    "RuntimeConfigStore",
    "SecretStatus",
    "SecretStore",
    "SecretVault",
    "SecretVaultError",
    "open_secret_vault",
    "redact_runtime_document",
]
