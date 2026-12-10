"""Catalog-driven provider registration.

One inference definition registers one provider. A new id needs no Python
change as long as it names a known adapter; the generic
``INFERENCE_INTEGRATIONS_<ID>__*`` block supplies its values. Existing ids keep
their legacy settings group.
"""

from __future__ import annotations

from pathlib import Path

import pytest
import yaml

from inference.configuration.settings import ServiceSettings
from inference.contracts import HealthReport, HealthStatus, InferenceRequest
from inference.contracts.capabilities import ProviderCapabilities
from inference.contracts.exceptions import ConfigurationError
from inference.contracts.models import Locality, ModelInfo
from inference.integrations import KNOWN_ADAPTERS, load_catalog, shipped_catalog
from inference.providers.base import InferenceProvider
from inference.providers.registration import resolve_provider_configs
from inference.services.provider_discovery import ProviderDiscoveryService


def _definition(
    definition_id: str = "lmstudio",
    *,
    adapter: str = "openai-compatible",
    endpoint: str = "http://127.0.0.1:1234/v1",
    local: bool = True,
) -> dict:
    return {
        "schemaVersion": 1,
        "kind": "inference",
        "id": definition_id,
        "name": "LM Studio",
        "description": "Local OpenAI-compatible server.",
        "version": "1.0",
        "adapter": adapter,
        "protocol": "sse",
        "endpoint": {"default": endpoint, "configurable": True, "local": local},
        "auth": {"schemes": ["none"]},
        "capabilities": [
            {"id": "chat", "streaming": True, "method": "POST", "path": "chat/completions"},
            {"id": "list_models", "method": "GET", "path": "models"},
            {"id": "health", "method": "GET", "path": "models"},
        ],
    }


def _in_process_definition(definition_id: str = "local-engine") -> dict:
    return {
        "schemaVersion": 1,
        "kind": "inference",
        "id": definition_id,
        "name": "Local engine",
        "description": "Runs inside the service.",
        "version": "1.0",
        "adapter": "airllm",
        "protocol": "none",
        "auth": {"schemes": ["none"]},
        "capabilities": [{"id": "chat", "streaming": True}],
    }


def _catalog(tmp_path: Path, *documents: dict):
    for document in documents:
        folder = tmp_path / "inference" / document["id"]
        folder.mkdir(parents=True)
        (folder / "integration.yaml").write_text(
            yaml.safe_dump(document), encoding="utf-8"
        )
    return load_catalog(tmp_path, adapters=KNOWN_ADAPTERS)


class _StubProvider(InferenceProvider):
    def __init__(self, provider_id: str) -> None:
        self.provider_id = provider_id
        super().__init__()

    def capabilities(self) -> ProviderCapabilities:
        return ProviderCapabilities()

    async def health(self) -> HealthReport:
        return HealthReport(status=HealthStatus.UNKNOWN)

    async def discover_models(self) -> list[ModelInfo]:
        return []

    async def infer(self, request: InferenceRequest, model: ModelInfo):
        raise NotImplementedError


def test_a_new_definition_is_disabled_and_uses_the_definition_defaults(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None), catalog, environ={}
    )

    assert config.definition_id == "lmstudio"
    assert config.adapter == "openai-compatible"
    assert config.enabled is False
    assert config.base_url == "http://127.0.0.1:1234/v1"
    assert config.display_name == "LM Studio"
    assert config.locality is Locality.LOCAL
    assert config.api_key is None


def test_the_generic_block_sets_every_common_value(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())
    environ = {
        "INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED": "true",
        "INFERENCE_INTEGRATIONS_LMSTUDIO__BASE_URL": "http://127.0.0.1:1234/v1/",
        "INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY": "hunter2",
        "INFERENCE_INTEGRATIONS_LMSTUDIO__DISPLAY_NAME": "Local models",
        "INFERENCE_INTEGRATIONS_LMSTUDIO__LOCALITY": "local",
    }

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None), catalog, environ=environ
    )

    assert config.enabled is True
    assert config.base_url == "http://127.0.0.1:1234/v1"
    assert config.api_key is not None
    assert config.api_key.get_secret_value() == "hunter2"
    assert config.display_name == "Local models"
    assert config.locality is Locality.LOCAL
    # The resolved config is safe to log.
    assert "hunter2" not in repr(config)


