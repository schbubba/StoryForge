"""Shared helpers for building isolated test settings and apps."""

from __future__ import annotations

import socket
import threading
from collections.abc import Iterator, Sequence
from contextlib import contextmanager

from fastapi.testclient import TestClient

from inference.configuration.settings import AirLLMSettings, ColibriSettings, ServiceSettings
from inference.main import create_app
from inference.providers.base import InferenceProvider


def make_settings(**overrides) -> ServiceSettings:
    values: dict = {
        "airllm": AirLLMSettings(_env_file=None, enabled=False),
        "colibri": ColibriSettings(_env_file=None, enabled=False),
        # A test run must not read the developer's own override directory.
        "integrations_path": "",
        "model_cache_ttl_seconds": 0.0,
        "provider_health_cache_seconds": 0.0,
        "log_level": "WARNING",
    }
    values.update(overrides)
    return ServiceSettings(_env_file=None, **values)


def make_app(providers: Sequence[InferenceProvider], **overrides):
    return create_app(make_settings(**overrides), providers)


def make_client(providers: Sequence[InferenceProvider], **overrides) -> TestClient:
    return TestClient(make_app(providers, **overrides))


@contextmanager
def unresponsive_server() -> Iterator[str]:
    """Accept TCP connections but never send a response.

    ``httpx.MockTransport`` handlers are synchronous and cannot exercise read
    timeouts, so timeout tests need a real socket that accepts and stays silent.
    """
    listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    listener.bind(("127.0.0.1", 0))
    listener.listen()
    listener.settimeout(0.1)
    connections: list[socket.socket] = []
    stop = threading.Event()

    def serve() -> None:
        while not stop.is_set():
            try:
                connection, _ = listener.accept()
            except TimeoutError:
                continue
            except OSError:
                break
            connections.append(connection)

    thread = threading.Thread(target=serve, name="unresponsive-server", daemon=True)
    thread.start()
    try:
        yield f"http://127.0.0.1:{listener.getsockname()[1]}"
    finally:
        stop.set()
        try:
            listener.close()
        except OSError:
            pass
        for connection in connections:
            try:
                connection.close()
            except OSError:
                pass
        thread.join(timeout=1.0)
