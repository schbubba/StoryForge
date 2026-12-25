"""Tests for the opt-in live provider and media acceptance harness."""

from __future__ import annotations

import json
from datetime import UTC, datetime
from pathlib import Path

import httpx

from inference.contracts.media import MediaRequest
from inference.contracts.requests import InferenceRequest
from scripts.live_provider_acceptance import (
    ARTIFACT_HASH,
    TOKEN_ENV,
    cases_from_env,
    main,
    run_acceptance,
)

ROOT = Path(__file__).resolve().parents[2]


def test_cases_from_env_skips_every_case_without_configuration():
    cases = cases_from_env({})

    assert [case.kind for case in cases] == ["text", "image", "speech", "music"]
    assert all(case.reason is not None for case in cases)


def test_run_acceptance_skips_when_the_token_is_not_set():
    evidence = run_acceptance(
        base_url="http://127.0.0.1:8080",
        token=None,
        env={},
        repo_root=ROOT,
        commit="abc123",
        now=datetime(2026, 12, 25, tzinfo=UTC),
    )

    assert evidence["schema"] == "storyforge.live-provider-acceptance/1"
    assert evidence["commit"] == "abc123"
    assert evidence["summary"] == {"passed": 0, "failed": 0, "skipped": 4}
    assert all(TOKEN_ENV in item["reason"] for item in evidence["results"])


def test_run_acceptance_records_only_sanitized_fields_and_no_prompt_or_token():
    calls: list[str] = []

    def handler(request: httpx.Request) -> httpx.Response:
        calls.append(request.url.path)
        if request.url.path == "/v1/health":
            return httpx.Response(
                200,
                json={
                    "version": "0.1.0",
                    "contract_version": "1.0.0",
                    "catalog_hash": "catalog-hash",
                },
            )
        if request.url.path == "/v1/admin/config":
            return httpx.Response(
                200,
                json={
                    "integrations": [
                        {
                            "definition_id": "openai",
                            "base_url": "https://api.openai.com/v1",
                            "adapter": "openai-compatible",
                            "health_route": "GET models",
                        }
                    ]
                },
            )
        if request.url.path == "/v1/capabilities":
            return httpx.Response(
                200,
                json={
                    "media_engines": [
                        {"engine_id": "openai-images", "available": True},
                        {"engine_id": "deepgram-aura-2", "available": True},
                        {"engine_id": "ace-step", "available": True},
                    ]
                },
            )
        if request.url.path == "/v1/inference":
            payload = json.loads(request.content)
            InferenceRequest.model_validate(payload)
            assert payload["provider"] == "openai"
            assert payload["model"] == "test-model"
            return httpx.Response(
                200,
                json={
                    "provider_id": "openai",
                    "model_id": "test-model",
                    "output": {"text": "pong"},
                    "finish_reason": "stop",
                    "usage": {
                        "prompt_tokens": 5,
                        "completion_tokens": 1,
                        "total_tokens": 6,
                    },
                },
            )
        if request.url.path == "/v1/media/generate":
            payload = json.loads(request.content)
            MediaRequest.model_validate(payload)
            assert payload["engine"] in {
                "openai-images",
                "deepgram-aura-2",
                "ace-step",
            }
            assert payload["inputs"][0]["content_hash"] == ARTIFACT_HASH
            execution = (
                "hosted" if payload["engine"] == "deepgram-aura-2" else "local"
            )
            return httpx.Response(
                200,
                json={
                    "status": "succeeded",
                    "provenance": {
                        "engine_id": payload["engine"],
                        "model_id": "test-model",
                        "execution": execution,
                    },
                    "artifacts": [{"byte_length": 1}],
                },
            )
        return httpx.Response(404, json={"error": {"code": "not_found"}})

    env = {
        "STORYFORGE_LIVE_TEXT_PROVIDER": "openai",
        "STORYFORGE_LIVE_TEXT_MODEL": "test-model",
        "STORYFORGE_LIVE_IMAGE_ENGINE": "openai-images",
        "STORYFORGE_LIVE_SPEECH_ENGINE": "deepgram-aura-2",
        "STORYFORGE_LIVE_MUSIC_ENGINE": "ace-step",
    }
    with httpx.Client(transport=httpx.MockTransport(handler)) as client:
        evidence = run_acceptance(
            base_url="http://127.0.0.1:8080/",
            token="secret-service-token",
            env=env,
            repo_root=ROOT,
            commit="abc123",
            client=client,
            now=datetime(2026, 12, 25, tzinfo=UTC),
        )

    assert evidence["summary"] == {"passed": 4, "failed": 0, "skipped": 0}
    assert [item["kind"] for item in evidence["results"]] == [
        "text",
        "image",
        "speech",
        "music",
    ]
    assert evidence["service"]["version"] == "0.1.0"
    assert evidence["service"]["contract_version"] == "1.0.0"
    assert evidence["service"]["catalog_hash"] == "catalog-hash"
    assert evidence["results"][0]["endpoint"] == "https://api.openai.com/v1"
    assert evidence["results"][0]["adapter"] == "openai-compatible"
    assert evidence["results"][0]["protocol"] == "sse"
    assert evidence["results"][0]["request_parameters"] == {
        "max_tokens": 16,
        "temperature": 0,
    }
    assert evidence["results"][0]["usage"] == {
        "prompt_tokens": 5,
        "completion_tokens": 1,
        "total_tokens": 6,
    }
    assert evidence["results"][1]["endpoint"] == (
        "https://api.openai.com/v1/images/generations"
    )
    assert evidence["results"][1]["protocol"] == "rest"
    assert evidence["results"][1]["adapter"] == "rest"
    assert evidence["results"][2]["endpoint"] == (
        "https://api.deepgram.com/v1/speak"
    )
    assert evidence["results"][2]["protocol"] == "rest"
    assert evidence["results"][2]["adapter"] == "built-in-media"
    assert evidence["results"][2]["execution"] == "hosted"
    assert evidence["results"][2]["usage"] == {"artifacts": 1, "bytes": 1}
    assert evidence["results"][3]["endpoint"] is None
    assert evidence["results"][3]["protocol"] == "none"
    assert evidence["results"][3]["adapter"] == "built-in-media"
    rendered = json.dumps(evidence)
    assert "secret-service-token" not in rendered
    assert "Reply with the single word" not in rendered
    assert "A plain gray test square" not in rendered
    assert "content_base64" not in rendered


