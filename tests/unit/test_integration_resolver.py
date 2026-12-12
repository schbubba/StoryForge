"""Resolving ``${...}`` references in a definition.

A definition points at deployment values instead of holding them. Resolution is
a read: the definition stays exactly as loaded, and the values it produced are
either env text or a scalar runtime setting. A reference with no value stops
startup with the definition, the field and the reference named - never a value.
"""

from __future__ import annotations

import asyncio
from pathlib import Path

import httpx
import pytest
import yaml

from inference.configuration.settings import (
    ColibriSettings,
    OpenAISettings,
    ServiceSettings,
)
from inference.contracts.exceptions import ConfigurationError
from inference.contracts.models import Locality
from inference.integrations import (
    KNOWN_ADAPTERS,
    IntegrationLoadError,
    load_catalog,
    load_text,
    resolve_integration,
)
from inference.providers.registration import (
    ProviderConfig,
    build_openai_compatible,
    resolve_provider_configs,
)
from inference.services.provider_discovery import ProviderDiscoveryService

#: The tuning every shipped HTTP definition must supply. A test definition that
#: changes ``config`` keeps these and adds its own field after them.
_TUNING = [
    {"name": "max_tokens_field", "default": "max_completion_tokens"},
    {"name": "json_schema_supported", "default": True},
    {"name": "degraded_on_503", "default": False},
    {"name": "per_model_capabilities", "default": False},
    {"name": "excluded_model_patterns", "default": ["*embedding*"]},
]


def _document(definition_id: str = "colibri", **changes) -> dict:
    document = {
        "schemaVersion": 2,
        "kind": "inference",
        "id": definition_id,
        "name": "Colibri",
        "description": "HTTP adapter for an external engine.",
        "version": "1.0",
        "adapter": "openai-compatible",
        "protocol": "sse",
        "endpoint": {"default": "http://127.0.0.1:8000", "local": True},
        "auth": {"schemes": ["none"]},
        "config": list(_TUNING),
        "capabilities": [
            {"id": "chat", "method": "POST", "path": "v1/chat/completions"},
            {"id": "list_models", "method": "GET", "path": "v1/models"},
            {"id": "health", "method": "GET", "path": "health"},
        ],
    }
    document.update(changes)
    if "config" in changes:
        overridden = {item["name"] for item in changes["config"]}
        document["config"] = [
            *changes["config"],
            *(item for item in _TUNING if item["name"] not in overridden),
        ]
    return document


def _load(document: dict) -> object:
    return load_text(
        yaml.safe_dump(document),
        source="integrations/inference/colibri/integration.yaml",
        adapters=KNOWN_ADAPTERS,
    )


def _settings() -> ServiceSettings:
    return ServiceSettings(_env_file=None)


# -- resolution -------------------------------------------------------------


def test_a_credential_reference_supplies_a_config_value() -> None:
    loaded = _load(
        _document(
            auth={
                "schemes": ["none"],
                "fields": [
                    {
                        "name": "credential",
                        "secret": False,
                        "default": "${INFERENCE_TEST_API_KEY}",
                    }
                ],
            }
        )
    )

    resolved = resolve_integration(
        loaded, settings=_settings(), environ={"INFERENCE_TEST_API_KEY": "sk-test"}
    )

    assert resolved.values["credential"].value == "sk-test"
    assert resolved.values["credential"].from_reference is True
    assert resolved.reference_values() == {"credential": "sk-test"}


def test_a_non_credential_environment_reference_is_refused() -> None:
    document = _document(config=[{"name": "device", "default": "${DEVICE}"}])

    with pytest.raises(IntegrationLoadError) as caught:
        _load(document)

    assert "only an API key or token" in str(caught.value)


