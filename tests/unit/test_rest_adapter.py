"""The REST media engine: transport, closed builders and result mapping."""

from __future__ import annotations

import base64
import copy
import json

import httpx
import pytest
import yaml

from inference.contracts.exceptions import MediaGenerationFailedError
from inference.contracts.media import (
    MediaArtifactType,
    MediaExecution,
    MediaModality,
    MediaRequest,
)
from inference.integrations import (
    KNOWN_ADAPTERS,
    AdapterSpec,
    load_file,
    load_text,
    shipped_catalog,
)
from inference.main import create_app
from inference.media import rest as rest_module
from inference.media.facts import MediaEngineFacts, shipped_media_facts
from inference.media.rest import RestMediaEngine
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings

ADAPTERS = {"rest": AdapterSpec(kind="media", protocols=frozenset({"rest"}))}

BASE = {
    "schemaVersion": 2,
    "kind": "media",
    "id": "probe",
    "name": "Probe",
    "description": "A probe.",
    "version": "1.0",
    "adapter": "rest",
    "protocol": "rest",
    "endpoint": {"default": "https://api.example.test/v1"},
    "auth": {
        "schemes": ["bearer"],
        "fields": [{"name": "api_key", "secret": True, "required": True}],
    },
    "config": [{"name": "size", "default": "1024x1024"}],
    "capabilities": [
        {
            "id": "generate",
            "method": "POST",
            "path": "images/generations",
            "request": "openai-image",
            "response": {
                "kind": "image",
                "result": "data[*].b64_json",
                "encoding": "base64",
                "media_type": "image/png",
            },
        }
    ],
    "media": {
        "modality": "image",
        "model": "probe-1",
        "licence": "CC0-1.0",
        "execution": "hosted",
        "capabilities": ["image", "hosted", "network"],
    },
}


def _engine(handler, *, document: dict | None = None, key: str = "test"):
    definition = load_text(
        yaml.safe_dump(document if document is not None else BASE),
        source="probe.yaml",
        adapters=ADAPTERS,
    ).definition
    media = definition.media
    assert media is not None
    facts = MediaEngineFacts(
        engine_id=definition.id,
        display_name=definition.name,
        version=definition.version,
        model_id=media.model,
        licence=media.licence,
        attribution=media.attribution,
        execution=MediaExecution(media.execution),
        description=definition.description,
        capabilities=media.capabilities,
        modality=MediaModality(media.modality),
    )
    return RestMediaEngine(
        facts,
        definition,
        api_key=key,
        transport=httpx.MockTransport(handler),
    )


def _request(**overrides):
    data = {
        "modality": "image",
        "prompt": "A lighthouse at dusk",
        "inputs": [
            {
                "artifact_id": "brief",
                "version": 1,
                "artifact_type": "brief",
                "content_hash": "a" * 64,
            }
        ],
    }
    data.update(overrides)
    return MediaRequest(**data)


def _url_document() -> dict:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"] = {
        "kind": "image",
        "result": "data[*].url",
        "encoding": "url",
        "media_type": "image/png",
    }
    return document


def _speech_document() -> dict:
    document = copy.deepcopy(BASE)
    document["id"] = "probe-speech"
    document["capabilities"][0]["request"] = "openai-speech"
    document["capabilities"][0]["response"] = {
        "kind": "audio",
        "encoding": "bytes",
        "media_type": "audio/mpeg",
    }
    document["config"] = [{"name": "voice", "default": "alloy"}]
    document["media"] = {
        "modality": "speech",
        "model": "tts-1",
        "licence": "CC0-1.0",
        "execution": "hosted",
        "capabilities": ["audio", "hosted", "network"],
    }
    return document


