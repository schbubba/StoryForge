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
import threading
import time
from contextvars import ContextVar, Token
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from ..contracts.diagnostics import (
    is_secret_field as _is_secret_field,
)
from ..contracts.diagnostics import (
    redact,
    redact_data,
)

_CONTEXT: ContextVar[dict[str, Any] | None] = ContextVar(
    "inference_log_context", default=None
)
_UNSAFE_PATH_RE = re.compile(
    r'(?<![A-Za-z0-9:/])(?:[A-Za-z]:[\\/]|/)(?:[^\s"\'<>]*)'
)


def _scrub_paths(text: str) -> str:
    return _UNSAFE_PATH_RE.sub("<path>", text)


def _scrub_data(value: Any) -> Any:
    if isinstance(value, str):
        return _scrub_paths(value)
    if isinstance(value, dict):
        return {key: _scrub_data(item) for key, item in value.items()}
    if isinstance(value, (list, tuple)):
        return [_scrub_data(item) for item in value]
    return value
_HANDLER_FLAG = "_inference_handler"
_WRITE_FAILURES = 0
_WRITE_LOCK = threading.Lock()


def log_write_failure_count() -> int:
    """Number of runtime log-file write/rotation failures swallowed so far."""
    return _WRITE_FAILURES


def reset_log_write_failure_count() -> None:
    global _WRITE_FAILURES
    with _WRITE_LOCK:
        _WRITE_FAILURES = 0


def _record_log_write_failure() -> None:
    global _WRITE_FAILURES
    with _WRITE_LOCK:
        _WRITE_FAILURES += 1


def _cleanup_runtime_logs(directory: Path, retention_days: int) -> None:
    """Delete expired runtime JSONL logs; failures are ignored."""
    cutoff = time.time() - max(1, retention_days) * 86400
    try:
        for path in directory.glob("runtime*.jsonl*"):
            try:
                if path.is_file() and path.stat().st_mtime < cutoff:
                    path.unlink()
            except OSError:
                continue
    except OSError:
        return


class JsonlFileHandler(logging.Handler):
    """Best-effort rotating redacted JSONL sink for runtime support logs."""

    def __init__(
        self,
        *,
        path: Path | None = None,
        directory: Path | None = None,
        retention_days: int = 14,
        max_bytes: int = 20_000_000,
        backup_count: int = 5,
    ) -> None:
        super().__init__()
        if path is None and directory is None:
            raise ValueError("path or directory is required")
        self._path = path
        self._directory = directory
        self._retention_days = max(1, retention_days)
        self._max_bytes = max(1024, max_bytes)
        self._backup_count = max(1, backup_count)
        self._last_cleanup = 0.0
        self._current_path: Path | None = path
        self.setFormatter(JsonFormatter())
        self.addFilter(_ContextFilter())

    def _target_path(self) -> Path:
        if self._directory is not None:
            return self._directory / f"runtime-{datetime.now(UTC):%Y%m%d}.jsonl"
        assert self._path is not None
        return self._path

    def emit(self, record: logging.LogRecord) -> None:  # noqa: D401 - stdlib API
        try:
            line = self.format(record) + "\n"
            target = self._target_path()
            target.parent.mkdir(parents=True, exist_ok=True)
            encoded = line.encode("utf-8", errors="replace")
            self._rotate_if_needed(target, len(encoded))
            with target.open("ab") as stream:
                stream.write(encoded)
            now = time.time()
            if now - self._last_cleanup >= 3600:
                self._last_cleanup = now
                _cleanup_runtime_logs(target.parent, self._retention_days)
        except Exception:  # noqa: BLE001 - logging must never fail a request
            _record_log_write_failure()

    def _rotate_if_needed(self, target: Path, incoming: int) -> None:
        try:
            size = target.stat().st_size if target.exists() else 0
        except OSError:
            size = 0
        if size == 0 or size + incoming <= self._max_bytes:
            return
        try:
            oldest = target.with_name(f"{target.name}.{self._backup_count}")
            if oldest.exists():
                oldest.unlink()
            for index in range(self._backup_count - 1, 0, -1):
                source = target.with_name(f"{target.name}.{index}")
                if source.exists():
                    source.replace(target.with_name(f"{target.name}.{index + 1}"))
            target.replace(target.with_name(f"{target.name}.1"))
        except OSError:
            _record_log_write_failure()


def _redact_field(key: str, value: Any) -> Any:
    """Redact one extra field, walking containers at any depth."""
    if _is_secret_field(key):
        return "***"
    return _scrub_data(redact_data(value))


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
            suffix = " ".join(
                f"{key}={_redact_field(key, value)}"
                for key, value in sorted(context.items())
            )
            return _scrub_paths(redact(f"{base} [{suffix}]"))
        return _scrub_paths(redact(base))


class JsonFormatter(logging.Formatter):
    _RESERVED = frozenset(vars(logging.makeLogRecord({})).keys())

    def format(self, record: logging.LogRecord) -> str:
        payload: dict[str, Any] = {
            "timestamp": self.formatTime(record, "%Y-%m-%dT%H:%M:%S%z"),
            "level": record.levelname,
            "logger": record.name,
            "message": _scrub_paths(redact(record.getMessage())),
        }
        for key, value in vars(record).items():
            if key not in self._RESERVED and not key.startswith("_"):
                payload[key] = _redact_field(key, value)
        if record.exc_info:
            payload["exception"] = _scrub_paths(
                redact(self.formatException(record.exc_info))
            )
        return json.dumps(payload, default=str)


def configure_logging(
    level: str = "INFO",
    json_output: bool = False,
    *,
    log_file: str | None = None,
    log_dir: str | None = None,
    retention_days: int = 14,
    max_bytes: int = 20_000_000,
    backup_count: int = 5,
) -> None:
    """Configure stdout plus an optional redacted JSONL runtime file sink."""
    root = logging.getLogger()
    for handler in list(root.handlers):
        if getattr(handler, _HANDLER_FLAG, False):
            root.removeHandler(handler)
            try:
                handler.close()
            except Exception:  # noqa: BLE001 - replacing a broken handler
                pass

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

    file_path = (log_file or "").strip()
    directory_path = (log_dir or "").strip()
    if file_path or directory_path:
        try:
            if file_path:
                file_handler = JsonlFileHandler(
                    path=Path(file_path),
                    retention_days=retention_days,
                    max_bytes=max_bytes,
                    backup_count=backup_count,
                )
            else:
                directory = Path(directory_path)
                directory.mkdir(parents=True, exist_ok=True)
                _cleanup_runtime_logs(directory, retention_days)
                file_handler = JsonlFileHandler(
                    directory=directory,
                    retention_days=retention_days,
                    max_bytes=max_bytes,
                    backup_count=backup_count,
                )
            setattr(file_handler, _HANDLER_FLAG, True)
            root.addHandler(file_handler)
        except Exception:  # noqa: BLE001 - a missing log sink must not stop startup
            _record_log_write_failure()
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
