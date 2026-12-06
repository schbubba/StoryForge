"""Serve the inference API with the deterministic in-process mock provider.

The .NET live boundary test needs a real HTTP and SSE service, but it must not
require a GPU, a downloaded model, AirLLM or Colibri. This script starts the
real FastAPI application with the mock provider the Python test suite already
uses, so the C# client is exercised against the real routes, serialisers and SSE
encoder:

    python scripts/serve_mock_inference.py --port 8099
    INFERENCE_SERVICE_URL=http://127.0.0.1:8099 dotnet test dotnet/tests/...

This is a test harness, not a production entry point.
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
for entry in (ROOT / "src", ROOT):
    if str(entry) not in sys.path:
        sys.path.insert(0, str(entry))


def main(argv: list[str] | None = None) -> int:
    import uvicorn

    from inference.configuration.settings import (
        AirLLMSettings,
        ColibriSettings,
        ServiceSettings,
    )
    from inference.main import create_app
    from tests.mocks.providers import MockProvider

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8099)
    args = parser.parse_args(argv)

    settings = ServiceSettings(
        log_level="WARNING",
        airllm=AirLLMSettings(enabled=False),
        colibri=ColibriSettings(enabled=False),
    )
    app = create_app(settings, providers=[MockProvider()])
    uvicorn.run(app, host=args.host, port=args.port, log_level="warning")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
