"""A small, dependency-free metrics registry.

Counters and histograms (sum/count) keyed by label sets, rendered in Prometheus
text exposition format. Enough to observe provider usage without adding a
metrics framework and its background machinery.
"""

from __future__ import annotations

import math
import threading
from collections import defaultdict
from collections.abc import Iterable, Mapping

MetricKey = tuple[str, tuple[tuple[str, str], ...]]


def _key(name: str, labels: Mapping[str, str] | None) -> MetricKey:
    normalised = tuple(sorted((str(k), str(v)) for k, v in (labels or {}).items()))
    return name, normalised


def _render_labels(labels: tuple[tuple[str, str], ...]) -> str:
    if not labels:
        return ""
    inner = ",".join(f'{key}="{value}"' for key, value in labels)
    return "{" + inner + "}"


class MetricsRegistry:
    """Thread-safe counters and histograms."""

    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._counters: dict[MetricKey, float] = defaultdict(float)
        self._histograms: dict[MetricKey, tuple[float, int]] = {}
        self._counter_help: dict[str, str] = {}
        self._histogram_help: dict[str, str] = {}

    # -- recording ---------------------------------------------------------
    def increment(
        self,
        name: str,
        labels: Mapping[str, str] | None = None,
        value: float = 1.0,
        *,
        help_text: str | None = None,
    ) -> None:
        if help_text:
            self._counter_help[name] = help_text
        with self._lock:
            self._counters[_key(name, labels)] += value

    def observe(
        self,
        name: str,
        value: float,
        labels: Mapping[str, str] | None = None,
        *,
        help_text: str | None = None,
    ) -> None:
        if help_text:
            self._histogram_help[name] = help_text
        if math.isnan(value) or math.isinf(value):
            return
        key = _key(name, labels)
        with self._lock:
            total, count = self._histograms.get(key, (0.0, 0))
            self._histograms[key] = (total + value, count + 1)

    # -- inspection --------------------------------------------------------
    def counter(self, name: str, labels: Mapping[str, str] | None = None) -> float:
        with self._lock:
            return self._counters.get(_key(name, labels), 0.0)

    def histogram(self, name: str, labels: Mapping[str, str] | None = None) -> tuple[float, int]:
        with self._lock:
            return self._histograms.get(_key(name, labels), (0.0, 0))

    def counter_names(self) -> Iterable[str]:
        with self._lock:
            return [name for name, _ in self._counters]

    def reset(self) -> None:
        with self._lock:
            self._counters.clear()
            self._histograms.clear()

    def render(self) -> str:
        """Render as Prometheus text exposition (version 0.0.4)."""
        lines: list[str] = []
        with self._lock:
            counters = dict(self._counters)
            histograms = dict(self._histograms)
            counter_help = dict(self._counter_help)
            histogram_help = dict(self._histogram_help)

        for name in sorted({metric for metric, _ in counters}):
            metric_name = _sanitise(name)
            lines.append(f"# HELP {metric_name} {counter_help.get(name, name)}")
            lines.append(f"# TYPE {metric_name} counter")
            for (metric, labels), value in sorted(counters.items()):
                if metric != name:
                    continue
                number = int(value) if float(value).is_integer() else value
                lines.append(f"{metric_name}{_render_labels(labels)} {number}")

        for name in sorted({metric for metric, _ in histograms}):
            metric_name = _sanitise(name)
            lines.append(f"# HELP {metric_name} {histogram_help.get(name, name)}")
            lines.append(f"# TYPE {metric_name} summary")
            for (metric, labels), (total, count) in sorted(histograms.items()):
                if metric != name:
                    continue
                lines.append(f"{metric_name}_sum{_render_labels(labels)} {total}")
                lines.append(f"{metric_name}_count{_render_labels(labels)} {count}")

        return "\n".join(lines) + ("\n" if lines else "")


def _sanitise(name: str) -> str:
    return "".join(char if char.isalnum() or char in "_:" else "_" for char in name)
