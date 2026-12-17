"""The generic REST media engine.

A ``kind: media`` definition that names the ``rest`` adapter describes a
synchronous hosted call: one method, one path, one closed request builder and
one result mapping. This module holds the transport and the builders. It holds
no provider id, host or field name, so a new provider on a known shape needs a
definition, not code.

The builders are closed on purpose. A general mapping language would need
conditions for optional fields, and it could not be checked against an unknown
upstream body at load time. Three body builders and four result kinds cover the
providers in ``docs/provider-catalog-research.md``.
"""

from __future__ import annotations

import asyncio
import base64
import ipaddress
import json
import os
import re
import socket
from collections.abc import Callable, Mapping, Sequence
from urllib.parse import urlsplit

import httpx

from ..configuration.settings import integration_env_prefix
from ..contracts.exceptions import (
    ConfigurationError,
    InvalidRequestError,
    MediaGenerationFailedError,
)
from ..contracts.media import MediaArtifact, MediaRequest
from ..integrations.definition import IntegrationDefinition
from ..providers.limits import MAX_RESPONSE_BODY_BYTES
from ..storage.credentials import (
    CredentialResolver,
    ResolvedCredential,
    active_connection_api_key,
    definition_environment_key,
)
from ..storage.vault import SecretStore
from .base import MediaEngine
from .facts import MediaEngineFacts

#: A reply that names more files than this is not a real generation.
MAX_ARTIFACTS = 16

#: One downloaded asset may not exceed this size.
MAX_DOWNLOAD_BYTES = 64 * 1024 * 1024

DOWNLOAD_TIMEOUT_SECONDS = 60.0

_PLACEHOLDER = re.compile(r"\{([A-Za-z_][A-Za-z0-9_]*)\}")

_EXTENSIONS = {
    "image/svg+xml": "svg",
    "image/png": "png",
    "image/jpeg": "jpg",
    "image/webp": "webp",
    "audio/wav": "wav",
    "audio/mpeg": "mp3",
    "audio/flac": "flac",
    "audio/ogg": "ogg",
    "video/mp4": "mp4",
    "video/webm": "webm",
}

#: The capability tags a REST engine implements. A definition may list these,
#: never a tag the pipeline does not have.
_SUPPORTED_CAPABILITIES = ("image", "audio", "video", "bytes", "hosted", "network")


def api_key_variable(definition: IntegrationDefinition) -> str:
    """The environment variable that holds this definition's key."""
    return f"{integration_env_prefix(definition.id)}API_KEY"


def rest_credential(
    definition: IntegrationDefinition,
    *,
    environ: Mapping[str, str] | None = None,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
) -> ResolvedCredential:
    """The managed or environment credential for a REST media definition."""
    source = os.environ if environ is None else environ
    environment_key = definition_environment_key(definition.id, environ=source)
    resolver = credential_resolver or CredentialResolver(secret_store)
    return resolver.resolve(definition.id, environment_key)


def rest_api_key(
    definition: IntegrationDefinition,
    *,
    environ: Mapping[str, str] | None = None,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
) -> str | None:
    """The key the definition's environment or managed store holds, or None."""
    return rest_credential(
        definition,
        environ=environ,
        secret_store=secret_store,
        credential_resolver=credential_resolver,
    ).api_key


def needs_api_key(definition: IntegrationDefinition) -> bool:
    """True when the definition declares a keyed scheme."""
    return bool({"bearer", "api-key-header"} & set(definition.auth.schemes))


