import asyncio
import time

import pytest

from inference.configuration.settings import ColibriSettings
from inference.contracts import HealthStatus
from inference.contracts.exceptions import ProviderTimeoutError
from inference.providers.openai_compatible.adapter import OpenAICompatibleProvider
from inference.services.container import build_container
from tests.support import (
    COLIBRI_ROUTES,
    make_client,
    make_settings,
    unresponsive_server,
)


def _colibri_settings(url: str) -> ColibriSettings:
    return ColibriSettings(
        _env_file=None,
        base_url=url,
        request_timeout_seconds=300.0,
        health_timeout_seconds=0.1,
        discovery_timeout_seconds=0.1,
        connect_timeout_seconds=0.1,
        max_tokens_field="max_tokens",
        json_schema_supported=False,
        degraded_on_503=True,
        per_model_capabilities=True,
        excluded_model_patterns=[],
    )


@pytest.mark.asyncio
async def test_health_uses_short_timeout_against_unresponsive_server():
    with unresponsive_server() as url:
        provider = OpenAICompatibleProvider(
            _colibri_settings(url), provider_id="colibri", routes=COLIBRI_ROUTES
        )
        try:
            started = time.monotonic()
            report = await provider.health()
            elapsed = time.monotonic() - started
        finally:
            await provider.shutdown()

    assert report.status is HealthStatus.UNHEALTHY
    assert "timed out" in (report.message or "").lower()
    assert url not in report.model_dump_json()
    assert "base_url" not in report.model_dump_json()
    assert elapsed < 1.0


@pytest.mark.asyncio
async def test_discovery_uses_bounded_timeout_against_unresponsive_server():
    with unresponsive_server() as url:
        provider = OpenAICompatibleProvider(
            _colibri_settings(url), provider_id="colibri", routes=COLIBRI_ROUTES
        )
        try:
            started = time.monotonic()
            with pytest.raises(ProviderTimeoutError):
                await provider.discover_models()
            elapsed = time.monotonic() - started
        finally:
            await provider.shutdown()

    assert elapsed < 1.0


@pytest.mark.asyncio
async def test_startup_is_bounded_when_colibri_discovery_hangs():
    with unresponsive_server() as url:
        colibri = _colibri_settings(url)
        provider = OpenAICompatibleProvider(
            colibri, provider_id="colibri", routes=COLIBRI_ROUTES
        )
        settings = make_settings(colibri=colibri, model_cache_ttl_seconds=0.0)

        started = time.monotonic()
        container = await asyncio.wait_for(build_container(settings, [provider]), timeout=2.0)
        elapsed = time.monotonic() - started
        await container.aclose()

    assert elapsed < 1.0


def test_metadata_route_is_bounded_when_colibri_health_hangs():
    with unresponsive_server() as url:
        provider = OpenAICompatibleProvider(
            _colibri_settings(url), provider_id="colibri", routes=COLIBRI_ROUTES
        )
        with make_client([provider], model_cache_ttl_seconds=0.0) as client:
            started = time.monotonic()
            response = client.get("/v1/providers")
            elapsed = time.monotonic() - started

    assert response.status_code == 200
    assert url not in response.text
    assert "base_url" not in response.text
    assert elapsed < 2.0
