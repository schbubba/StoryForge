"""Deterministic checks for the reliability benchmark's parsing and thresholds."""

from __future__ import annotations

import importlib.util
from pathlib import Path
from types import ModuleType

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "reliability_benchmark.py"


def _load_benchmark() -> ModuleType:
    spec = importlib.util.spec_from_file_location("reliability_benchmark", SCRIPT)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


benchmark = _load_benchmark()


def _passing_measurements() -> dict:
    return {
        "load": {
            "error_rate": 0.0,
            "latency": {"p95_ms": 100.0, "p99_ms": 200.0},
        },
        "uploads": {"error_rate": 0.0},
        "serialization": {"max_parallel_steps": 1},
        "failure_injection": {"failures": 0},
        "database_busy": {"failures": 0},
        "integrity": {"failures": 0},
        "sse": {"failures": 0},
        "restart": {"failures": 0},
    }


def test_percentile_and_summary_handle_empty_and_ordered_values() -> None:
    assert benchmark.percentile([], 0.95) == 0.0
    assert benchmark.percentile([10, 20, 30, 40, 50], 0.50) == 30.0
    assert benchmark.percentile([10, 20, 30, 40, 50], 0.95) == 50.0
    summary = benchmark.summarize_latencies([5.0, 15.0, 25.0])
    assert summary["count"] == 3
    assert summary["min_ms"] == 5.0
    assert summary["p50_ms"] == 15.0
    assert summary["max_ms"] == 25.0
    assert benchmark.summarize_latencies([])["count"] == 0


def test_thresholds_pass_when_every_budget_holds() -> None:
    assert benchmark.evaluate_thresholds(_passing_measurements()) == []


def test_thresholds_report_each_violation() -> None:
    measurements = _passing_measurements()
    measurements["load"] = {
        "error_rate": 0.05,
        "latency": {"p95_ms": 9000.0, "p99_ms": 12000.0},
    }
    measurements["uploads"] = {"error_rate": 0.25}
    measurements["serialization"] = {"max_parallel_steps": 2}
    measurements["failure_injection"] = {"failures": 1}
    measurements["database_busy"] = {"failures": 1}
    measurements["integrity"] = {"failures": 1}
    measurements["sse"] = {"failures": 1}
    measurements["restart"] = {"failures": 1}
    violations = benchmark.evaluate_thresholds(measurements)
    joined = "\n".join(violations)
    assert "load error rate" in joined
    assert "load p95_ms" in joined
    assert "load p99_ms" in joined
    assert "upload error rate" in joined
    assert "max parallel steps" in joined
    assert "failure-injection checks failed" in joined
    assert "database busy-lock checks failed" in joined
    assert "integrity failures" in joined
    assert "SSE reconnect failures" in joined
    assert "restart recovery failures" in joined


def test_sanitize_text_removes_token_and_absolute_paths() -> None:
    replacements = {"C:\\Users\\test\\storyforge": "<temp>"}
    text = (
        "token "
        + benchmark.RUNTIME_TOKEN
        + " in C:\\Users\\test\\storyforge\\data"
    )
    sanitized = benchmark.sanitize_text(text, replacements)
    assert benchmark.RUNTIME_TOKEN not in sanitized
    assert "C:\\Users\\test\\storyforge" not in sanitized
    assert "<redacted>" in sanitized
    assert "<temp>" in sanitized
    nested = benchmark.sanitize_value(
        {"message": text, "items": [text]}, replacements
    )
    assert benchmark.RUNTIME_TOKEN not in str(nested)
    assert "C:\\Users\\test\\storyforge" not in str(nested)
