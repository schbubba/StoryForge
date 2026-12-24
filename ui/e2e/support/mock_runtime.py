"""Run the real inference app with the deterministic mock provider for browser E2E.

Unlike scripts/serve_mock_inference.py (the live-boundary unit harness), this
launcher opens the SQLite runtime configuration so the host's provider
settings and readiness routes work like they do in a real installation.
It is a test-only entry point and never enables authentication.

Pass ``--catalog-providers`` to build providers from the integration catalog
with no injected mock provider. The runtime then reports the installed
providers (all disabled without credentials), which the host needs for the
provider settings and connections pages.
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
for entry in (ROOT / "src", ROOT):
    if str(entry) not in sys.path:
        sys.path.insert(0, str(entry))


def build_app(*, catalog_providers: bool = False):
    from inference.configuration.settings import ServiceSettings
    from inference.main import create_app

    settings = ServiceSettings(log_level="WARNING").model_copy(
        update={"auth_enabled": False}
    )
    providers = None
    if not catalog_providers:
        from tests.mocks.providers import MockProvider, make_model

        providers = [
            MockProvider(
                models=[
                    make_model(
                        max_output_tokens=32768,
                        context_window=32768,
                    )
                ]
            )
        ]
    return create_app(
        settings,
        providers=providers,
        enable_database=True,
    )


def main() -> int:
    import uvicorn

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8099)
    parser.add_argument(
        "--catalog-providers",
        action="store_true",
        help=(
            "Build providers from the integration catalog instead of "
            "injecting the deterministic mock provider."
        ),
    )
    args = parser.parse_args()
    uvicorn.run(
        build_app(catalog_providers=args.catalog_providers),
        host=args.host,
        port=args.port,
        log_level="warning",
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
