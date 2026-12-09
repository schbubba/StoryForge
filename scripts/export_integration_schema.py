"""Export the JSON Schema for integration definitions.

    python scripts/export_integration_schema.py

The pydantic models in ``src/inference/integrations/definition.py`` are the
schema. This script publishes them as ``schemas/integration.schema.json`` for
editors and CI. Run it after changing the models and commit the result;
``tests/unit/test_integrations.py`` fails when the two drift.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "src"))

from inference.integrations.definition import IntegrationDefinition  # noqa: E402


def render() -> str:
    document = {
        "$schema": "https://json-schema.org/draft/2020-12/schema",
        **IntegrationDefinition.model_json_schema(),
    }
    return json.dumps(document, indent=2, sort_keys=True) + "\n"


def main() -> int:
    target = ROOT / "schemas" / "integration.schema.json"
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(render(), encoding="utf-8")
    print(f"Wrote {target}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
