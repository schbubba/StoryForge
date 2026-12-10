"""Routes: the definition names the wire paths, and the adapter sends them.

Every test here pins the rule that a path is a per-provider fact, so the
definition is its only owner. A client holds no path of its own and has no
default to fall back on.
"""

from __future__ import annotations

from pathlib import Path

import httpx
import pytest
import yaml
from pydantic import SecretStr

import inference.providers.openai_compatible.adapter as openai_adapter
from inference.configuration.settings import ServiceSettings
from inference.contracts.exceptions import ConfigurationError
from inference.contracts.models import Locality
from inference.integrations import (
    KNOWN_ADAPTERS,
    IntegrationLoadError,
    load_catalog,
    load_text,
)
from inference.integrations.definition import IntegrationDefinition
from inference.integrations.resolver import ResolvedIntegration
from inference.integrations.routes import Routes
from inference.providers.colibri.client import ColibriHTTPClient
from inference.providers.openai_compatible.client import OpenAIHTTPClient
from inference.providers.registration import (
    ProviderConfig,
    build_openai_compatible,
    resolve_provider_configs,
)

ROOT = Path(__file__).resolve().parents[2]

#: Paths that are not the defaults, so a fallback would show as a wrong request.
CUSTOM = {"chat": "api/chat", "models": "api/models", "health": "api/status"}


def _document(**paths: str) -> str:
    """A definition whose three routes are named by the caller."""
    document = {
        "schemaVersion": 1,
        "kind": "inference",
        "id": "probe",
        "name": "Probe",
        "description": "A provider with routes of its own.",
        "version": "1.0",
        "adapter": "openai-compatible",
        "protocol": "sse",
        "endpoint": {"default": "https://probe.test/v1", "configurable": True},
        "auth": {"schemes": ["none"]},
        "capabilities": [
            {"id": "chat", "method": "POST", "path": paths.get("chat", "chat")},
            {
                "id": "list_models",
                "method": "GET",
                "path": paths.get("models", "models"),
            },
            {"id": "health", "method": "GET", "path": paths.get("health", "health")},
        ],
    }
    return yaml.safe_dump(document, sort_keys=False)


def _definition(**paths: str) -> IntegrationDefinition:
    return load_text(_document(**paths), source="probe.yaml", adapters=KNOWN_ADAPTERS).definition


def test_the_definition_supplies_each_route() -> None:
    routes = Routes.from_definition(_definition(**CUSTOM))

    assert routes.chat == "api/chat"
    assert routes.models == "api/models"
    assert routes.health == "api/status"


@pytest.mark.asyncio
async def test_the_openai_client_sends_the_declared_paths() -> None:
    routes = Routes.from_definition(_definition(**CUSTOM))
    seen: list[str] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request.url.path)
        if request.url.path.endswith("models"):
            return httpx.Response(200, json={"data": []})
        return httpx.Response(200, json={"choices": []})

    client = OpenAIHTTPClient(
        base_url="https://probe.test/v1",
        api_key=None,
        chat_path=routes.chat,
        models_path=routes.models,
        health_path=routes.health,
        transport=httpx.MockTransport(handler),
    )
    try:
        await client.health()
        await client.list_models()
        await client.chat_completion({})
    finally:
        await client.aclose()

    assert seen == ["/v1/api/status", "/v1/api/models", "/v1/api/chat"]


@pytest.mark.asyncio
async def test_the_colibri_client_sends_the_declared_paths() -> None:
    routes = Routes.from_definition(_definition(**CUSTOM))
    seen: list[str] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request.url.path)
        if request.url.path.endswith("models"):
            return httpx.Response(200, json={"data": []})
        return httpx.Response(200, json={"choices": []})

    client = ColibriHTTPClient(
        base_url="http://probe.test",
        chat_path=routes.chat,
        models_path=routes.models,
        health_path=routes.health,
        transport=httpx.MockTransport(handler),
    )
    try:
        await client.health()
        await client.list_models()
        await client.chat_completion({})
    finally:
        await client.aclose()

    assert seen == ["/api/status", "/api/models", "/api/chat"]


@pytest.mark.parametrize("name", ["colibri", "openai", "lmstudio"])
def test_each_http_definition_declares_the_three_routes(name: str) -> None:
    path = ROOT / "integrations" / "inference" / name / "integration.yaml"
    text = path.read_text(encoding="utf-8")
    loaded = load_text(text, source=f"{name}/integration.yaml", adapters=KNOWN_ADAPTERS)
    definition = loaded.definition

    routes = Routes.from_definition(definition)
    methods = {
        capability.id: capability.method for capability in definition.capabilities
    }

    assert routes.chat and routes.models and routes.health
    assert methods == {"chat": "POST", "list_models": "GET", "health": "GET"}


