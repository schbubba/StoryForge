"""Availability of the optional media engines.

An optional engine is a heavy import, so the catalog asks one question: can this
engine run here? The answer is logged when the catalog is built and returned, so
a missing engine is both diagnosable in the log and explainable in the
capability report.
"""

from __future__ import annotations

import importlib
import logging

from ..monitoring.logging import get_logger

logger = get_logger(__name__)


def _unavailable(
    engine_id: str,
    module: str,
    reason: str,
    detail: str,
    diagnostic: str | None = None,
) -> str:
    """Log why an optional engine cannot run, and return the short reason.

    ``detail`` is published in the capability report, so it names the cause and
    nothing else. ``diagnostic`` carries the upstream error text, which stays in
    the log like every other piece of engine diagnostics.
    """
    # An extra that is not installed is the normal state of an optional engine;
    # anything else means an install exists but cannot supply the engine.
    level = logging.INFO if reason == "not_installed" else logging.WARNING
    message = f"Optional media engine '{engine_id}' is unavailable: {detail}"
    if diagnostic:
        message = f"{message} ({diagnostic})"
    logger.log(
        level,
        "%s",
        message,
        extra={"engine_id": engine_id, "package": module, "reason": reason},
    )
    return detail


def optional_engine_reason(engine_id: str, module: str, symbol: str) -> str | None:
    """``None`` when ``module`` exports ``symbol``, else why it does not.

    The probe imports the package once, when the catalog is built, so an
    installed extra pays its import at startup rather than on the first request.
    The reason is short and stable so the capability report can publish it; the
    underlying error text is logged and never put on the wire.
    """
    try:
        imported = importlib.import_module(module)
    except ModuleNotFoundError as exc:
        missing = exc.name
        if missing is not None and (module == missing or module.startswith(f"{missing}.")):
            return _unavailable(
                engine_id, module, "not_installed", f"the '{module}' package is not installed"
            )
        if missing is not None:
            return _unavailable(
                engine_id,
                module,
                "missing_dependency",
                f"'{module}' needs '{missing}', which is not installed",
            )
        return _unavailable(
            engine_id,
            module,
            "import_failed",
            f"importing '{module}' failed",
            diagnostic=str(exc),
        )
    except Exception as exc:  # noqa: BLE001 - a broken optional install is unavailable
        return _unavailable(
            engine_id,
            module,
            "import_failed",
            f"importing '{module}' failed",
            diagnostic=str(exc),
        )

    try:
        exported = getattr(imported, symbol)
    except Exception as exc:  # noqa: BLE001 - a lazy module may refuse the export
        # A lazy package (diffusers, transformers) raises from __getattr__ for a
        # name it does not have; that is a missing engine, not a crash.
        return _unavailable(
            engine_id,
            module,
            "missing_symbol",
            f"'{module}' does not provide '{symbol}'",
            diagnostic=str(exc),
        )

    if exported is None:
        return _unavailable(
            engine_id, module, "missing_symbol", f"'{module}' does not provide '{symbol}'"
        )
    return None


def optional_engine_available(engine_id: str, module: str, symbol: str) -> bool:
    """Whether ``module`` exports ``symbol``; the reason is logged when it does not."""
    return optional_engine_reason(engine_id, module, symbol) is None


__all__ = ["optional_engine_available", "optional_engine_reason"]
