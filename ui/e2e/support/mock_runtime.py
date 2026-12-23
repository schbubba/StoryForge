"""Run the real inference app with the deterministic mock provider for browser E2E.

Unlike scripts/serve_mock_inference.py (the live-boundary unit harness), this
launcher opens the SQLite runtime configuration so the host's provider
settings and readiness routes work like they do in a real installation.
It is a test-only entry point and never enables authentication.
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
for entry in (ROOT / "src", ROOT):
    if str(entry) not in sys.path:
        sys.path.insert(0, str(entry))


def build_app():
    from inference.configuration.settings import ServiceSettings
    from inference.main import create_app
    from tests.mocks.providers import MockProvider, make_model

    settings = ServiceSettings(log_level="WARNING").model_copy(
        update={"auth_enabled": False}
    )
    provider = MockProvider(
        models=[
            make_model(
                max_output_tokens=32768,
                context_window=32768,
            )
        ]
    )
    return create_app(
        settings,
        providers=[provider],
        enable_database=True,
    )


def main() -> int:
    import uvicorn

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8099)
    args = parser.parse_args()
    uvicorn.run(
        build_app(),
        host=args.host,
        port=args.port,
        log_level="warning",
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
