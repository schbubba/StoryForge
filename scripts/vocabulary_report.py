"""Build a vocabulary report from JSON lines with prompt and response text.

Each line must be an object with a string ``prompt`` and a string ``response``.
The report holds counts only; the input file is read and never copied.

Usage::

    .venv/Scripts/python scripts/vocabulary_report.py records.jsonl --top 50 --out report.json
"""

from __future__ import annotations

import argparse
import json
import sys
from collections.abc import Sequence
from pathlib import Path

from inference.analysis.vocabulary import VocabularyTracker


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("records", type=Path, help="JSON Lines file with prompt and response text")
    parser.add_argument("--top", type=int, default=None, help="Keep only the top N words")
    parser.add_argument(
        "--out", type=Path, default=None, help="Write the report here; default stdout"
    )
    return parser


def build_report(path: Path, limit: int | None = None) -> dict[str, object]:
    """Read one JSON Lines file and return the report as a JSON object."""
    tracker = VocabularyTracker()
    with path.open(encoding="utf-8") as handle:
        for number, line in enumerate(handle, start=1):
            text = line.strip()
            if not text:
                continue
            try:
                record = json.loads(text)
            except json.JSONDecodeError as exc:
                raise ValueError(f"line {number} is not JSON: {exc.msg}") from exc
            if not isinstance(record, dict):
                raise ValueError(f"line {number} is not a JSON object")
            prompt = record.get("prompt")
            response = record.get("response")
            if not isinstance(prompt, str) or not isinstance(response, str):
                raise ValueError(f"line {number} needs a string prompt and a string response")
            tracker.record(prompt, response)
    return tracker.report(limit).as_json()


def main(argv: Sequence[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        report = build_report(args.records, args.top)
    except (OSError, ValueError) as exc:
        print(f"vocabulary_report: {exc}", file=sys.stderr)
        return 1

    document = json.dumps(report, indent=2) + "\n"
    if args.out is None:
        sys.stdout.write(document)
    else:
        args.out.write_text(document, encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
