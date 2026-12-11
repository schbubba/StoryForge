"""Startup tests for the mock inference harness.

The script provisions no API-key store, so an ``INFERENCE_AUTH_ENABLED=true``
shell used to fail it at startup with "Authentication requires a SQLite
API-key store" — exactly the shell used to exercise the authenticated path.
"""

from __future__ import annotations

import pytest

from scripts import serve_mock_inference
from tests.support import LoopbackTestClient as TestClient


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