def test_a_setting_reference_keeps_the_setting_type() -> None:
    loaded = _load(
        _document(
            config=[
                {
                    "name": "request_timeout_seconds",
                    "default": "${settings.colibri.request_timeout_seconds}",
                },
            ]
        )
    )

    resolved = resolve_integration(loaded, settings=_settings(), environ={})

    assert resolved.values["request_timeout_seconds"].value == 300.0
    assert resolved.reference_values() == {"request_timeout_seconds": 300.0}


def test_a_setting_reference_can_fill_the_endpoint() -> None:
    loaded = _load(
        _document(
            endpoint={
                "default": "${settings.colibri.base_url}",
                "configurable": True,
                "local": True,
            }
        )
    )
    settings = ServiceSettings(
        _env_file=None,
        colibri=ColibriSettings(
            _env_file=None, base_url="http://127.0.0.1:8123"
        ),
    )

    resolved = resolve_integration(loaded, settings=settings, environ={})

    assert resolved.endpoint == "http://127.0.0.1:8123"


def test_a_literal_default_is_not_applied_over_an_operator_setting() -> None:
    loaded = _load(_document(config=[{"name": "verify_tls", "default": False}]))

    resolved = resolve_integration(loaded, settings=_settings(), environ={})

    assert resolved.values["verify_tls"].value is False
    assert resolved.values["verify_tls"].from_reference is False
    assert resolved.reference_values() == {}


def test_the_definition_is_not_mutated() -> None:
    document = _document(
        config=[{"name": "device", "default": "${DEVICE_API_KEY}"}]
    )
    loaded = _load(document)
    before = loaded.definition.model_dump()

    resolve_integration(
        loaded, settings=_settings(), environ={"DEVICE_API_KEY": "cpu"}
    )

    assert loaded.definition.model_dump() == before
    assert loaded.definition.config[0].default == "${DEVICE_API_KEY}"


def test_a_secret_auth_field_is_never_a_resolved_value() -> None:
    loaded = _load(
        _document(
            auth={
                "schemes": ["none", "bearer"],
                "fields": [{"name": "api_key", "secret": True}],
            }
        )
    )

    resolved = resolve_integration(loaded, settings=_settings(), environ={})

    assert "api_key" not in resolved.values


# -- failure ----------------------------------------------------------------


def test_a_missing_environment_value_names_the_reference_and_stops() -> None:
    loaded = _load(
        _document(config=[{"name": "device", "default": "${MISSING_API_KEY}"}])
    )

    with pytest.raises(ConfigurationError) as caught:
        resolve_integration(loaded, settings=_settings(), environ={})

    assert "config[0].default" in str(caught.value)
    assert "MISSING_API_KEY" in str(caught.value)
    assert caught.value.details == {
        "definition": "colibri",
        "field": "config[0].default",
        "reference": "${MISSING_API_KEY}",
    }


def test_an_empty_environment_value_counts_as_missing() -> None:
    loaded = _load(
        _document(config=[{"name": "device", "default": "${EMPTY_API_KEY}"}])
    )

    with pytest.raises(ConfigurationError):
        resolve_integration(
            loaded, settings=_settings(), environ={"EMPTY_API_KEY": ""}
        )


def test_a_reference_must_resolve_even_when_the_field_is_optional() -> None:
    loaded = _load(
        _document(
            config=[{"name": "device", "required": False, "default": "${X_API_KEY}"}]
        )
    )

    with pytest.raises(ConfigurationError):
        resolve_integration(loaded, settings=_settings(), environ={})


def test_an_unknown_setting_path_is_an_error() -> None:
    loaded = _load(
        _document(config=[{"name": "device", "default": "${settings.colibri.nope}"}])
    )

    with pytest.raises(ConfigurationError) as caught:
        resolve_integration(loaded, settings=_settings(), environ={})

    assert "settings.colibri.nope" in str(caught.value)


def test_a_bool_setting_reference_keeps_its_type() -> None:
    loaded = _load(
        _document(
            config=[{"name": "verify_tls", "default": "${settings.colibri.verify_tls}"}]
        )
    )
    resolved = resolve_integration(loaded, settings=_settings(), environ={})

    assert resolved.values["verify_tls"].value is True