async def test_a_base64_image_becomes_one_artifact() -> None:
    seen: dict[str, object] = {}

    def handler(request: httpx.Request) -> httpx.Response:
        seen["url"] = str(request.url)
        seen["auth"] = request.headers.get("authorization")
        seen["body"] = json.loads(request.content)
        payload = base64.b64encode(b"\x89PNG").decode("ascii")
        return httpx.Response(200, json={"data": [{"b64_json": payload}]})

    artifacts = await _engine(handler).generate(_request())

    assert seen["url"] == "https://api.example.test/v1/images/generations"
    assert seen["auth"] == "Bearer test"
    assert seen["body"] == {
        "model": "probe-1",
        "prompt": "A lighthouse at dusk",
        "n": 1,
        "size": "1024x1024",
    }
    assert len(artifacts) == 1
    assert artifacts[0].artifact_type is MediaArtifactType.IMAGE
    assert artifacts[0].media_type == "image/png"
    assert artifacts[0].file_name == "probe.png"
    assert base64.b64decode(artifacts[0].content_base64) == b"\x89PNG"


async def test_every_result_becomes_an_artifact() -> None:
    payload = base64.b64encode(b"png").decode("ascii")

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200, json={"data": [{"b64_json": payload}, {"b64_json": payload}]}
        )

    artifacts = await _engine(handler).generate(_request())

    assert [artifact.file_name for artifact in artifacts] == [
        "probe-1.png",
        "probe-2.png",
    ]


async def test_a_url_result_is_downloaded() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.method == "POST":
            return httpx.Response(
                200, json={"data": [{"url": "https://93.184.216.34/a.png"}]}
            )
        return httpx.Response(200, content=b"downloaded")

    artifacts = await _engine(handler, document=_url_document()).generate(_request())

    assert len(artifacts) == 1
    assert base64.b64decode(artifacts[0].content_base64) == b"downloaded"


async def test_a_private_url_is_refused() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200, json={"data": [{"url": "https://127.0.0.1/a.png"}]}
        )

    with pytest.raises(MediaGenerationFailedError, match="non-public"):
        await _engine(handler, document=_url_document()).generate(_request())


async def test_a_provider_error_is_surfaced() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(401, json={"error": "bad key"})

    with pytest.raises(MediaGenerationFailedError, match="HTTP 401"):
        await _engine(handler).generate(_request())


async def test_a_non_json_body_is_rejected() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            content=b"not json",
            headers={"content-type": "text/plain"},
        )

    with pytest.raises(MediaGenerationFailedError, match="not JSON"):
        await _engine(handler).generate(_request())


async def test_a_missing_result_names_the_path() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={})

    with pytest.raises(MediaGenerationFailedError, match="has no"):
        await _engine(handler).generate(_request())


async def test_a_speech_response_is_raw_bytes() -> None:
    seen: dict[str, object] = {}

    def handler(request: httpx.Request) -> httpx.Response:
        seen["body"] = json.loads(request.content)
        return httpx.Response(
            200, content=b"mp3-bytes", headers={"content-type": "audio/mpeg"}
        )

    artifacts = await _engine(handler, document=_speech_document()).generate(
        _request(modality="speech", text="Hello")
    )

    assert seen["body"] == {"model": "tts-1", "input": "Hello", "voice": "alloy"}
    assert len(artifacts) == 1
    assert artifacts[0].artifact_type is MediaArtifactType.AUDIO
    assert artifacts[0].media_type == "audio/mpeg"
    assert base64.b64decode(artifacts[0].content_base64) == b"mp3-bytes"


async def test_a_custom_header_scheme_is_sent() -> None:
    document = copy.deepcopy(BASE)
    document["auth"] = {
        "schemes": ["api-key-header"],
        "header": "xi-key",
        "fields": [{"name": "api_key", "secret": True, "required": True}],
    }

    def handler(request: httpx.Request) -> httpx.Response:
        assert request.headers["xi-key"] == "test"
        return httpx.Response(
            200,
            json={"data": [{"b64_json": base64.b64encode(b"png").decode("ascii")}]},
        )

    artifacts = await _engine(handler, document=document).generate(_request())

    assert len(artifacts) == 1


def test_the_media_route_calls_a_rest_engine() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={"data": [{"b64_json": base64.b64encode(b"png").decode("ascii")}]},
        )

    engine = _engine(handler)
    app = create_app(make_settings(), [], media_engines=[engine])
    payload = {
        "modality": "image",
        "engine": "probe",
        "prompt": "A lighthouse at dusk",
        "inputs": [item.model_dump(mode="json") for item in _request().inputs],
        "seed": 7,
        "width": 512,
        "height": 512,
    }

    with TestClient(app) as client:
        response = client.post("/v1/media/generate", json=payload)

    assert response.status_code == 200, response.text
    body = response.json()
    assert body["status"] == "succeeded"
    assert body["provenance"]["engine_id"] == "probe"
    assert body["provenance"]["model_id"] == "probe-1"
    assert body["artifacts"][0]["media_type"] == "image/png"


