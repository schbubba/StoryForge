"""Loopback and bind safety rules for the inference service.

The service is a loopback sidecar by default. These rules decide whether a bind
address or request peer is provably local, and refuse a network bind without
authentication and TLS.
"""

from __future__ import annotations

import ipaddress
from urllib.parse import urlsplit

from ..configuration.settings import ServiceSettings
from ..contracts.exceptions import ConfigurationError

#: Values that keep the service a loopback sidecar. Anything else is a network
#: service, which must not run without authentication.
LOOPBACK_HOSTS = frozenset({"127.0.0.1", "::1", "localhost"})


def require_authenticated_bind(settings: ServiceSettings) -> None:
    """Refuse an unsafe network bind.

    A non-loopback bind needs authentication, and the bearer token needs TLS in
    transit. TLS may terminate here or at a named proxy. The bind address is
    environment-only configuration, so this runs at startup, not per request.
    """
    if is_loopback_bind(settings.host):
        return
    if not settings.auth_enabled:
        raise ConfigurationError(
            f"Binding to {settings.host} is a network service and requires "
            "authentication. Set INFERENCE_AUTH_ENABLED=true with an "
            "INFERENCE_AUTH_BOOTSTRAP_TOKEN, or bind to 127.0.0.1.",
            details={
                "setting": "host",
                "environment_variable": "INFERENCE_AUTH_ENABLED",
            },
        )
    if settings.tls_certfile is not None and settings.tls_keyfile is not None:
        return
    if settings.trust_proxy_tls:
        return
    raise ConfigurationError(
        f"Binding to {settings.host} sends bearer keys and prompts in clear "
        "text without TLS. Set INFERENCE_TLS_CERTFILE and "
        "INFERENCE_TLS_KEYFILE, set INFERENCE_TRUST_PROXY_TLS=true for a "
        "TLS-terminating proxy, or bind to 127.0.0.1.",
        details={
            "setting": "host",
            "environment_variable": "INFERENCE_TLS_CERTFILE",
        },
    )


def _is_loopback_address(host: str) -> bool:
    """True only for an IP literal in the loopback range."""
    try:
        address = ipaddress.ip_address(host)
    except ValueError:
        return False
    # A dual-stack socket reports IPv4 peers this way.
    if address.version == 6 and address.ipv4_mapped is not None:
        address = address.ipv4_mapped
    return address.is_loopback


def is_loopback_bind(host: str | None) -> bool:
    """Whether a bind address is proven to accept only loopback connections.

    A name this process cannot resolve (a machine's LAN hostname, for example)
    binds a network interface, so anything unrecognised is a network bind. An
    empty host is unusable for uvicorn and is treated the same way.
    """
    if not host:
        return False
    return host in LOOPBACK_HOSTS or _is_loopback_address(host)


def is_loopback_peer(host: str | None) -> bool:
    """Whether a request peer can only have come from this machine.

    Addressless transports are local by construction: a unix socket is a
    filesystem path (uvicorn reports ``None`` for it) and the in-process test
    client only has a name. Neither can be reached from the network.
    """
    if not host or host in LOOPBACK_HOSTS:
        return True
    try:
        ipaddress.ip_address(host)
    except ValueError:
        return True
    return _is_loopback_address(host)


def host_header_is_loopback(value: str | None) -> bool:
    """True when a ``Host`` header names this machine.

    The port is not compared. A browser cannot forge the host name, so the name
    is the part that blocks DNS rebinding, and the service may listen on any
    port. A missing or malformed header is refused.
    """
    if not value:
        return False
    # A Host header is an authority only. Userinfo, a path or a query is not a
    # name, and urlsplit would otherwise read past the userinfo to the host.
    if "@" in value or value.endswith(":") or any(
        character in value for character in "/?#"
    ):
        return False
    try:
        parsed = urlsplit(f"//{value}")
        hostname = parsed.hostname
        port = parsed.port
    except ValueError:
        return False
    if not hostname or (port is not None and not 1 <= port <= 65535):
        return False
    return hostname.lower().rstrip(".") in LOOPBACK_HOSTS
