"""Environment-only configuration for the MCP stdio gateway."""

from __future__ import annotations

import ipaddress
import math
import os
from collections.abc import Mapping
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import urlsplit, urlunsplit

HOST_URL_ENV = "STORYFORGE_MCP_HOST_URL"
TOKEN_ENV = "STORYFORGE_MCP_TOKEN"
BRIDGE_SECRET_ENV = "STORYFORGE_MCP_BRIDGE_SECRET"
CA_BUNDLE_ENV = "STORYFORGE_MCP_CA_BUNDLE"
MAX_ARTIFACT_BYTES_ENV = "STORYFORGE_MCP_MAX_ARTIFACT_BYTES"
REQUEST_TIMEOUT_ENV = "STORYFORGE_MCP_REQUEST_TIMEOUT_SECONDS"
ARTIFACT_TIMEOUT_ENV = "STORYFORGE_MCP_ARTIFACT_TIMEOUT_SECONDS"

DEFAULT_HOST_URL = "http://127.0.0.1:5180"
DEFAULT_MAX_ARTIFACT_BYTES = 10 * 1024 * 1024
DEFAULT_REQUEST_TIMEOUT_SECONDS = 30.0
DEFAULT_ARTIFACT_TIMEOUT_SECONDS = 60.0


class McpConfigurationError(ValueError):
    """Raised when the gateway environment is unsafe or incomplete."""


@dataclass(frozen=True)
class McpSettings:
    host_url: str
    token: str | None
    ca_bundle: Path | None
    max_artifact_bytes: int
    request_timeout_seconds: float
    artifact_timeout_seconds: float


def _is_loopback(host: str | None) -> bool:
    if not host:
        return False
    if host.lower().rstrip(".") == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def _normalise_host_url(raw_value: str) -> tuple[str, bool]:
    raw = raw_value.strip()
    if not raw:
        raise McpConfigurationError(f"{HOST_URL_ENV} must not be empty.")
    try:
        parsed = urlsplit(raw)
        port = parsed.port
    except ValueError:
        raise McpConfigurationError(
            f"{HOST_URL_ENV} must be an absolute http:// or https:// URL."
        ) from None
    if parsed.scheme not in ("http", "https"):
        raise McpConfigurationError(f"{HOST_URL_ENV} must be an absolute http:// or https:// URL.")
    if not parsed.netloc or not parsed.hostname:
        raise McpConfigurationError(
            f"{HOST_URL_ENV} must be an absolute http:// or https:// URL with a host."
        )
    if parsed.username is not None or parsed.password is not None:
        raise McpConfigurationError(f"{HOST_URL_ENV} must not contain credentials.")
    if parsed.query or parsed.fragment:
        raise McpConfigurationError(f"{HOST_URL_ENV} must not contain a query or fragment.")
    if port is not None and not 1 <= port <= 65535:
        raise McpConfigurationError(f"{HOST_URL_ENV} has an invalid port.")
    path = parsed.path.rstrip("/")
    if "\\" in path or any(part == ".." for part in path.split("/")):
        raise McpConfigurationError(f"{HOST_URL_ENV} has an invalid path.")
    base = urlunsplit((parsed.scheme, parsed.netloc, path, "", ""))
    return base, _is_loopback(parsed.hostname)


def _positive_float(source: Mapping[str, str], name: str, default: float) -> float:
    raw = source.get(name)
    if raw is None or not raw.strip():
        return default
    try:
        value = float(raw.strip())
    except ValueError:
        raise McpConfigurationError(f"{name} must be a positive number.") from None
    if not math.isfinite(value) or value <= 0:
        raise McpConfigurationError(f"{name} must be a positive number.")
    return value


def _positive_int(source: Mapping[str, str], name: str, default: int) -> int:
    raw = source.get(name)
    if raw is None or not raw.strip():
        return default
    try:
        value = int(raw.strip())
    except ValueError:
        raise McpConfigurationError(f"{name} must be a positive integer.") from None
    if value <= 0:
        raise McpConfigurationError(f"{name} must be a positive integer.")
    return value


def _read_ca_bundle(source: Mapping[str, str]) -> Path | None:
    raw = source.get(CA_BUNDLE_ENV)
    if raw is None or not raw.strip():
        return None
    path = Path(raw.strip()).expanduser()
    try:
        if not path.is_file():
            raise OSError("not a file")
        with path.open("rb") as stream:
            stream.read(1)
    except OSError:
        raise McpConfigurationError(
            f"{CA_BUNDLE_ENV} must name a readable certificate file."
        ) from None
    return path


def _load_settings(source: Mapping[str, str], *, require_token: bool) -> McpSettings:
    host_url, loopback = _normalise_host_url(source.get(HOST_URL_ENV, DEFAULT_HOST_URL))

    raw_token = source.get(TOKEN_ENV)
    token = raw_token.strip() if raw_token is not None else None
    if token == "":
        token = None
    if token is not None and (
        len(token) > 4096
        or any(character.isspace() or not character.isprintable() for character in token)
    ):
        raise McpConfigurationError(f"{TOKEN_ENV} contains invalid characters.")
    if not require_token:
        token = None

    scheme = urlsplit(host_url).scheme
    if scheme == "http" and not loopback:
        raise McpConfigurationError(f"{HOST_URL_ENV} must use https unless the host is loopback.")
    if require_token and token is None and (scheme != "http" or not loopback):
        raise McpConfigurationError(
            f"{TOKEN_ENV} is required for Network mode and non-loopback hosts."
        )

    return McpSettings(
        host_url=host_url,
        token=token,
        ca_bundle=_read_ca_bundle(source),
        max_artifact_bytes=_positive_int(
            source, MAX_ARTIFACT_BYTES_ENV, DEFAULT_MAX_ARTIFACT_BYTES
        ),
        request_timeout_seconds=_positive_float(
            source, REQUEST_TIMEOUT_ENV, DEFAULT_REQUEST_TIMEOUT_SECONDS
        ),
        artifact_timeout_seconds=_positive_float(
            source, ARTIFACT_TIMEOUT_ENV, DEFAULT_ARTIFACT_TIMEOUT_SECONDS
        ),
    )


def load_settings(environ: Mapping[str, str] | None = None) -> McpSettings:
    """Read and validate stdio gateway settings from environment variables only."""
    source = os.environ if environ is None else environ
    return _load_settings(source, require_token=True)


def load_bridge_settings(environ: Mapping[str, str] | None = None) -> McpSettings:
    """Read bridge base settings. The per-request delegation token is added later."""
    source = os.environ if environ is None else environ
    return _load_settings(source, require_token=False)


def load_bridge_secret(environ: Mapping[str, str] | None = None) -> str:
    """Read the required loopback bridge secret without echoing it."""
    source = os.environ if environ is None else environ
    raw = source.get(BRIDGE_SECRET_ENV)
    secret = raw.strip() if raw is not None else ""
    if not secret:
        raise McpConfigurationError(f"{BRIDGE_SECRET_ENV} is required in bridge mode.")
    if len(secret) > 4096 or any(
        character.isspace() or not character.isprintable() for character in secret
    ):
        raise McpConfigurationError(f"{BRIDGE_SECRET_ENV} contains invalid characters.")
    return secret