def test_a_hyphenated_id_has_its_own_prefix(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition("a"), _definition("a-b"))

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={
                "INFERENCE_INTEGRATIONS_A_B__ENABLED": "true",
                "INFERENCE_INTEGRATIONS_A__DISPLAY_NAME": "Only A",
            },
        )
    }

    assert configs["a-b"].enabled is True
    assert configs["a"].enabled is False
    assert configs["a"].display_name == "Only A"


def test_an_invalid_override_names_the_definition_and_hides_the_value(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={
                "INFERENCE_INTEGRATIONS_LMSTUDIO__BASE_URL": "hunter2",
            },
        )

    assert caught.value.details["environment_prefix"] == (
        "INFERENCE_INTEGRATIONS_LMSTUDIO__"
    )
    assert "hunter2" not in str(caught.value)
    assert "hunter2" not in repr(caught.value.details)


@pytest.mark.parametrize(
    ("name", "value"),
    [
        ("INFERENCE_INTEGRATIONS_LOCAL_ENGINE__BASE_URL", "https://example.test/v1"),
        ("INFERENCE_INTEGRATIONS_LOCAL_ENGINE__API_KEY", "secret"),
        ("INFERENCE_INTEGRATIONS_LOCAL_ENGINE__LOCALITY", "cloud"),
    ],
)
def test_an_in_process_definition_rejects_endpoint_key_and_locality(
    tmp_path: Path, name: str, value: str
):
    catalog = _catalog(tmp_path, _in_process_definition())

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None), catalog, environ={name: value}
        )

    assert caught.value.details["definition"] == "local-engine"
    assert caught.value.details["unsupported"] == [name.rsplit("__", 1)[1].lower()]


def test_a_misspelled_definition_id_is_rejected(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_LM_STUDIO__ENABLED": "true"},
        )

    assert "LM_STUDIO" in str(caught.value)


def test_a_remote_http_override_is_rejected(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    with pytest.raises(ConfigurationError):
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={
                "INFERENCE_INTEGRATIONS_LMSTUDIO__BASE_URL": "http://10.0.0.5/v1",
            },
        )


def test_an_unknown_field_is_rejected(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    with pytest.raises(ConfigurationError):
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_LMSTUDIO__TIMEOUT_SECONDS": "1"},
        )


def test_existing_definitions_keep_their_settings_group():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(settings, catalog, environ={})
    }

    assert configs["airllm"].enabled is True
    assert configs["airllm"].locality is Locality.LOCAL
    assert configs["colibri"].enabled is True
    assert configs["colibri"].base_url is None
    assert configs["colibri"].locality is Locality.LOCAL
    assert configs["openai"].enabled is False
    assert configs["openai"].base_url == "https://api.openai.com/v1"
    assert configs["openai"].display_name == "OpenAI"
    assert configs["openai"].locality is Locality.CLOUD


def test_registration_refuses_a_missing_catalog():
    discovery = ProviderDiscoveryService(ServiceSettings(_env_file=None))

    with pytest.raises(ConfigurationError) as caught:
        discovery.build(None)

    assert "catalog" in str(caught.value)


def test_the_shipped_colibri_definition_uses_the_shared_http_adapter():
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    colibri = catalog.get("inference", "colibri")

    assert colibri is not None
    assert colibri.definition.adapter == "openai-compatible"


def test_the_shipped_catalog_registers_airllm_and_colibri():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    providers = ProviderDiscoveryService(settings).build(catalog, environ={})

    assert [provider.provider_id for provider in providers] == ["airllm", "colibri"]


def test_a_disabled_legacy_group_removes_its_provider():
    settings = ServiceSettings(_env_file=None, airllm={"enabled": False})
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    providers = ProviderDiscoveryService(settings).build(catalog, environ={})

    assert [provider.provider_id for provider in providers] == ["colibri"]


def test_the_generic_block_can_disable_a_legacy_provider():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    providers = ProviderDiscoveryService(settings).build(
        catalog, environ={"INFERENCE_INTEGRATIONS_AIRLLM__ENABLED": "false"}
    )

    assert [provider.provider_id for provider in providers] == ["colibri"]


def test_an_enabled_provider_without_its_required_key_stops_registration():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            settings,
            catalog,
            environ={"INFERENCE_INTEGRATIONS_OPENAI__ENABLED": "true"},
        )

    # The failure must name the definition and the field to set, at startup.
    message = str(caught.value)
    assert "'openai'" in message
    assert "'api_key'" in message
    assert "INFERENCE_INTEGRATIONS_OPENAI__API_KEY" in message
    assert caught.value.details["field"] == "api_key"


