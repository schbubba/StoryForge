"""Media engines report the identity their shipped definitions declare."""

from __future__ import annotations

from pathlib import Path

import pytest

from inference.contracts.exceptions import ConfigurationError
from inference.integrations import AdapterSpec, load_text
from inference.integrations.loader import IntegrationLoadError
from inference.media import default_media_engines
from inference.media.facts import (
    media_facts_from_catalog,
    shipped_media_catalog,
    shipped_media_facts,
)
from inference.media.fakes import (
    FakeImageEngine,
    FakeMusicEngine,
    FakeSoundEffectEngine,
    FakeSpeechEngine,
    FakeVideoEngine,
)
from inference.media.hosted import DeepgramSpeechEngine
from inference.media.music import AceStepMusicEngine
from inference.media.speech import KokoroSpeechEngine

MEDIA_ADAPTERS = {
    "built-in-media": AdapterSpec(kind="media", protocols=frozenset({"none"})),
}

DEFINITION = {
    "schemaVersion": 2,
    "kind": "media",
    "id": "probe-engine",
    "name": "Probe engine",
    "description": "A probe.",
    "version": "1.2.3",
    "adapter": "built-in-media",
    "protocol": "none",
    "auth": {"schemes": ["none"]},
    "capabilities": [{"id": "generate"}],
    "media": {
        "modality": "image",
        "model": "probe-v1",
        "licence": "CC0-1.0",
        "execution": "local",
        "capabilities": ["probe"],
    },
}


def test_every_shipped_engine_has_one_definition(monkeypatch) -> None:
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_TOGETHER_IMAGES__API_KEY", raising=False)
    monkeypatch.delenv("DEEPGRAM_API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN", raising=False)
    facts = shipped_media_facts()

    classes = (
        FakeImageEngine,
        FakeSpeechEngine,
        FakeMusicEngine,
        FakeSoundEffectEngine,
        FakeVideoEngine,
        KokoroSpeechEngine,
        AceStepMusicEngine,
        DeepgramSpeechEngine,
    )
    assert set(facts) == {engine.engine_id for engine in classes} | {
        "openai-images",
        "together-images",
    }
    assert {engine.engine_id for engine in default_media_engines()} == {
        engine.engine_id for engine in classes[:5]
    }
    assert len(facts) == 10


def test_deepgram_declares_its_secret_credential_metadata() -> None:
    loaded = shipped_media_catalog().get("media", "deepgram-aura-2")
    assert loaded is not None
    auth = loaded.definition.auth

    # The definition declares the secret field; the hosted adapter owns the
    # Authorization: Token header format.
    assert auth.schemes == ("none",)
    assert auth.header is None
    assert [(field.name, field.secret, field.required) for field in auth.fields] == [
        ("api_key", True, False)
    ]


def test_a_descriptor_reads_the_definition() -> None:
    definition = shipped_media_facts()["fake-image"]
    descriptor = FakeImageEngine().descriptor()

    assert descriptor.engine_id == definition.engine_id
    assert descriptor.display_name == definition.display_name
    assert descriptor.version == definition.version
    assert descriptor.model_id == definition.model_id
    assert descriptor.licence == definition.licence
    assert descriptor.execution is definition.execution
    assert descriptor.modality is definition.modality
    assert descriptor.capabilities == list(definition.capabilities)
    assert "fake" in descriptor.capabilities
    assert descriptor.engine_id.startswith("fake-")


def test_a_shipped_engine_is_named_by_its_definition() -> None:
    definition = shipped_media_facts()["kokoro"]
    descriptor = next(
        engine.descriptor()
        for engine in default_media_engines(include_kokoro=True)
        if engine.engine_id == "kokoro"
    )

    assert descriptor.display_name == "Kokoro speech"
    assert descriptor.attribution == definition.attribution
    assert descriptor.execution.value == "local"


def test_an_engine_without_a_definition_cannot_start() -> None:
    class Undefined(FakeImageEngine):
        engine_id = "not-shipped"

    with pytest.raises(ConfigurationError, match="no shipped definition"):
        Undefined()


def test_a_media_definition_without_facts_has_no_facts_row() -> None:
    document = dict(DEFINITION)
    document.pop("media")

    loaded = load_text(
        __import__("yaml").safe_dump(document),
        source="probe.yaml",
        adapters=MEDIA_ADAPTERS,
    )

    assert loaded.definition.media is None
    assert media_facts_from_catalog(_catalog_with(loaded)) == {}


def test_a_definition_cannot_add_a_capability_the_pipeline_lacks() -> None:
    class Narrow(FakeImageEngine):
        supported_capabilities = ("fake",)

    with pytest.raises(ConfigurationError, match="does not implement capabilities"):
        Narrow()


def test_an_inference_definition_cannot_carry_media_facts(tmp_path: Path) -> None:
    document = {
        "schemaVersion": 2,
        "kind": "inference",
        "id": "probe",
        "name": "Probe",
        "description": "Probe.",
        "version": "1.0",
        "adapter": "openai-compatible",
        "protocol": "sse",
        "endpoint": {"default": "https://example.test/v1"},
        "auth": {"schemes": ["bearer"]},
        "capabilities": [
            {"id": "chat", "method": "POST", "path": "chat"},
            {"id": "list_models", "method": "GET", "path": "models"},
            {"id": "health", "method": "GET", "path": "health"},
        ],
        "media": {
            "modality": "image",
            "model": "probe-v1",
            "licence": "CC0-1.0",
            "execution": "local",
        },
    }

    with pytest.raises(IntegrationLoadError, match="cannot carry media facts"):
        load_text(
            __import__("yaml").safe_dump(document),
            source="probe.yaml",
            adapters={
                "openai-compatible": AdapterSpec(
                    kind="inference", protocols=frozenset({"sse"})
                )
            },
        )


def _catalog_with(loaded):
    from inference.integrations.loader import IntegrationCatalog

    entries = {(loaded.definition.kind, loaded.definition.id): loaded}
    return IntegrationCatalog(entries=entries, digest="0" * 64)
