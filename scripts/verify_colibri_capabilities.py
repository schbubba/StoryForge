"""Verify Colibri's optional capabilities against the configured live engine.

Examples:
    python scripts/verify_colibri_capabilities.py
    python scripts/verify_colibri_capabilities.py --model glm-4.6 --output evidence.json

The output is evidence only. It does not edit configuration or advertise
anything; copy passing model patterns into the matching
``INFERENCE_COLIBRI_*_CAPABLE_MODELS`` settings.
"""

from __future__ import annotations

import argparse
import asyncio
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))

from inference.configuration.settings import ServiceSettings  # noqa: E402
from inference.integrations import (  # noqa: E402
    KNOWN_ADAPTERS,
    load_file,
    shipped_catalog,
)
from inference.integrations.routes import Routes  # noqa: E402
from inference.providers.openai_compatible.client import (  # noqa: E402
    OpenAIHTTPClient,
)
from inference.providers.openai_compatible.verification import (  # noqa: E402
    verify_model,
)


def _write_report(path: str, text: str) -> None:
    """Blocking on purpose; :func:`run` hands this to ``asyncio.to_thread``."""
    Path(path).write_text(text + "\n", encoding="utf-8")


async def run(args: argparse.Namespace) -> int:
    settings = ServiceSettings()
    definition = load_file(
        shipped_catalog() / "inference" / "colibri" / "integration.yaml",
        adapters=KNOWN_ADAPTERS,
    ).definition
    if not settings.colibri.base_url:
        print(
            "INFERENCE_COLIBRI_BASE_URL is not configured; nothing to verify.",
            file=sys.stderr,
        )
        return 2
    routes = Routes.from_definition(definition)
    client = OpenAIHTTPClient(
        base_url=settings.colibri.base_url,
        chat_path=routes.chat,
        models_path=routes.models,
        health_path=routes.health,
        api_key=settings.colibri.api_key,
        timeout=settings.colibri.request_timeout_seconds,
        connect_timeout=settings.colibri.connect_timeout_seconds,
        health_timeout=settings.colibri.health_timeout_seconds,
        discovery_timeout=settings.colibri.discovery_timeout_seconds,
        verify_tls=settings.colibri.verify_tls,
        provider_id="colibri",
        provider_name=settings.colibri.display_name,
    )
    try:
        health = await client.health()
        version = str(health.body.get("version") or "unknown")
        models = (
            [args.model]
            if args.model
            else [str(entry["id"]) for entry in await client.list_models()]
        )
        records = [
            (
                await verify_model(client, model_id, engine_version=version)
            ).as_dict()
            for model_id in models
        ]
    finally:
        await client.aclose()

    payload = {"engine_version": version, "models": records}
    text = json.dumps(payload, indent=2)
    if args.output:
        await asyncio.to_thread(_write_report, args.output, text)
        print(f"Wrote {args.output}")
    else:
        print(text)
    return 0 if all(
        result["passed"]
        for record in records
        for result in record["results"]
    ) else 1


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--model", help="Verify one model id instead of every model")
    parser.add_argument("--output", help="Write JSON evidence to this path")
    return asyncio.run(run(parser.parse_args()))


if __name__ == "__main__":
    raise SystemExit(main())
