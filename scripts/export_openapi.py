"""Export the OpenAPI document the C# client is generated from.

    python scripts/export_openapi.py

Run it after changing a contract or a route, then commit ``openapi.json`` with
the change. ``tests/unit/test_openapi_contract.py`` fails when they drift.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "src"))

from inference.main import create_app  # noqa: E402


def render() -> str:
    schema = create_app().openapi()
    return json.dumps(schema, indent=2, sort_keys=True) + "\n"


def main() -> int:
    target = ROOT / "openapi.json"
    target.write_text(render(), encoding="utf-8")
    print(f"Wrote {target}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