def test_an_unset_setting_says_it_is_not_set() -> None:
    loaded = _load(
        _document(
            config=[{"name": "base", "default": "${settings.colibri.base_url}"}]
        )
    )

    with pytest.raises(ConfigurationError) as caught:
        resolve_integration(loaded, settings=_settings(), environ={})

    assert "not set" in str(caught.value)


def test_a_list_setting_cannot_be_referenced() -> None:
    loaded = _load(
        _document(
            config=[
                {
                    "name": "device",
                    "default": "${settings.colibri.tool_capable_models}",
                }
            ]
        )
    )

    with pytest.raises(ConfigurationError):
        resolve_integration(loaded, settings=_settings(), environ={})


def test_a_secret_setting_cannot_be_referenced() -> None:
    settings = ServiceSettings(_env_file=None, openai={"api_key": "hunter2"})
    loaded = _load(
        _document(config=[{"name": "device", "default": "${settings.openai.api_key}"}])
    )

    with pytest.raises(ConfigurationError) as caught:
        resolve_integration(loaded, settings=settings, environ={})

    assert "secret" in str(caught.value)
    assert "hunter2" not in str(caught.value)
    assert "hunter2" not in repr(caught.value.details)


def test_a_resolved_local_endpoint_must_be_loopback() -> None:
    loaded = _load(
        _document(
            endpoint={"default": "${settings.integrations_path}", "local": True}
        )
    )
    settings = ServiceSettings(
        _env_file=None, integrations_path="http://example.test"
    )

    with pytest.raises(ConfigurationError):
        resolve_integration(loaded, settings=settings, environ={})


def test_a_resolved_endpoint_must_still_be_usable() -> None:
    loaded = _load(_document(endpoint={"default": "${settings.integrations_path}"}))
    settings = ServiceSettings(_env_file=None, integrations_path="not a URL")

    with pytest.raises(ConfigurationError) as caught:
        resolve_integration(loaded, settings=settings, environ={})

    assert "endpoint" in str(caught.value)


def test_plain_http_from_a_setting_is_refused_for_a_remote_endpoint() -> None:
    loaded = _load(_document(endpoint={"default": "${settings.integrations_path}"}))
    settings = ServiceSettings(
        _env_file=None, integrations_path="http://api.example.test/v1"
    )

    with pytest.raises(ConfigurationError):
        resolve_integration(loaded, settings=settings, environ={})


# -- syntax -----------------------------------------------------------------


@pytest.mark.parametrize(
    ("value", "message"),
    [
        ("${}", "empty"),
        ("${settings.}", "setting path"),
        ("${1BAD}", "not a reference"),
        ("${A", "unclosed"),
        ("${settings.a-b}", "setting path"),
    ],
)
def test_a_malformed_reference_is_rejected_at_load(value: str, message: str) -> None:
    document = _document(config=[{"name": "device", "default": value}])

    with pytest.raises(IntegrationLoadError) as caught:
        _load(document)

    assert message in str(caught.value)
    assert "config[0].default" in str(caught.value)


def test_a_referenced_scheme_is_refused_with_a_clear_rule() -> None:
    document = _document(
        endpoint={"default": "${SCHEME_API_KEY}://${HOST_API_KEY}/v1"},
        config=[{"name": "scheme"}, {"name": "host"}],
    )

    with pytest.raises(IntegrationLoadError) as caught:
        _load(document)

    assert "scheme must be literal" in str(caught.value)


def test_a_resolved_port_must_be_numeric() -> None:
    loaded = _load(
        _document(
            endpoint={"default": "https://example.test:${PORT_API_KEY}/v1"},
            config=[{"name": "port"}],
        )
    )

    with pytest.raises(ConfigurationError):
        resolve_integration(
            loaded, settings=_settings(), environ={"PORT_API_KEY": "abc"}
        )


