"""Startup tests for the local inference harnesses.

Neither script provisions an API-key store, so an ``INFERENCE_AUTH_ENABLED=true``
shell used to fail them at startup with "Authentication requires a SQLite
API-key store" — exactly the shell used to exercise the authenticated path.
"""

from __future__ import annotations

from pathlib import Path

import pytest
from fastapi.testclient import TestClient

from scripts import engines, serve_mock_inference


def test_the_mock_harness_starts_inside_an_authenticated_shell(
    monkeypatch,
) -> None:
    monkeypatch.setenv("INFERENCE_AUTH_ENABLED", "true")

    app = serve_mock_inference.build_app()

    with TestClient(app) as client:
        health = client.get("/v1/health")
        models = client.get("/v1/models")

    assert health.status_code == 200, health.text
    assert models.status_code == 200, models.text
    assert models.json()["models"], models.text


@pytest.mark.parametrize("value", ["true", "1", "t"])
def test_the_mock_harness_says_why_authentication_is_off(
    monkeypatch, capsys, value: str
) -> None:
    # ``t`` is a valid pydantic boolean: the note follows the parsed setting, not
    # a hand-rolled list of spellings.
    monkeypatch.setenv("INFERENCE_AUTH_ENABLED", value)

    app = serve_mock_inference.build_app()

    assert app.state.settings.auth_enabled is False
    assert "authentication is disabled" in capsys.readouterr().err.lower()


def test_the_airllm_harness_does_not_inherit_authentication(tmp_path: Path) -> None:
    env = engines.airllm_environment(
        tmp_path / "shards", base={"INFERENCE_AUTH_ENABLED": "true"}
    )

    # The harness forces an empty database path, so a key store cannot exist.
    assert env["INFERENCE_AUTH_ENABLED"] == "false"
    assert env["INFERENCE_DATABASE_PATH"] == ""