def test_a_failed_provider_response_records_only_its_safe_error_code():
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/inference":
            return httpx.Response(
                500,
                json={
                    "error": {
                        "code": "provider_error",
                        "message": "secret prompt leaked here",
                    }
                },
            )
        return httpx.Response(404)

    env = {
        "STORYFORGE_LIVE_TEXT_PROVIDER": "openai",
        "STORYFORGE_LIVE_TEXT_MODEL": "test-model",
    }
    with httpx.Client(transport=httpx.MockTransport(handler)) as client:
        evidence = run_acceptance(
            base_url="http://127.0.0.1:8080",
            token="secret-service-token",
            env=env,
            repo_root=ROOT,
            commit="abc123",
            client=client,
        )

    result = evidence["results"][0]
    assert result["status"] == "failed"
    assert result["error_code"] == "provider_error"
    rendered = json.dumps(evidence)
    assert "secret prompt leaked here" not in rendered
    assert "secret-service-token" not in rendered
    assert evidence["summary"] == {"passed": 0, "failed": 1, "skipped": 3}


def test_fake_engine_is_skipped_and_availability_absence_is_skipped():
    calls: list[str] = []

    def handler(request: httpx.Request) -> httpx.Response:
        calls.append(request.url.path)
        if request.url.path == "/v1/capabilities":
            return httpx.Response(
                200,
                json={
                    "media_engines": [
                        {"engine_id": "deepgram-aura-2", "available": False}
                    ]
                },
            )
        return httpx.Response(200, json={})

    env = {
        "STORYFORGE_LIVE_IMAGE_ENGINE": "fake-image",
        "STORYFORGE_LIVE_SPEECH_ENGINE": "deepgram-aura-2",
    }
    with httpx.Client(transport=httpx.MockTransport(handler)) as client:
        evidence = run_acceptance(
            base_url="http://127.0.0.1:8080",
            token="secret-service-token",
            env=env,
            repo_root=ROOT,
            commit="abc123",
            client=client,
        )

    by_kind = {item["kind"]: item for item in evidence["results"]}
    assert by_kind["image"]["status"] == "skipped"
    assert "fake" in by_kind["image"]["reason"]
    assert by_kind["speech"]["status"] == "skipped"
    assert "not available" in by_kind["speech"]["reason"]
    assert "/v1/media/generate" not in calls


def test_require_all_returns_two_for_a_skipped_run(tmp_path, monkeypatch, capsys):
    monkeypatch.delenv(TOKEN_ENV, raising=False)
    for name in (
        "STORYFORGE_LIVE_TEXT_PROVIDER",
        "STORYFORGE_LIVE_TEXT_MODEL",
        "STORYFORGE_LIVE_IMAGE_ENGINE",
        "STORYFORGE_LIVE_SPEECH_ENGINE",
        "STORYFORGE_LIVE_MUSIC_ENGINE",
    ):
        monkeypatch.delenv(name, raising=False)
    output = tmp_path / "evidence.json"

    code = main(["--output", str(output), "--require-all"])

    assert code == 2
    written = json.loads(output.read_text(encoding="utf-8"))
    assert written["summary"]["skipped"] == 4
    assert json.loads(capsys.readouterr().out)["summary"]["skipped"] == 4
