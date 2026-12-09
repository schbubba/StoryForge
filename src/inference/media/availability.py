"""Availability of the optional media engines.

An optional engine is a heavy import, so the catalog asks one question: can this
engine run here? The reason it cannot is logged when the catalog is built, so a
missing engine is diagnosable instead of just absent from the catalog.
"""

from __future__ import annotations

import importlib
import logging

from ..monitoring.logging import get_logger

logger = get_logger(__name__)


def _report_unavailable(engine_id: str, module: str, reason: str, detail: str) -> None:
    """Log why an optional engine cannot run, at a level that fits the reason."""
    # An extra that is not installed is the normal state of an optional engine;
    # anything else means an install exists but cannot supply the engine.
    level = logging.INFO if reason == "not_installed" else logging.WARNING
    logger.log(
        level,
        "Optional media engine '%s' is unavailable: %s",
        engine_id,
        detail,
        extra={"engine_id": engine_id, "package": module, "reason": reason},
    )


def optional_engine_available(engine_id: str, module: str, symbol: str) -> bool:
    """Whether ``module`` exports ``symbol``, logging why not when it does not.

    The probe imports the package once, when the catalog is built, so an
    installed extra pays its import at startup rather than on the first request.
    """
    try:
        imported = importlib.import_module(module)
    except ModuleNotFoundError as exc:
        missing = exc.name
        if missing is not None and (module == missing or module.startswith(f"{missing}.")):
            _report_unavailable(
                engine_id, module, "not_installed", f"the '{module}' package is not installed"
            )
        elif missing is not None:
            _report_unavailable(
                engine_id,
                module,
                "missing_dependency",
                f"'{module}' needs '{missing}', which is not installed",
            )
        else:
            _report_unavailable(
                engine_id, module, "import_failed", f"importing '{module}' failed ({exc})"
            )
        return False
    except Exception as exc:  # noqa: BLE001 - a broken optional install is unavailable
        _report_unavailable(
            engine_id, module, "import_failed", f"importing '{module}' failed ({exc})"
        )
        return False

    try:
        exported = getattr(imported, symbol)
    except Exception as exc:  # noqa: BLE001 - a lazy module may refuse the export
        # A lazy package (diffusers, transformers) raises from __getattr__ for a
        # name it does not have; that is a missing engine, not a crash.
        _report_unavailable(
            engine_id,
            module,
            "missing_symbol",
            f"'{module}' does not provide '{symbol}' ({exc})",
        )
        return False

    if exported is None:
        _report_unavailable(
            engine_id, module, "missing_symbol", f"'{module}' does not provide '{symbol}'"
        )
        return False
    return True


__all__ = ["optional_engine_available"]