async def test_prompt_json_sends_seed_zero() -> None:
    seen: dict = {}

    def handler(request: httpx.Request) -> httpx.Response:
        seen.update(json.loads(request.content))
        return httpx.Response(200, content=b"png")

    document = copy.deepcopy(BASE)
    document["capabilities"][0]["request"] = "prompt-json"
    document["capabilities"][0]["response"] = {
        "kind": "bytes",
        "encoding": "bytes",
        "media_type": "image/png",
    }

    await _engine(handler, document=document).generate(_request(seed=0))

    assert seen["seed"] == 0


async def test_the_shipped_together_images_definition() -> None:
    seen: dict = {}

    def handler(request: httpx.Request) -> httpx.Response:
        if request.method == "POST":
            seen["url"] = str(request.url)
            seen["body"] = json.loads(request.content)
            return httpx.Response(
                200,
                json={"data": [{"url": "https://93.184.216.34/a.jpg"}]},
            )
        return httpx.Response(200, content=b"\xff\xd8\xff\xe0jpeg")

    definition = load_file(
        shipped_catalog() / "media" / "together-images" / "integration.yaml",
        adapters=KNOWN_ADAPTERS,
    ).definition
    facts = shipped_media_facts()["together-images"]
    engine = RestMediaEngine(
        facts,
        definition,
        api_key="test",
        transport=httpx.MockTransport(handler),
    )

    artifacts = await engine.generate(_request())

    assert seen["url"] == "https://api.together.ai/v1/images/generations"
    assert seen["body"] == {
        "model": "black-forest-labs/FLUX.1-schnell",
        "prompt": "A lighthouse at dusk",
        "n": 1,
    }
    assert len(artifacts) == 1
    assert artifacts[0].media_type == "image/jpeg"
    assert artifacts[0].file_name == "together-images.jpg"
    assert base64.b64decode(artifacts[0].content_base64) == b"\xff\xd8\xff\xe0jpeg"


async def test_a_none_scheme_sends_no_key() -> None:
    document = copy.deepcopy(BASE)
    document["auth"] = {
        "schemes": ["none", "bearer"],
        "fields": [{"name": "api_key", "secret": True, "required": False}],
    }

    def handler(request: httpx.Request) -> httpx.Response:
        assert "authorization" not in request.headers
        return httpx.Response(
            200,
            json={"data": [{"b64_json": base64.b64encode(b"png").decode("ascii")}]},
        )

    artifacts = await _engine(handler, document=document, key="").generate(_request())

    assert len(artifacts) == 1


async def test_base64_with_line_breaks_is_accepted() -> None:
    payload = base64.encodebytes(b"png").decode("ascii")

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={"data": [{"b64_json": payload}]})

    artifacts = await _engine(handler).generate(_request())

    assert base64.b64decode(artifacts[0].content_base64) == b"png"


class _CountingStream(httpx.AsyncByteStream):
    def __init__(self, chunks: list[bytes]) -> None:
        self._chunks = chunks
        self.read = 0

    async def __aiter__(self):
        for chunk in self._chunks:
            self.read += 1
            yield chunk

    async def aclose(self) -> None:
        return None


async def test_a_base64_response_at_the_limit_succeeds(monkeypatch) -> None:
    body = json.dumps(
        {"data": [{"b64_json": base64.b64encode(b"png").decode("ascii")}]}
    ).encode("utf-8")
    monkeypatch.setattr(rest_module, "MAX_RESPONSE_BODY_BYTES", len(body))

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, content=body, headers={"content-type": "application/json"})

    artifacts = await _engine(handler).generate(_request())

    assert len(artifacts) == 1
    assert base64.b64decode(artifacts[0].content_base64) == b"png"