def test_a_loopback_endpoint_needs_no_key_for_a_required_api_key():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(
            settings,
            catalog,
            environ={
                "INFERENCE_INTEGRATIONS_OPENAI__ENABLED": "true",
                "INFERENCE_INTEGRATIONS_OPENAI__BASE_URL": "http://127.0.0.1:1234/v1",
            },
        )
    }

    # The adapter's own rule: a server on this machine sends no key.
    assert configs["openai"].enabled is True
    assert configs["openai"].api_key is None


def test_a_required_auth_field_set_through_the_override_block_is_supplied(
    tmp_path: Path,
):
    document = _definition("probe", endpoint="https://example.test/v1", local=False)
    # A remote endpoint needs this one, and only the block can fill it here.
    document["auth"] = {
        "schemes": ["bearer"],
        "fields": [{"name": "api_key", "secret": True, "required": True}],
    }
    catalog = _catalog(tmp_path, document)

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None),
        catalog,
        environ={
            "INFERENCE_INTEGRATIONS_PROBE__ENABLED": "true",
            "INFERENCE_INTEGRATIONS_PROBE__API_KEY": "sk-live",
        },
    )

    # The block is one of the channels that supplies a field, so this must not
    # be refused with advice to set the variable it already set.
    assert config.api_key is not None


def test_a_required_base_url_stops_an_id_whose_group_has_no_address(
    tmp_path: Path,
) -> None:
    # `colibri` takes its address from the settings group, and that group has no
    # default, so a required `base_url` is enforced here rather than vacuous.
    document = _definition("colibri", endpoint="http://127.0.0.1:8000")
    document["config"] = [{"name": "base_url", "required": True}]
    catalog = _catalog(tmp_path, document)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_COLIBRI__ENABLED": "true"},
        )

    assert "INFERENCE_INTEGRATIONS_COLIBRI__BASE_URL" in str(caught.value)
    assert caught.value.details["field"] == "base_url"


def test_a_required_base_url_is_supplied_by_a_group_default(
    tmp_path: Path,
) -> None:
    # The other half of the same rule: an id whose group has a default address is
    # supplied without help, so a required `base_url` must not be refused here.
    document = _definition("openai", endpoint="https://example.test/v1", local=False)
    document["config"] = [{"name": "base_url", "required": True}]
    catalog = _catalog(tmp_path, document)

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None),
        catalog,
        environ={"INFERENCE_INTEGRATIONS_OPENAI__ENABLED": "true"},
    )

    assert config.base_url is not None


def test_the_advice_points_at_the_variable_the_operator_can_set(
    tmp_path: Path,
):
    document = _definition("probe", endpoint="https://example.test/v1", local=False)
    document["auth"] = {
        "schemes": ["bearer"],
        "fields": [
            {"name": "token", "secret": True, "required": True},
            {"name": "api_key", "secret": True, "required": True},
        ],
    }
    catalog = _catalog(tmp_path, document)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_PROBE__ENABLED": "true"},
        )

    # One of the two is settable, so the remedy must name that one.
    assert "INFERENCE_INTEGRATIONS_PROBE__API_KEY" in str(caught.value)
    assert caught.value.details["field"] == "api_key"


def test_a_required_auth_field_with_no_channel_names_no_variable(
    tmp_path: Path,
):
    document = _definition("probe", endpoint="https://example.test/v1", local=False)
    document["auth"] = {
        "schemes": ["bearer"],
        "fields": [{"name": "token", "secret": True, "required": True}],
    }
    catalog = _catalog(tmp_path, document)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_PROBE__ENABLED": "true"},
        )

    # The override block has no such setting, so the message must not suggest it.
    assert "'token'" in str(caught.value)
    assert "INFERENCE_INTEGRATIONS_PROBE__TOKEN" not in str(caught.value)
    assert "has no setting for it" in str(caught.value)


def test_a_disabled_provider_is_not_asked_for_its_key():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(settings, catalog, environ={})
    }

    assert configs["openai"].enabled is False


def test_the_airllm_definition_starts_with_no_models():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    airllm = next(
        loaded
        for loaded in catalog.for_kind("inference")
        if loaded.definition.id == "airllm"
    )

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(
            settings,
            catalog,
            environ={"INFERENCE_INTEGRATIONS_AIRLLM__ENABLED": "true"},
        )
    }

    # The catalogue is optional on purpose: no models starts the service and
    # reports degraded, so `required` never covers it.
    assert [field.name for field in airllm.definition.config if field.required] == []
    assert configs["airllm"].enabled is True