def test_a_definition_without_the_health_route_is_refused() -> None:
    document = {
        "schemaVersion": 1,
        "kind": "inference",
        "id": "probe",
        "name": "Probe",
        "description": "No health route.",
        "version": "1.0",
        "adapter": "openai-compatible",
        "protocol": "sse",
        "endpoint": {"default": "https://probe.test/v1"},
        "auth": {"schemes": ["none"]},
        "capabilities": [
            {"id": "chat", "method": "POST", "path": "chat/completions"},
            {"id": "list_models", "method": "GET", "path": "models"},
        ],
    }

    with pytest.raises(IntegrationLoadError) as excinfo:
        load_text(yaml.safe_dump(document), source="probe.yaml", adapters=KNOWN_ADAPTERS)

    message = str(excinfo.value)
    assert "'health'" in message
    assert "openai-compatible" in message


@pytest.mark.parametrize("path", ["/api/chat", "https://elsewhere.test/chat", "../chat"])
def test_a_path_must_stay_inside_the_endpoint(path: str) -> None:
    with pytest.raises(IntegrationLoadError) as excinfo:
        load_text(_document(chat=path), source="probe.yaml", adapters=KNOWN_ADAPTERS)

    assert "capabilities[0].path" in str(excinfo.value)


def test_a_route_must_be_a_literal_path() -> None:
    document = yaml.safe_load(_document())
    document["config"] = [{"name": "model_id"}]
    document["capabilities"][0]["path"] = "api/{model_id}/chat"

    with pytest.raises(IntegrationLoadError) as excinfo:
        load_text(yaml.safe_dump(document), source="probe.yaml", adapters=KNOWN_ADAPTERS)

    message = str(excinfo.value)
    assert "capabilities[0].path" in message
    assert "placeholder" in message


def test_a_route_must_use_the_method_the_adapter_sends() -> None:
    document = yaml.safe_load(_document())
    document["capabilities"][2]["method"] = "POST"

    with pytest.raises(IntegrationLoadError) as excinfo:
        load_text(yaml.safe_dump(document), source="probe.yaml", adapters=KNOWN_ADAPTERS)

    message = str(excinfo.value)
    assert "capabilities[2].method" in message
    assert "GET" in message


@pytest.mark.asyncio
async def test_a_provider_built_from_a_definition_sends_its_routes(monkeypatch) -> None:
    definition = _definition(**CUSTOM)
    resolved = ResolvedIntegration(
        definition=definition,
        source="probe.yaml",
        endpoint="https://probe.test/v1",
        values={},
    )
    config = ProviderConfig(
        definition_id="probe",
        adapter="openai-compatible",
        display_name="Probe",
        enabled=True,
        base_url="https://probe.test/v1",
        api_key=SecretStr("sk-test"),
        locality=Locality.CLOUD,
        resolved=resolved,
    )
    seen: list[str] = []
    real_client = openai_adapter.OpenAIHTTPClient

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request.url.path)
        return httpx.Response(200, json={"data": []})

    def factory(**kwargs) -> OpenAIHTTPClient:
        return real_client(**kwargs, transport=httpx.MockTransport(handler))

    monkeypatch.setattr(openai_adapter, "OpenAIHTTPClient", factory)
    provider = build_openai_compatible(config, ServiceSettings(_env_file=None))
    try:
        await provider.health()
    finally:
        await provider.shutdown()

    assert seen == ["/v1/api/status"]


def test_an_endpoint_that_already_carries_v1_stops_startup(tmp_path: Path) -> None:
    document = yaml.safe_load(_document())
    document["adapter"] = "colibri"
    document["endpoint"]["default"] = "https://probe.test/v1"
    directory = tmp_path / "inference" / "probe"
    directory.mkdir(parents=True)
    (directory / "integration.yaml").write_text(
        yaml.safe_dump(document), encoding="utf-8"
    )
    catalog = load_catalog(tmp_path, adapters=KNOWN_ADAPTERS)

    with pytest.raises(ConfigurationError) as excinfo:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_PROBE__ENABLED": "true"},
        )

    message = str(excinfo.value)
    assert "probe" in message
    assert "/v1" in message



def test_a_switched_off_provider_is_not_asked_about_its_endpoint(tmp_path: Path) -> None:
    document = yaml.safe_load(_document())
    document["adapter"] = "colibri"
    document["endpoint"]["default"] = "https://probe.test/v1"
    directory = tmp_path / "inference" / "probe"
    directory.mkdir(parents=True)
    (directory / "integration.yaml").write_text(
        yaml.safe_dump(document), encoding="utf-8"
    )
    catalog = load_catalog(tmp_path, adapters=KNOWN_ADAPTERS)

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None),
        catalog,
        environ={"INFERENCE_INTEGRATIONS_PROBE__ENABLED": "false"},
    )

    assert config.enabled is False
    assert config.base_url == "https://probe.test/v1"


def test_routes_refuse_a_definition_the_loader_would_have_stopped() -> None:
    definition = IntegrationDefinition(
        schemaVersion=1,
        kind="inference",
        id="probe",
        name="Probe",
        description="No health route.",
        version="1.0",
        adapter="openai-compatible",
        protocol="sse",
        endpoint={"default": "https://probe.test/v1"},
        auth={"schemes": ["none"]},
        capabilities=(
            {"id": "chat", "method": "POST", "path": "chat/completions"},
            {"id": "list_models", "method": "GET", "path": "models"},
        ),
    )

    with pytest.raises(ConfigurationError) as excinfo:
        Routes.from_definition(definition)

    assert "health" in str(excinfo.value)