def test_a_whole_reference_endpoint_is_accepted() -> None:
    loaded = _load(_document(endpoint={"default": "${settings.colibri.base_url}"}))

    assert loaded.definition.endpoint.default == "${settings.colibri.base_url}"


def test_a_reference_name_need_not_be_a_declared_field() -> None:
    loaded = _load(
        _document(endpoint={"default": "https://${REGION_API_KEY}.test/v1"})
    )

    assert loaded.definition.endpoint.default == "https://${REGION_API_KEY}.test/v1"


def test_a_secret_field_name_cannot_be_declared_as_config() -> None:
    document = _document(config=[{"name": "api_key", "default": "${KEY}"}])

    with pytest.raises(IntegrationLoadError) as caught:
        _load(document)

    assert "config[0].name" in str(caught.value)
    assert "secret name" in str(caught.value)


def test_a_secret_auth_field_may_use_the_same_name() -> None:
    loaded = _load(
        _document(
            auth={
                "schemes": ["none"],
                "fields": [{"name": "api_key", "secret": True}],
            }
        )
    )

    resolved = resolve_integration(
        loaded, settings=_settings(), environ={"api_key": "sk-live-123"}
    )

    assert "api_key" not in resolved.values
    assert "sk-live-123" not in repr(resolved)


def test_a_reference_is_not_allowed_in_a_capability_path() -> None:
    document = _document(
        config=[{"name": "deployment"}],
        capabilities=[
            {
                "id": "chat",
                "method": "POST",
                "path": "v1/${DEPLOYMENT}/chat",
            }
        ],
    )

    with pytest.raises(IntegrationLoadError) as caught:
        _load(document)

    assert "reference is not allowed" in str(caught.value)


def test_a_request_placeholder_still_works_beside_a_reference() -> None:
    loaded = _load(
        _document(
            endpoint={"default": "https://${HOST_API_KEY}/{tenant}/v1"},
            config=[{"name": "host"}, {"name": "tenant"}],
        )
    )

    assert (
        loaded.definition.endpoint.default == "https://${HOST_API_KEY}/{tenant}/v1"
    )


def test_an_undeclared_request_placeholder_is_still_rejected() -> None:
    document = _document(
        endpoint={"default": "https://${HOST_API_KEY}/{tenant}/v1"},
        config=[{"name": "host"}],
    )

    with pytest.raises(IntegrationLoadError) as caught:
        _load(document)

    assert "undeclared field 'tenant'" in str(caught.value)


# -- registration -----------------------------------------------------------


def _catalog(tmp_path: Path, *documents: dict):
    for document in documents:
        folder = tmp_path / "inference" / document["id"]
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "integration.yaml").write_text(
            yaml.safe_dump(document), encoding="utf-8"
        )
    return load_catalog(tmp_path, adapters=KNOWN_ADAPTERS)


def test_the_resolved_endpoint_becomes_the_provider_address(tmp_path: Path) -> None:
    # A non-legacy id takes its address from the definition, not a settings group.
    catalog = _catalog(
        tmp_path,
        _document(
            definition_id="engine",
            endpoint={"default": "${settings.colibri.base_url}", "configurable": True},
        ),
    )
    settings = ServiceSettings(
        _env_file=None,
        colibri=ColibriSettings(
            _env_file=None, base_url="https://engine.example.test/api"
        ),
    )

    (config,) = resolve_provider_configs(settings, catalog, environ={})

    assert config.base_url == "https://engine.example.test/api"
    assert config.resolved is not None
    assert "engine.example.test" in config.base_url


def test_a_resolved_value_the_adapter_cannot_use_stops_startup(tmp_path: Path) -> None:
    catalog = _catalog(
        tmp_path,
        _document(
            definition_id="engine",
            config=[{"name": "verify_tls", "default": "${TLS_API_KEY}"}],
        ),
    )

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            _settings(), catalog, environ={"TLS_API_KEY": "maybe"}
        )

    assert caught.value.details == {"definition": "engine", "setting": "verify_tls"}
    assert "maybe" not in str(caught.value)

    with pytest.raises(ConfigurationError):
        ProviderDiscoveryService(_settings()).build(
            catalog, environ={"TLS_API_KEY": "maybe"}
        )