class RestMediaEngine(MediaEngine):
    """One synchronous REST media provider, built from its definition."""

    supported_capabilities = _SUPPORTED_CAPABILITIES

    def __init__(
        self,
        facts: MediaEngineFacts,
        definition: IntegrationDefinition,
        *,
        api_key: str | None = None,
        transport: httpx.AsyncBaseTransport | None = None,
        secret_store: SecretStore | None = None,
        credential_resolver: CredentialResolver | None = None,
        environ: Mapping[str, str] | None = None,
        api_key_provider: Callable[[], str | None] | None = None,
    ) -> None:
        # Guards for direct construction; the loader owns these rules.
        if definition.kind != "media" or definition.adapter != "rest":
            raise ConfigurationError(
                f"Integration '{definition.id}' is not a 'rest' media definition"
            )
        if len(definition.capabilities) != 1 or definition.endpoint is None:
            raise ConfigurationError(
                f"Integration '{definition.id}' needs one capability and an endpoint"
            )

        # The engine id is a definition fact, so it is set before the base
        # class reads it.
        self.engine_id = facts.engine_id
        super().__init__(facts)

        self._definition = definition
        self._capability = definition.capabilities[0]
        self._api_key = api_key
        self._api_key_provider = api_key_provider
        self._credential_resolver = credential_resolver or CredentialResolver(
            secret_store
        )
        self._environ = environ
        self._transport = transport
        self._config = _config_values(definition)
        self._timeout = float(self._config.get("request_timeout_seconds", 60.0))
        self._verify_tls = self._config.get("verify_tls", True) is not False
        self._values = _path_values(definition, facts.model_id)
        self._url_base = definition.endpoint.default.rstrip("/")
        self._path = _fill(self._capability.path or "", self._values)
        if _PLACEHOLDER.search(self._path):
            raise ConfigurationError(
                f"Integration '{definition.id}' has an unfilled path placeholder"
            )

    def _current_api_key(self) -> str | None:
        def installation_key() -> str | None:
            if self._api_key_provider is not None:
                return self._api_key_provider()
            if self._api_key is not None:
                return self._api_key
            return rest_credential(
                self._definition,
                environ=self._environ,
                credential_resolver=self._credential_resolver,
            ).api_key

        return active_connection_api_key(
            f"media:{self._definition.id}", "generate", installation_key
        )

    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        api_key = self._current_api_key()
        if (
            needs_api_key(self._definition)
            and not api_key
            and "none" not in self._definition.auth.schemes
        ):
            raise MediaGenerationFailedError(
                f"Media engine '{self.engine_id}' has no API key",
                details={
                    "engine_id": self.engine_id,
                    "environment_variable": api_key_variable(self._definition),
                },
            )

        body = _request_body(self._definition, request)
        headers = self._headers(api_key)
        url = f"{self._url_base}/{self._path.lstrip('/')}"
        async with httpx.AsyncClient(
            transport=self._transport,
            timeout=self._timeout,
            verify=self._verify_tls,
        ) as client:
            try:
                async with client.stream(
                    self._capability.method or "POST",
                    url,
                    json=body,
                    headers=headers,
                ) as response:
                    if response.status_code >= 400:
                        # Read the error body through the same cap, then surface
                        # the status without retaining the body.
                        await self._read_body(response)
                        raise MediaGenerationFailedError(
                            f"{self.display_name} returned HTTP {response.status_code}",
                            details={
                                "engine_id": self.engine_id,
                                "status": response.status_code,
                            },
                        )
                    return await self._artifacts(response, request)
            except httpx.HTTPError as exc:
                raise MediaGenerationFailedError(
                    f"{self.display_name} request failed: {exc}",
                    details={"engine_id": self.engine_id},
                ) from exc

    def _too_large(self, limit: int, observed: int | None = None) -> MediaGenerationFailedError:
        details: dict[str, object] = {
            "engine_id": self.engine_id,
            "limit_bytes": limit,
        }
        if observed is not None:
            details["observed_bytes"] = observed
        return MediaGenerationFailedError(
            f"Media engine '{self.engine_id}' returned a response body larger than "
            f"the supported {limit} bytes",
            details=details,
        )

    async def _read_body(self, response: httpx.Response) -> bytes:
        """Read a response body under the shared byte limit."""
        limit = MAX_RESPONSE_BODY_BYTES
        declared = response.headers.get("content-length")
        if declared is not None:
            try:
                length = int(declared)
            except ValueError:
                length = None
            if length is not None and length > limit:
                raise self._too_large(limit, length)

        body = bytearray()
        async for chunk in response.aiter_bytes():
            if len(body) + len(chunk) > limit:
                raise self._too_large(limit, len(body) + len(chunk))
            body.extend(chunk)
        return bytes(body)

    def _headers(self, api_key: str | None) -> dict[str, str]:
        response = self._capability.response
        accept = "application/json"
        if response is not None and response.encoding == "bytes":
            accept = "*/*"
        headers = {"Content-Type": "application/json", "Accept": accept}
        schemes = set(self._definition.auth.schemes)
        if api_key and "bearer" in schemes:
            headers["Authorization"] = f"Bearer {api_key}"
        elif api_key and "api-key-header" in schemes:
            header = self._definition.auth.header
            if not header:
                raise ConfigurationError(
                    f"Integration '{self._definition.id}' needs auth.header"
                )
            headers[header] = api_key
        return headers

    async def _artifacts(
        self, response: httpx.Response, request: MediaRequest
    ) -> list[MediaArtifact]:
        mapping = self._capability.response
        if mapping is None:
            raise ConfigurationError(
                f"Integration '{self._definition.id}' has no response mapping"
            )
        if mapping.encoding == "bytes":
            body = await self._read_body(response)
            return [self._artifact(body, mapping.media_type, 0, 1)]

        raw = await self._read_body(response)
        try:
            payload = json.loads(raw)
        except ValueError as exc:
            raise MediaGenerationFailedError(
                f"{self.display_name} returned a body that is not JSON",
                details={
                    "engine_id": self.engine_id,
                    "content_type": response.headers.get("content-type", ""),
                },
            ) from exc

        values = _select(payload, mapping.result or "")
        if not values:
            raise MediaGenerationFailedError(
                f"{self.display_name} returned no result at '{mapping.result}'",
                details={"engine_id": self.engine_id, "result": mapping.result},
            )
        if len(values) > MAX_ARTIFACTS:
            raise MediaGenerationFailedError(
                f"{self.display_name} returned more than {MAX_ARTIFACTS} artifacts",
                details={"engine_id": self.engine_id},
            )

        artifacts: list[MediaArtifact] = []
        for index, value in enumerate(values):
            content = await self._content(value, mapping.encoding)
            artifacts.append(
                self._artifact(content, mapping.media_type, index, len(values))
            )
        return artifacts

    async def _content(self, value: object, encoding: str) -> bytes:
        if encoding == "url":
            if not isinstance(value, str):
                raise MediaGenerationFailedError(
                    f"{self.display_name} returned a URL that is not text",
                    details={"engine_id": self.engine_id},
                )
            return await _download(value, transport=self._transport)
        if not isinstance(value, str):
            raise MediaGenerationFailedError(
                f"{self.display_name} returned a base64 result that is not text",
                details={"engine_id": self.engine_id},
            )
        try:
            # A provider may wrap base64 at 76 characters. Whitespace is not
            # data; every other character must still be in the alphabet.
            compact = "".join(value.split())
            return base64.b64decode(compact, validate=True)
        except (ValueError, TypeError) as exc:
            raise MediaGenerationFailedError(
                f"{self.display_name} returned invalid base64",
                details={"engine_id": self.engine_id},
            ) from exc

    def _artifact(
        self, content: bytes, media_type: str, index: int, total: int
    ) -> MediaArtifact:
        if not content:
            raise MediaGenerationFailedError(
                f"{self.display_name} returned no bytes",
                details={"engine_id": self.engine_id},
            )
        extension = _EXTENSIONS.get(media_type, "bin")
        name = f"{self.engine_id}.{extension}"
        if total > 1:
            name = f"{self.engine_id}-{index + 1}.{extension}"
        return MediaArtifact(
            artifact_type=self.modality.artifact_type,
            media_type=media_type,
            file_name=name,
            content_base64=base64.b64encode(content).decode("ascii"),
            byte_length=len(content),
        )


