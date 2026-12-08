"""Serve the inference API with the deterministic in-process mock provider.

The .NET live boundary test needs a real HTTP and SSE service, but it must not
require a GPU, a downloaded model, AirLLM or Colibri. This script starts the
real FastAPI application with the mock provider the Python test suite already
uses, so the C# client is exercised against the real routes, serialisers and SSE
encoder:

    python scripts/serve_mock_inference.py --port 8099
    INFERENCE_SERVICE_URL=http://127.0.0.1:8099 dotnet test dotnet/tests/...

Authentication is deliberately off. This harness never provisions an API-key
store, so inheriting ``INFERENCE_AUTH_ENABLED=true`` from the shell would only
fail startup with "Authentication requires a SQLite API-key store". The setting
is stated here instead of inherited, and a shell that asks for authentication is
told that it is ignored.

This is a test harness, not a production entry point.
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from fastapi import FastAPI

ROOT = Path(__file__).resolve().parents[1]
for entry in (ROOT / "src", ROOT):
    if str(entry) not in sys.path:
        sys.path.insert(0, str(entry))


def build_app() -> FastAPI:
    """Build the harness app with authentication stated, never inherited."""
    from inference.configuration.settings import (
        AirLLMSettings,
        ColibriSettings,
        ServiceSettings,
    )
    from inference.main import create_app
    from tests.mocks.providers import MockProvider

    # The settings model is the source of truth for how the environment asked
    # for authentication: it parses every spelling of a true boolean and any
    # ``.env`` file too, which a hand-rolled environment check would miss.
    inherited = ServiceSettings(
        log_level="WARNING",
        airllm=AirLLMSettings(enabled=False),
        colibri=ColibriSettings(enabled=False),
    )
    if inherited.auth_enabled:
        print(
            "note: this environment enables authentication, but this harness has no "
            "API-key store; authentication is disabled and a bearer token is "
            "ignored",
            file=sys.stderr,
        )
    settings = inherited.model_copy(update={"auth_enabled": False})
    return create_app(settings, providers=[MockProvider()])


def main(argv: list[str] | None = None) -> int:
    import uvicorn

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8099)
    args = parser.parse_args(argv)

    uvicorn.run(build_app(), host=args.host, port=args.port, log_level="warning")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