def test_a_reference_the_adapter_does_not_use_is_an_error(tmp_path: Path) -> None:
    catalog = _catalog(
        tmp_path,
        _document(
            definition_id="engine",
            config=[{"name": "devcie", "default": "${DEVICE_API_KEY}"}],
        ),
    )

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            _settings(), catalog, environ={"DEVICE_API_KEY": "cpu"}
        )

    assert caught.value.details == {"definition": "engine", "setting": "devcie"}


def test_a_list_setting_cannot_be_supplied_by_a_reference(tmp_path: Path) -> None:
    catalog = _catalog(
        tmp_path,
        _document(
            definition_id="engine",
            config=[{"name": "tool_capable_models", "default": "${MODELS_API_KEY}"}],
        ),
    )

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            _settings(), catalog, environ={"MODELS_API_KEY": "a,b"}
        )

    assert "list" in str(caught.value)


def test_a_reference_value_reaches_the_adapter_settings(
    tmp_path: Path, monkeypatch
) -> None:
    captured: dict[str, object] = {}

    class _Capture:
        def __init__(self, settings, **kwargs) -> None:
            captured["settings"] = settings

    monkeypatch.setattr(
        "inference.providers.registration.OpenAICompatibleProvider", _Capture
    )
    catalog = _catalog(
        tmp_path,
        _document(
            definition_id="engine",
            config=[
                {"name": "verify_tls", "default": "${VERIFY_TLS_API_KEY}"},
                {
                    "name": "request_timeout_seconds",
                    "default": "${TIMEOUT_API_KEY}",
                },
            ],
        ),
    )

    (config,) = resolve_provider_configs(
        _settings(),
        catalog,
        environ={"VERIFY_TLS_API_KEY": "false", "TIMEOUT_API_KEY": "12.5"},
    )
    build_openai_compatible(config, _settings())

    settings = captured["settings"]
    assert settings.verify_tls is False
    assert settings.request_timeout_seconds == 12.5


def test_a_literal_definition_default_reaches_adapter_settings(
    tmp_path: Path, monkeypatch
) -> None:
    captured: dict[str, object] = {}

    class _Capture:
        def __init__(self, settings, **kwargs) -> None:
            captured["settings"] = settings

    monkeypatch.setattr(
        "inference.providers.registration.OpenAICompatibleProvider", _Capture
    )
    catalog = _catalog(
        tmp_path,
        _document(
            definition_id="engine", config=[{"name": "verify_tls", "default": False}]
        ),
    )

    (config,) = resolve_provider_configs(_settings(), catalog, environ={})
    build_openai_compatible(config, _settings())

    # The definition is the owner of the wire profile; its literal now applies.
    assert captured["settings"].verify_tls is False


def test_a_group_value_beats_a_literal_definition_default(
    tmp_path: Path, monkeypatch
) -> None:
    captured: dict[str, object] = {}

    class _Capture:
        def __init__(self, settings, **kwargs) -> None:
            captured["settings"] = settings

    monkeypatch.setattr(
        "inference.providers.registration.OpenAICompatibleProvider", _Capture
    )
    catalog = _catalog(
        tmp_path,
        _document(
            definition_id="openai",
            legacySettings="openai",
            config=[{"name": "degraded_on_503", "default": False}],
        ),
    )
    settings = ServiceSettings(
        _env_file=None,
        openai=OpenAISettings(_env_file=None, degraded_on_503=True),
    )

    (config,) = resolve_provider_configs(settings, catalog, environ={})
    build_openai_compatible(config, settings)

    assert captured["settings"].degraded_on_503 is True


