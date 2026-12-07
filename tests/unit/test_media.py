"""Media contract, engine catalog, fake engines and API tests.

Media generation belongs to this service; these tests run without a model or a
network and prove the contract the C# orchestrator consumes.
"""

from __future__ import annotations

import asyncio
import base64

import pytest
from fastapi.testclient import TestClient
from pydantic import ValidationError

from inference.contracts.exceptions import (
    InvalidRequestError,
    MediaEngineNotFoundError,
    MediaGenerationFailedError,
    ProviderAlreadyRegisteredError,
)
from inference.contracts.media import (
    SUPPORTED_MEDIA_TYPES,
    MediaArtifact,
    MediaArtifactType,
    MediaInput,
    MediaModality,
    MediaRequest,
)
from inference.main import create_app
from inference.media import (
    FakeImageEngine,
    MediaEngine,
    MediaEngineCatalog,
    MediaService,
    default_media_engines,
)
from tests.support import make_settings

HASH = "a" * 64


def scene_input() -> MediaInput:
    return MediaInput(
        artifact_id="episode-1:scene-1",
        version=1,
        artifact_type="scene",
        content_hash=HASH,
    )


def media_request(modality: MediaModality, **overrides) -> MediaRequest:
    values: dict = {
        "modality": modality,
        "prompt": "Mara waits at the switchboard.",
        "inputs": [scene_input()],
    }
    values.update(overrides)
    return MediaRequest(**values)


@pytest.mark.parametrize(
    ("modality", "artifact_type"),
    [
        (MediaModality.IMAGE, MediaArtifactType.IMAGE),
        (MediaModality.SPEECH, MediaArtifactType.AUDIO),
        (MediaModality.MUSIC, MediaArtifactType.AUDIO),
        (MediaModality.SOUND_EFFECT, MediaArtifactType.AUDIO),
        (MediaModality.VIDEO, MediaArtifactType.VIDEO),
    ],
)
def test_modality_declares_its_artifact_type(modality, artifact_type):
    assert modality.artifact_type is artifact_type


def test_request_requires_at_least_one_hashed_input():
    with pytest.raises(ValidationError):
        MediaRequest(modality=MediaModality.IMAGE, prompt="x", inputs=[])
    with pytest.raises(ValidationError):
        MediaInput(artifact_id="a", version=1, artifact_type="scene", content_hash="A" * 64)
    with pytest.raises(ValidationError):
        MediaInput(artifact_id="a", version=0, artifact_type="scene", content_hash=HASH)


def test_request_rejects_contradictory_shapes():
    with pytest.raises(ValidationError):
        media_request(MediaModality.IMAGE, width=1024)
    with pytest.raises(ValidationError):
        media_request(MediaModality.IMAGE, duration_seconds=2.0)
    with pytest.raises(ValidationError):
        media_request(MediaModality.VIDEO, sample_rate_hz=22_050)
    with pytest.raises(ValidationError):
        media_request(MediaModality.IMAGE, voice_id="mara")


def test_parameter_map_merges_typed_values_in_stable_order():
    parameters = media_request(
        MediaModality.IMAGE,
        width=1024,
        height=576,
        style="noir",
        parameters={"camera": "static"},
    ).parameter_map()

    assert parameters == {
        "camera": "static",
        "height": "576",
        "style": "noir",
        "width": "1024",
    }


def test_artifact_rejects_unknown_media_type_and_bad_bytes():
    payload = base64.b64encode(b"abc").decode("ascii")
    with pytest.raises(ValidationError):
        MediaArtifact(
            artifact_type=MediaArtifactType.IMAGE,
            media_type="image/tiff",
            file_name="a.tiff",
            content_base64=payload,
            byte_length=3,
        )
    with pytest.raises(ValidationError):
        MediaArtifact(
            artifact_type=MediaArtifactType.IMAGE,
            media_type="image/png",
            file_name="a.png",
            content_base64=payload,
            byte_length=4,
        )
    with pytest.raises(ValidationError):
        MediaArtifact(
            artifact_type=MediaArtifactType.IMAGE,
            media_type="image/png",
            file_name="../a.png",
            content_base64=payload,
            byte_length=3,
        )


def test_catalog_rejects_duplicate_ids_and_resolves_engines():
    with pytest.raises(ProviderAlreadyRegisteredError):
        MediaEngineCatalog([FakeImageEngine(), FakeImageEngine()])

    catalog = MediaEngineCatalog(default_media_engines())
    assert catalog.resolve(media_request(MediaModality.IMAGE)).engine_id == "fake-image"
    assert (
        catalog.resolve(media_request(MediaModality.SPEECH, engine="fake-speech")).engine_id
        == "fake-speech"
    )
    assert catalog.ids() == [
        "fake-image",
        "fake-music",
        "fake-sound-effect",
        "fake-speech",
        "fake-video",
    ]

    with pytest.raises(MediaEngineNotFoundError):
        catalog.get("missing")
    with pytest.raises(InvalidRequestError):
        catalog.resolve(media_request(MediaModality.SPEECH, engine="fake-image"))