def _request_body(
    definition: IntegrationDefinition, request: MediaRequest
) -> dict[str, object]:
    """Build one JSON body from a closed builder name."""
    capability = definition.capabilities[0]
    media = definition.media
    if media is None:
        raise ConfigurationError(
            f"Integration '{definition.id}' has no media facts"
        )
    config = _config_values(definition)
    model = media.model

    if capability.request == "openai-image":
        body: dict[str, object] = {"model": model, "prompt": request.prompt, "n": 1}
        for name in ("size", "quality", "background"):
            if config.get(name) is not None:
                body[name] = config[name]
        return body

    if capability.request == "openai-speech":
        text = (request.text or request.prompt).strip()
        if not text:
            raise InvalidRequestError("A speech request needs text to speak")
        voice = request.voice_id or config.get("voice")
        if not voice:
            raise InvalidRequestError(
                "This engine needs a voice; set voice_id on the request or a "
                "'voice' field in the definition"
            )
        body = {"model": model, "input": text, "voice": voice}
        for name in ("response_format", "speed"):
            if config.get(name) is not None:
                body[name] = config[name]
        return body

    if capability.request == "prompt-json":
        body = {"model": model, "prompt": request.prompt}
        for name in ("width", "height", "duration_seconds"):
            value = getattr(request, name, None)
            if value is not None:
                body[name] = value
        body["seed"] = request.seed
        return body

    raise ConfigurationError(
        f"Integration '{definition.id}' names no known request builder"
    )


def _config_values(definition: IntegrationDefinition) -> dict[str, object]:
    return {
        field.name: field.default
        for field in definition.config
        if field.default is not None
    }