def test_a_required_config_field_nothing_can_supply_stops_registration(tmp_path: Path):
    document = _definition("regionful")
    document["config"] = [{"name": "region", "required": True}]
    catalog = _catalog(tmp_path, document)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_REGIONFUL__ENABLED": "true"},
        )

    # A config field is enforced like a credential, with the field named and
    # the one remedy that exists for a field no channel holds.
    assert "Integration 'regionful' requires 'region'" in str(caught.value)
    assert caught.value.details["field"] == "region"
    assert caught.value.details["definition"] == "regionful"
    assert "has no setting for it" in str(caught.value)


def test_a_disabled_definition_is_not_asked_for_a_required_config_field(tmp_path: Path):
    document = _definition("regionful")
    document["config"] = [{"name": "region", "required": True}]
    catalog = _catalog(tmp_path, document)

    configs = resolve_provider_configs(ServiceSettings(_env_file=None), catalog, environ={})

    # The same rule as for a credential: a definition the environment switched
    # off is never asked for anything.
    assert [config.definition_id for config in configs] == ["regionful"]
    assert configs[0].enabled is False


def test_a_required_config_field_the_adapter_owns_counts_as_supplied(tmp_path: Path):
    document = _in_process_definition("emptymodels")
    document["config"] = [{"name": "models", "required": True}]
    catalog = _catalog(tmp_path, document)

    configs = resolve_provider_configs(
        ServiceSettings(_env_file=None),
        catalog,
        environ={"INFERENCE_INTEGRATIONS_EMPTYMODELS__ENABLED": "true"},
    )

    # The adapter's settings group holds the field, so an empty catalogue is its
    # own business: the definition starts and reports the gap at work.
    assert [config.definition_id for config in configs] == ["emptymodels"]
    assert configs[0].enabled is True


def test_the_generic_block_enables_the_openai_definition():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    providers = ProviderDiscoveryService(settings).build(
        catalog,
        environ={
            "INFERENCE_INTEGRATIONS_OPENAI__ENABLED": "true",
            "INFERENCE_INTEGRATIONS_OPENAI__API_KEY": "sk-test",
        },
    )

    assert [provider.provider_id for provider in providers] == [
        "airllm",
        "colibri",
        "openai",
    ]


def test_a_definition_id_becomes_the_provider_id(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    providers = ProviderDiscoveryService(ServiceSettings(_env_file=None)).build(
        catalog, environ={"INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED": "true"}
    )

    assert [provider.provider_id for provider in providers] == ["lmstudio"]
    assert providers[0].display_name == "LM Studio"
    assert providers[0].locality is Locality.LOCAL


def test_a_disabled_definition_is_not_built(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())
    calls: list[str] = []

    def factory(config, settings):
        calls.append(config.definition_id)
        return _StubProvider(config.definition_id)

    discovery = ProviderDiscoveryService(
        ServiceSettings(_env_file=None),
        adapter_factories={"openai-compatible": factory},
    )

    assert discovery.build(catalog, environ={}) == []
    assert calls == []


def test_a_stub_factory_registers_the_provider(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    discovery = ProviderDiscoveryService(
        ServiceSettings(_env_file=None),
        adapter_factories={
            "openai-compatible": lambda config, settings: _StubProvider(
                config.definition_id
            )
        },
    )

    providers = discovery.build(
        catalog, environ={"INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED": "true"}
    )

    assert [provider.provider_id for provider in providers] == ["lmstudio"]


def test_an_adapter_without_a_factory_is_skipped_with_a_warning(
    tmp_path: Path, caplog
):
    catalog = _catalog(tmp_path, _definition())

    discovery = ProviderDiscoveryService(
        ServiceSettings(_env_file=None), adapter_factories={}
    )

    providers = discovery.build(
        catalog, environ={"INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED": "true"}
    )

    assert providers == []
    assert "No provider factory for adapter" in caplog.text


def test_a_failing_factory_is_isolated(tmp_path: Path, caplog):
    catalog = _catalog(tmp_path, _definition())

    def factory(config, settings):
        raise RuntimeError("bad provider")

    discovery = ProviderDiscoveryService(
        ServiceSettings(_env_file=None),
        adapter_factories={"openai-compatible": factory},
    )

    assert (
        discovery.build(
            catalog, environ={"INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED": "true"}
        )
        == []
    )
    assert "Provider could not be constructed" in caplog.text
