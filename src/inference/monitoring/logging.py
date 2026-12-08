"""Logging setup.

Standard library only. Supports plain or JSON output, request-scoped context
fields, and a small redaction helper so provider URLs and keys do not end up in
logs.
"""

from __future__ import annotations

import json
import logging
import re
import sys
from contextvars import ContextVar, Token
from typing import Any

_CONTEXT: ContextVar[dict[str, Any] | None] = ContextVar(
    "inference_log_context", default=None
)
_HANDLER_FLAG = "_inference_handler"

_SECRET_PATTERNS = (
    re.compile(r"(?i)(authorization\s*[:=]\s*bearer\s+)[^\s,;\"']+"),
    re.compile(r"(?i)((?:api[_-]?key|token|secret)\s*[:=]\s*)[^\s,;\"']+"),
    re.compile(r"(?i)(x-api-key\s*[:=]\s*)[^\s,;\"']+"),
)


def redact(value: str) -> str:
    """Remove credential-looking fragments from a log line."""
    redacted = value
    for pattern in _SECRET_PATTERNS:
        redacted = pattern.sub(r"\1***", redacted)
    return redacted


def bind_log_context(**values: Any) -> Token:
    current = dict(_CONTEXT.get() or {})
    current.update(values)
    return _CONTEXT.set(current)


def clear_log_context(token: Token | None = None) -> None:
    if token is not None:
        try:
            _CONTEXT.reset(token)
        except ValueError:
            # Best-effort cleanup: an async generator's close is sometimes run by
            # the loop's finalizer in a copied context, where this token is not
            # valid. There is nothing to restore there.
            pass
    else:
        _CONTEXT.set(None)


def current_log_context() -> dict[str, Any]:
    return dict(_CONTEXT.get() or {})


class _ContextFilter(logging.Filter):
    def filter(self, record: logging.LogRecord) -> bool:  # noqa: A003 - stdlib name
        for key, value in (_CONTEXT.get() or {}).items():
            if not hasattr(record, key):
                setattr(record, key, value)
        return True


class PlainFormatter(logging.Formatter):
    def format(self, record: logging.LogRecord) -> str:
        base = super().format(record)
        context = _CONTEXT.get()
        if context:
            suffix = " ".join(f"{key}={value}" for key, value in sorted(context.items()))
            return redact(f"{base} [{suffix}]")
        return redact(base)


class JsonFormatter(logging.Formatter):
    _RESERVED = frozenset(vars(logging.makeLogRecord({})).keys())

    def format(self, record: logging.LogRecord) -> str:
        payload: dict[str, Any] = {
            "timestamp": self.formatTime(record, "%Y-%m-%dT%H:%M:%S%z"),
            "level": record.levelname,
            "logger": record.name,
            "message": redact(record.getMessage()),
        }
        for key, value in vars(record).items():
            if key not in self._RESERVED and not key.startswith("_"):
                payload[key] = value
        if record.exc_info:
            payload["exception"] = redact(self.formatException(record.exc_info))
        return json.dumps(payload, default=str)


def configure_logging(level: str = "INFO", json_output: bool = False) -> None:
    """Configure a single stdout handler without disturbing other handlers."""
    root = logging.getLogger()
    for handler in list(root.handlers):
        if getattr(handler, _HANDLER_FLAG, False):
            root.removeHandler(handler)

    handler = logging.StreamHandler(stream=sys.stdout)
    setattr(handler, _HANDLER_FLAG, True)
    handler.addFilter(_ContextFilter())
    if json_output:
        handler.setFormatter(JsonFormatter())
    else:
        handler.setFormatter(
            PlainFormatter("%(asctime)s %(levelname)-8s %(name)s: %(message)s")
        )
    root.addHandler(handler)
    if root.level == logging.NOTSET or root.level > logging.getLevelName(level):
        root.setLevel(level)


def uvicorn_log_level(level: str) -> str:
    """Return the uvicorn spelling of a validated service log level.

    uvicorn's table has no ``notset`` entry, so that value maps to ``debug``;
    Python logging still keeps the NOTSET threshold from ``configure_logging``.
    """
    normalised = level.strip().upper()
    return "debug" if normalised == "NOTSET" else normalised.lower()


def get_logger(name: str) -> logging.Logger:
    return logging.getLogger(name)