async def test_a_bytes_response_at_the_limit_succeeds(monkeypatch) -> None:
    body = b"mp3-bytes"
    monkeypatch.setattr(rest_module, "MAX_RESPONSE_BODY_BYTES", len(body))

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, content=body, headers={"content-type": "audio/mpeg"})

    artifacts = await _engine(handler, document=_speech_document()).generate(
        _request(modality="speech", text="Hello")
    )

    assert base64.b64decode(artifacts[0].content_base64) == body


@pytest.mark.parametrize("case", ["bytes", "base64", "error"])
async def test_an_oversized_response_body_is_rejected_without_reading_it_all(
    case, monkeypatch
) -> None:
    limit = 16
    monkeypatch.setattr(rest_module, "MAX_RESPONSE_BODY_BYTES", limit)
    stream = _CountingStream([b"x" * 16, b"y" * 16, b"z" * 16, b"w" * 16])

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            500 if case == "error" else 200,
            stream=stream,
            headers={"content-type": "application/json"},
        )

    engine = _engine(
        handler,
        document=_speech_document() if case == "bytes" else None,
    )
    request = (
        _request(modality="speech", text="Hello")
        if case == "bytes"
        else _request()
    )

    with pytest.raises(MediaGenerationFailedError) as excinfo:
        await engine.generate(request)

    message = str(excinfo.value)
    assert engine.engine_id in message
    assert str(limit) in message
    # The reader stops as soon as the next chunk would cross the limit.
    assert stream.read == 2


async def test_a_declared_content_length_over_the_limit_is_rejected_first(
    monkeypatch,
) -> None:
    limit = 16
    monkeypatch.setattr(rest_module, "MAX_RESPONSE_BODY_BYTES", limit)
    stream = _CountingStream([b"x" * 8, b"y" * 8])

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            headers={
                "content-type": "application/octet-stream",
                "content-length": str(limit + 1),
            },
            stream=stream,
        )

    with pytest.raises(MediaGenerationFailedError, match=str(limit)):
        await _engine(handler, document=_speech_document()).generate(
            _request(modality="speech", text="Hello")
        )

    assert stream.read == 0


async def test_a_missing_key_is_named() -> None:
    def handler(request: httpx.Request) -> httpx.Response:  # pragma: no cover
        raise AssertionError("no request may be sent")

    with pytest.raises(MediaGenerationFailedError, match="has no API key"):
        await _engine(handler, key="").generate(_request())


async def test_active_user_connection_uses_vault_key_and_refuses_mismatch() -> None:
    from inference.storage.credentials import (
        ActiveConnectionCredential,
        ConnectionCredentialMismatchError,
        reset_active_connection_credential,
        set_active_connection_credential,
    )

    seen: list[str | None] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request.headers.get("authorization"))
        payload = base64.b64encode(b"\x89PNG").decode("ascii")
        return httpx.Response(200, json={"data": [{"b64_json": payload}]})

    engine = _engine(handler, key="installation-key")
    matching = set_active_connection_credential(
        ActiveConnectionCredential(
            service_kind="media:probe",
            connection_id="conn-one",
            operation="generate",
            api_key="vault-key",
        )
    )
    try:
        await engine.generate(_request())
    finally:
        reset_active_connection_credential(matching)
    assert seen[-1] == "Bearer vault-key"

    mismatched = set_active_connection_credential(
        ActiveConnectionCredential(
            service_kind="media:other",
            connection_id="conn-two",
            operation="generate",
            api_key="vault-key",
        )
    )
    try:
        with pytest.raises(ConnectionCredentialMismatchError):
            await engine.generate(_request())
    finally:
        reset_active_connection_credential(mismatched)

    calls = len(seen)
    missing_key = set_active_connection_credential(
        ActiveConnectionCredential(
            service_kind="media:probe",
            connection_id="conn-three",
            operation="generate",
        )
    )
    try:
        with pytest.raises(ConnectionCredentialMismatchError):
            await engine.generate(_request())
    finally:
        reset_active_connection_credential(missing_key)
    assert len(seen) == calls

    default = set_active_connection_credential(
        ActiveConnectionCredential(
            service_kind="media:probe",
            connection_id="default-media-probe",
            operation="generate",
            installation_default=True,
        )
    )
    try:
        await engine.generate(_request())
    finally:
        reset_active_connection_credential(default)
    assert seen[-1] == "Bearer installation-key"