def test_catalog_requires_an_explicit_engine_when_a_modality_is_ambiguous():
    class SecondImageEngine(FakeImageEngine):
        engine_id = "fake-image-two"
        display_name = "Second fake still"

    catalog = MediaEngineCatalog([FakeImageEngine(), SecondImageEngine()])
    with pytest.raises(InvalidRequestError) as error:
        catalog.resolve(media_request(MediaModality.IMAGE))

    assert error.value.details["candidates"] == ["fake-image", "fake-image-two"]


def test_fake_engines_are_deterministic_and_match_their_modality():
    engines = {engine.modality: engine for engine in default_media_engines()}
    cases = [
        (MediaModality.IMAGE, {"width": 640, "height": 360}),
        (
            MediaModality.SPEECH,
            {
                "text": "Mara: hello",
                "voice_id": "af_heart",
                "duration_seconds": 1.5,
            },
        ),
        (MediaModality.MUSIC, {"duration_seconds": 2.0}),
        (MediaModality.SOUND_EFFECT, {"duration_seconds": 0.5}),
        (MediaModality.VIDEO, {"width": 640, "height": 360, "duration_seconds": 2.0}),
    ]

    for modality, overrides in cases:
        engine = engines[modality]
        request = media_request(modality, engine=engine.engine_id, **overrides)
        first = asyncio.run(engine.generate(request))
        second = asyncio.run(engine.generate(request))

        assert len(first) == 1
        artifact = first[0]
        assert artifact.artifact_type is modality.artifact_type
        assert artifact.media_type in SUPPORTED_MEDIA_TYPES
        assert artifact.content_base64 == second[0].content_base64
        assert len(base64.b64decode(artifact.content_base64)) == artifact.byte_length


def test_service_records_complete_provenance():
    service = MediaService(MediaEngineCatalog(default_media_engines()))
    request = media_request(
        MediaModality.SPEECH,
        text="Mara: hello",
        voice_id="af_heart",
        duration_seconds=1.5,
        seed=41,
    )

    response = asyncio.run(service.generate(request))
    provenance = response.provenance

    assert response.status.value == "succeeded"
    assert provenance.engine_id == "fake-speech"
    assert provenance.engine_version == "1.0.0"
    assert provenance.model_id == "storyforge-fake-speech-v1"
    assert provenance.licence == "CC0-1.0"
    assert provenance.seed == 41
    assert provenance.inputs == request.inputs
    assert provenance.parameters["voice_id"] == "af_heart"
    assert provenance.parameters["duration_seconds"] == "1.5"
    assert provenance.completed_at >= provenance.started_at
    assert response.artifacts[0].artifact_type is MediaArtifactType.AUDIO


class FailingImageEngine(MediaEngine):
    engine_id = "failing-image"
    display_name = "Failing image"
    version = "1.0.0"
    model_id = "failing-v1"
    licence = "none"
    modality = MediaModality.IMAGE

    async def generate(self, request: MediaRequest):
        raise RuntimeError("gpu fell over")


def test_service_wraps_engine_failures_as_typed_errors():
    service = MediaService(MediaEngineCatalog([FailingImageEngine()]))

    with pytest.raises(MediaGenerationFailedError) as error:
        asyncio.run(service.generate(media_request(MediaModality.IMAGE, engine="failing-image")))

    assert error.value.http_status == 502
    assert error.value.code == "media_generation_failed"
    assert error.value.details["engine_id"] == "failing-image"


def _client(media_engines=None) -> TestClient:
    return TestClient(create_app(make_settings(), [], media_engines=media_engines))


def _payload(**overrides) -> dict:
    values: dict = {
        "modality": "image",
        "prompt": "Mara waits at the switchboard.",
        "inputs": [
            {
                "artifact_id": "episode-1:scene-1",
                "version": 1,
                "artifact_type": "scene",
                "content_hash": HASH,
            }
        ],
        "engine": "fake-image",
        "seed": 12,
        "width": 640,
        "height": 360,
    }
    values.update(overrides)
    return values


def test_media_route_generates_and_returns_provenance():
    with _client() as client:
        response = client.post("/v1/media/generate", json=_payload())

    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "succeeded"
    assert body["provenance"]["engine_id"] == "fake-image"
    assert body["provenance"]["model_id"] == "storyforge-fake-image-v1"
    assert body["provenance"]["seed"] == 12
    assert body["provenance"]["parameters"]["width"] == "640"
    artifact = body["artifacts"][0]
    assert artifact["media_type"] == "image/png"
    assert artifact["width"] == 640
    assert artifact["height"] == 360
    content = base64.b64decode(artifact["content_base64"])
    assert content.startswith(b"\x89PNG\r\n\x1a\n")
    assert len(content) == artifact["byte_length"]
    assert response.headers["x-request-id"] == body["request_id"]


def test_media_route_reports_unknown_engine_in_the_error_envelope():
    with _client() as client:
        response = client.post("/v1/media/generate", json=_payload(engine="missing"))

    assert response.status_code == 404
    assert response.json()["error"]["code"] == "media_engine_not_found"


def test_media_route_reports_engine_failure_without_leaking_details():
    with _client([FailingImageEngine()]) as client:
        response = client.post(
            "/v1/media/generate", json=_payload(engine="failing-image")
        )

    assert response.status_code == 502
    error = response.json()["error"]
    assert error["code"] == "media_generation_failed"
    assert error["message"] == "The media engine failed to generate the requested asset"
    assert "gpu fell over" not in str(error)