def test_a_definition_list_default_filters_the_model_list(
    tmp_path: Path, monkeypatch
) -> None:
    import httpx

    from inference.providers.openai_compatible.adapter import OpenAICompatibleProvider
    from inference.providers.openai_compatible.client import OpenAIHTTPClient

    async def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={
                "data": [
                    {"id": "chat-model"},
                    {"id": "text-embedding-3-small"},
                ]
            },
        )

    original = OpenAIHTTPClient
    monkeypatch.setattr(
        "inference.providers.openai_compatible.adapter.OpenAIHTTPClient",
        lambda **kwargs: original(
            **kwargs, transport=httpx.MockTransport(handler)
        ),
    )
    catalog = _catalog(
        tmp_path,
        _document(
            definition_id="engine",
            config=[
                {"name": "excluded_model_patterns", "default": ["*embedding*"]}
            ],
        ),
    )
    settings = ServiceSettings(
        _env_file=None,
        openai=OpenAISettings(
            _env_file=None,
            enabled=False,
        ),
        providers={"engine": True},
    )

    (config,) = resolve_provider_configs(settings, catalog, environ={})
    provider = build_openai_compatible(config, settings)

    assert isinstance(provider, OpenAICompatibleProvider)
    models = asyncio.run(provider.discover_models())
    assert [model.model_id for model in models] == ["chat-model"]


def test_an_operator_value_beats_a_literal_definition_default(
    tmp_path: Path, monkeypatch
) -> None:
    captured: dict[str, object] = {}

    class _Capture:
        def __init__(self, settings, **kwargs) -> None:
            captured["settings"] = settings

    monkeypatch.setattr(
        "inference.providers.registration.OpenAICompatibleProvider", _Capture
    )
    catalog = _catalog(
        tmp_path,
        _document(
            definition_id="colibri",
            legacySettings="colibri",
            config=[{"name": "verify_tls", "default": False}],
        ),
    )
    settings = ServiceSettings(
        _env_file=None,
        colibri=ColibriSettings(_env_file=None, verify_tls=True),
    )

    (config,) = resolve_provider_configs(settings, catalog, environ={})
    build_openai_compatible(config, settings)

    assert captured["settings"].verify_tls is True


def test_no_resolved_value_is_printable() -> None:
    # A definition may call a secret anything; the repr never shows a value.
    resolved = resolve_integration(
        _load(_document(config=[{"name": "password", "default": "${PW_API_KEY}"}])),
        settings=_settings(),
        environ={"PW_API_KEY": "hunter2"},
    )
    config = ProviderConfig(
        definition_id="colibri",
        adapter="openai-compatible",
        display_name="Colibri",
        enabled=True,
        base_url=None,
        api_key=None,
        locality=Locality.LOCAL,
        resolved=resolved,
    )

    assert resolved.values["password"].value == "hunter2"
    assert "hunter2" not in repr(resolved)
    assert "hunter2" not in repr(resolved.values["password"])
    assert "hunter2" not in repr(config)


def test_a_resolved_config_holds_no_secret_value() -> None:
    settings = _settings()
    resolved = resolve_integration(
        _load(
            _document(
                auth={
                    "schemes": ["none", "bearer"],
                    "fields": [{"name": "api_key", "secret": True}],
                },
                config=[{"name": "device", "default": "${DEVICE_API_KEY}"}],
            )
        ),
        settings=settings,
        environ={"DEVICE_API_KEY": "cpu", "api_key": "sk-live-123"},
    )
    config = ProviderConfig(
        definition_id="colibri",
        adapter="openai-compatible",
        display_name="Colibri",
        enabled=True,
        base_url="http://127.0.0.1:8000",
        api_key=None,
        locality=Locality.LOCAL,
        resolved=resolved,
    )

    assert "sk-live-123" not in repr(resolved)
    assert "sk-live-123" not in repr(config)
    assert "device" in resolved.reference_values()