def _path_values(
    definition: IntegrationDefinition, model: str
) -> dict[str, str]:
    """Every value a path placeholder may read.

    The loader refuses a placeholder with no source, so a name is always here.
    """
    values: dict[str, str] = {
        name: str(value) for name, value in _config_values(definition).items()
    }
    for field in definition.auth.fields:
        if not field.secret and field.default is not None:
            values[field.name] = str(field.default)
    values["model"] = model
    return values


def _fill(value: str, values: Mapping[str, str]) -> str:
    for name, replacement in values.items():
        value = value.replace("{" + name + "}", replacement)
    return value


def _select(payload: object, path: str) -> list[object]:
    """Read one result path, and every value when it holds ``[*]``."""
    values: list[object] = [payload]
    for part in path.split("."):
        name, index = _split(part)
        next_values: list[object] = []
        for value in values:
            if not isinstance(value, dict) or name not in value:
                raise MediaGenerationFailedError(
                    f"The response has no '{part}'",
                    details={"result": path},
                )
            child = value[name]
            if index is None:
                next_values.append(child)
            elif index == "*":
                if not isinstance(child, list):
                    raise MediaGenerationFailedError(
                        f"The response field '{name}' is not a list",
                        details={"result": path},
                    )
                next_values.extend(child)
            else:
                if not isinstance(child, list) or index >= len(child):
                    raise MediaGenerationFailedError(
                        f"The response field '{name}' has no item {index}",
                        details={"result": path},
                    )
                next_values.append(child[index])
        values = next_values
    return values


def _split(part: str) -> tuple[str, int | str | None]:
    match = re.fullmatch(
        r"([A-Za-z_][A-Za-z0-9_-]*)(?:\[(\d+|\*)\])?", part
    )
    if match is None:
        raise MediaGenerationFailedError(f"Bad result path segment '{part}'")
    name, index = match.group(1), match.group(2)
    if index is None:
        return name, None
    return name, "*" if index == "*" else int(index)


async def _download(url: str, *, transport: httpx.AsyncBaseTransport | None = None) -> bytes:
    """Fetch one provider URL, with a public-host check and a size cap."""
    parsed = urlsplit(url)
    if parsed.scheme.lower() != "https":
        raise MediaGenerationFailedError("A media URL must use https")
    if parsed.username is not None or parsed.password is not None:
        raise MediaGenerationFailedError("A media URL must not carry credentials")
    if not parsed.hostname:
        raise MediaGenerationFailedError("A media URL must name a host")
    await _refuse_private_host(parsed.hostname)

    async with httpx.AsyncClient(
        transport=transport,
        timeout=DOWNLOAD_TIMEOUT_SECONDS,
        follow_redirects=False,
    ) as client:
        try:
            async with client.stream("GET", url) as response:
                if response.status_code != 200:
                    raise MediaGenerationFailedError(
                        f"A media download returned HTTP {response.status_code}"
                    )
                chunks: list[bytes] = []
                total = 0
                async for chunk in response.aiter_bytes():
                    total += len(chunk)
                    if total > MAX_DOWNLOAD_BYTES:
                        raise MediaGenerationFailedError(
                            "A media download is larger than the limit"
                        )
                    chunks.append(chunk)
        except httpx.HTTPError as exc:
            raise MediaGenerationFailedError(
                f"A media download failed: {exc}"
            ) from exc
    return b"".join(chunks)


async def _refuse_private_host(host: str) -> None:
    """Refuse a host that resolves to a non-public address.

    A provider controls this URL, so it must not become a probe of this
    machine or the local network. The check runs before the request; a DNS
    answer that changes between the two is still possible.
    """
    try:
        addresses = await asyncio.to_thread(
            socket.getaddrinfo, host, 443, type=socket.SOCK_STREAM
        )
    except OSError as exc:
        raise MediaGenerationFailedError(
            f"The media host '{host}' does not resolve"
        ) from exc
    for info in addresses:
        try:
            address = ipaddress.ip_address(info[4][0])
        except ValueError:
            continue
        if not address.is_global:
            raise MediaGenerationFailedError(
                f"The media host '{host}' resolves to a non-public address"
            )


__all__ = [
    "MAX_ARTIFACTS",
    "MAX_DOWNLOAD_BYTES",
    "MAX_RESPONSE_BODY_BYTES",
    "RestMediaEngine",
    "api_key_variable",
    "needs_api_key",
    "rest_api_key",
    "rest_credential",
]
