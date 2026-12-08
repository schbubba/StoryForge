"""Every accepted ``log_level`` must be usable when uvicorn starts.

``ServiceSettings`` accepts ``NOTSET`` for Python logging, but uvicorn's level
table has no ``notset`` entry, so forwarding the setting crashed startup with
``KeyError: 'notset'`` instead of naming the setting.
"""

from __future__ import annotations

import logging
from collections.abc import Iterator

import pytest
import uvicorn
from uvicorn.config import LOG_LEVELS as UVICORN_LOG_LEVELS

from inference.configuration.settings import LOG_LEVELS, ServiceSettings


@pytest.fixture(autouse=True)
def _restore_root_logger() -> Iterator[None]:
    # main() configures the root logger; leave it as the test found it.
    root = logging.getLogger()
    handlers = list(root.handlers)
    level = root.level
    yield
    for handler in list(root.handlers):
        if handler not in handlers:
            root.removeHandler(handler)
    root.setLevel(level)


@pytest.mark.parametrize("level", sorted(LOG_LEVELS))
def test_main_forwards_a_uvicorn_supported_level(
    monkeypatch: pytest.MonkeyPatch, level: str
) -> None:
    monkeypatch.setenv("INFERENCE_LOG_LEVEL", level)
    forwarded: list[str] = []
    monkeypatch.setattr(
        uvicorn, "run", lambda *args, **kwargs: forwarded.append(kwargs["log_level"])
    )

    from inference import main as entrypoint

    entrypoint.main()

    expected = "debug" if level == "NOTSET" else level.lower()
    assert forwarded == [expected]
    # uvicorn looked the value up in this table and raised KeyError before the
    # translation existed.
    assert forwarded[0] in UVICORN_LOG_LEVELS


def test_an_unknown_log_level_names_the_setting() -> None:
    with pytest.raises(ValueError, match="log_level must be one of"):
        ServiceSettings(_env_file=None, log_level="LOUD")
