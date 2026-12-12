"""Catalog-driven provider registration.

One inference definition registers one provider. A new id needs no Python
change as long as it names a known adapter; the runtime configuration supplies
its values and the environment supplies only a credential. Existing ids keep
their legacy settings group.
"""

from __future__ import annotations

from pathlib import Path

import pytest
import yaml

from inference.configuration.runtime import (
    runtime_document,
    runtime_settings_from_document,
)
from inference.configuration.settings import (
    ColibriSettings,
    OpenAISettings,
    ServiceSettings,
)
from inference.contracts import HealthReport, HealthStatus, InferenceRequest
from inference.contracts.capabilities import ProviderCapabilities
from inference.contracts.exceptions import ConfigurationError
from inference.contracts.models import Locality, ModelInfo
from inference.integrations import (
    KNOWN_ADAPTERS,
    AdapterSpec,
    IntegrationLoadError,
    load_catalog,
    shipped_catalog,
)
from inference.providers.base import InferenceProvider
from inference.providers.registration import (
    AdapterRegistration,
    resolve_provider_configs,
    verify_adapter_registry,
)
from inference.services.provider_discovery import ProviderDiscoveryService


def _definition(
    definition_id: str = "lmstudio",
    *,
    adapter: str = "openai-compatible",
    endpoint: str = "http://127.0.0.1:1234/v1",
    local: bool = True,
) -> dict:
    return {
        "schemaVersion": 2,
        "kind": "inference",
        "id": definition_id,
        "name": "LM Studio",
        "description": "Local OpenAI-compatible server.",
        "version": "1.0",
        "adapter": adapter,
        "protocol": "sse",
        "endpoint": {"default": endpoint, "configurable": True, "local": local},
        "auth": {"schemes": ["none"]},
        "config": [
            {"name": "max_tokens_field", "default": "max_completion_tokens"},
            {"name": "json_schema_supported", "default": True},
            {"name": "degraded_on_503", "default": False},
            {"name": "per_model_capabilities", "default": False},
            {"name": "excluded_model_patterns", "default": []},
        ],
        "capabilities": [
            {"id": "chat", "method": "POST", "path": "chat/completions"},
            {"id": "list_models", "method": "GET", "path": "models"},
            {"id": "health", "method": "GET", "path": "models"},
        ],
    }


#: A test-only in-process adapter. No shipped definition uses one, but the
#: registration rules for an endpoint-less definition still need coverage.
IN_PROCESS_ADAPTERS = {
    **KNOWN_ADAPTERS,
    "in-process": AdapterSpec(kind="inference", protocols=frozenset({"none"})),
}


def _in_process_definition(definition_id: str = "local-engine") -> dict:
    return {
        "schemaVersion": 2,
        "kind": "inference",
        "id": definition_id,
        "name": "Local engine",
        "description": "Runs inside the service.",
        "version": "1.0",
        "adapter": "in-process",
        "protocol": "none",
        "auth": {"schemes": ["none"]},
        "capabilities": [{"id": "chat"}],
    }


def _catalog(tmp_path: Path, *documents: dict, adapters=KNOWN_ADAPTERS):
    for document in documents:
        folder = tmp_path / "inference" / document["id"]
        folder.mkdir(parents=True)
        (folder / "integration.yaml").write_text(
            yaml.safe_dump(document), encoding="utf-8"
        )
    return load_catalog(tmp_path, adapters=adapters)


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


def test_the_override_block_sets_only_the_key(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())
    environ = {"INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY": "hunter2"}

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None, providers={"lmstudio": True}),
        catalog,
        environ=environ,
    )

    assert config.enabled is True
    assert config.base_url == "http://127.0.0.1:1234/v1"
    assert config.api_key is not None
    assert config.api_key.get_secret_value() == "hunter2"
    assert config.display_name == "LM Studio"
    assert config.locality is Locality.LOCAL
    # The resolved config is safe to log.
    assert "hunter2" not in repr(config)


def test_the_override_block_accepts_a_token_as_the_key(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None, providers={"lmstudio": True}),
        catalog,
        environ={"INFERENCE_INTEGRATIONS_LMSTUDIO__TOKEN": "sk-token"},
    )

    assert config.api_key is not None
    assert config.api_key.get_secret_value() == "sk-token"


def test_a_dotenv_runtime_setting_is_refused_by_registration(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
):
    monkeypatch.chdir(tmp_path)
    (tmp_path / ".env").write_text(
        "INFERENCE_AUTO_LOAD_MODELS=true\n", encoding="utf-8"
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(ServiceSettings(_env_file=None), catalog)

    assert caught.value.details["setting"] == "INFERENCE_AUTO_LOAD_MODELS"


def test_a_hyphenated_id_has_its_own_prefix(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition("a"), _definition("a-b"))

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(
            ServiceSettings(_env_file=None, providers={"a-b": True}),
            catalog,
            environ={},
        )
    }

    assert configs["a-b"].enabled is True
    assert configs["a"].enabled is False
    assert configs["a"].display_name == "LM Studio"


def test_an_unknown_override_names_the_definition_and_hides_the_value(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={
                "INFERENCE_INTEGRATIONS_LMSTUDIO__TIMEOUT_SECONDS": "hunter2",
            },
        )

    assert caught.value.details["setting"] == (
        "INFERENCE_INTEGRATIONS_LMSTUDIO__TIMEOUT_SECONDS"
    )
    assert "hunter2" not in str(caught.value)
    assert "hunter2" not in repr(caught.value.details)


def test_an_in_process_definition_rejects_a_key(tmp_path: Path):
    catalog = _catalog(
        tmp_path, _in_process_definition(), adapters=IN_PROCESS_ADAPTERS
    )

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_LOCAL_ENGINE__API_KEY": "secret"},
        )

    assert caught.value.details["definition"] == "local-engine"
    assert caught.value.details["unsupported"] == ["api_key"]


def test_a_misspelled_definition_id_is_rejected(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_LM_STUDIO__API_KEY": "key"},
        )

    assert "LM_STUDIO" in str(caught.value)


def test_a_remote_http_override_cannot_come_from_the_environment(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={
                "INFERENCE_INTEGRATIONS_LMSTUDIO__BASE_URL": "http://10.0.0.5/v1",
            },
        )

    assert caught.value.details["setting"] == (
        "INFERENCE_INTEGRATIONS_LMSTUDIO__BASE_URL"
    )


def test_an_unknown_field_is_rejected(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None),
            catalog,
            environ={"INFERENCE_INTEGRATIONS_LMSTUDIO__TIMEOUT_SECONDS": "1"},
        )

    assert caught.value.details["setting"] == (
        "INFERENCE_INTEGRATIONS_LMSTUDIO__TIMEOUT_SECONDS"
    )


def test_existing_definitions_keep_their_settings_group():
    settings = ServiceSettings(_env_file=None, providers={"colibri": True})
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(settings, catalog, environ={})
    }

    assert configs["colibri"].enabled is True
    # The definition supplies identity; the group has no value to impose.
    assert configs["colibri"].base_url == "http://127.0.0.1:8000"
    assert configs["colibri"].display_name == "Colibri"
    assert configs["colibri"].locality is Locality.LOCAL
    assert configs["openai"].enabled is False
    assert configs["openai"].base_url == "https://api.openai.com/v1"
    assert configs["openai"].display_name == "OpenAI"
    assert configs["openai"].locality is Locality.CLOUD


def test_a_restart_with_the_stored_document_keeps_the_definition_tuning():
    # The stored document holds null tuning values now. They must read as unset,
    # so the definition still supplies the wire profile on the second boot.
    base = ServiceSettings(_env_file=None)
    settings = runtime_settings_from_document(base, runtime_document(base))
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(settings, catalog, environ={})
    }

    colibri = configs["colibri"].tuning
    assert colibri is not None
    assert colibri.max_tokens_field == "max_tokens"
    assert colibri.json_schema_supported is False
    assert colibri.degraded_on_503 is True
    assert colibri.per_model_capabilities is True
    assert colibri.excluded_model_patterns == []


def test_a_group_less_definition_cannot_be_tuned_from_the_environment():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            settings,
            catalog,
            environ={"INFERENCE_OPENAI_MAX_TOKENS_FIELD": "max_tokens"},
        )

    assert caught.value.details["setting"] == "INFERENCE_OPENAI_MAX_TOKENS_FIELD"



def test_one_explicit_group_value_does_not_erase_the_other_definition_defaults():
    settings = ServiceSettings(
        _env_file=None,
        colibri=ColibriSettings(_env_file=None, display_name="Renamed"),
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(settings, catalog, environ={})
    }
    config = configs["colibri"]

    assert config.display_name == "Renamed"
    assert config.base_url == "http://127.0.0.1:8000"
    assert config.locality is Locality.LOCAL


def test_the_shipped_definitions_name_their_settings_group():
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    # The definition, not the id, says which settings group it uses.
    assert catalog.get("inference", "colibri").definition.legacySettings == "colibri"
    assert catalog.get("inference", "openai").definition.legacySettings == "openai"
    assert catalog.get("inference", "lmstudio").definition.legacySettings is None


def test_the_named_settings_group_supplies_every_common_value():
    # Parity gate for #303: these are the values the removed id-keyed table
    # produced. A difference here means the definition field changed behaviour.
    settings = ServiceSettings(
        _env_file=None,
        colibri=ColibriSettings(
            _env_file=None,
            enabled=True,
            base_url="http://127.0.0.1:8123",
            api_key="colibri-key",
            display_name="Colibri local",
            locality="local",
        ),
        openai=OpenAISettings(
            _env_file=None,
            enabled=True,
            base_url="https://example.test/v1",
            api_key="openai-key",
            display_name="OpenAI test",
            locality="cloud",
        ),
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(settings, catalog, environ={})
    }

    expected = {
        "colibri": (
            True,
            "http://127.0.0.1:8123",
            "colibri-key",
            "Colibri local",
            Locality.LOCAL,
        ),
        "openai": (
            True,
            "https://example.test/v1",
            "openai-key",
            "OpenAI test",
            Locality.CLOUD,
        ),
    }
    for definition_id, values in expected.items():
        enabled, base_url, api_key, display_name, locality = values
        config = configs[definition_id]
        assert config.enabled is enabled
        assert config.base_url == base_url
        assert config.api_key is not None
        assert config.api_key.get_secret_value() == api_key
        assert config.display_name == display_name
        assert config.locality is locality

    # LM Studio names no group, so the definition's own values stay in force.
    assert configs["lmstudio"].enabled is False
    assert configs["lmstudio"].display_name == "LM Studio"
    assert configs["lmstudio"].base_url == "http://127.0.0.1:1234/v1"


def test_a_managed_enablement_entry_wins_over_the_group():
    settings = ServiceSettings(
        _env_file=None,
        providers={"colibri": False, "openai": True},
        colibri=ColibriSettings(_env_file=None, enabled=True),
        openai=OpenAISettings(
            _env_file=None, enabled=False, api_key="openai-key"
        ),
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(settings, catalog, environ={})
    }

    # The managed map is the only enablement source, so it beats the group.
    assert configs["colibri"].enabled is False
    assert configs["openai"].enabled is True


def test_a_managed_entry_enables_a_definition_with_no_settings_group():
    settings = ServiceSettings(_env_file=None, providers={"lmstudio": True})
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(settings, catalog, environ={})
    }

    assert configs["lmstudio"].enabled is True
    assert configs["lmstudio"].display_name == "LM Studio"


def test_every_shipped_inference_definition_starts_disabled():
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    configs = resolve_provider_configs(
        ServiceSettings(_env_file=None), catalog, environ={}
    )

    assert {config.definition_id for config in configs} == {
        "anthropic",
        "colibri",
        "deepseek",
        "gemini",
        "groq",
        "llamacpp",
        "lmstudio",
        "localai",
        "ollama",
        "openai",
        "openrouter",
        "together",
    }
    assert all(config.enabled is False for config in configs)


def test_disabled_shipped_definitions_never_call_a_factory():
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    calls: list[str] = []

    def factory(config, settings):
        calls.append(config.definition_id)
        return None

    providers = ProviderDiscoveryService(
        ServiceSettings(_env_file=None),
        adapter_factories={"openai-compatible": factory},
    ).build(catalog, environ={})

    assert providers == []
    assert calls == []


def test_disable_and_reenable_keep_the_operator_values():
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    environ = {"INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY": "keep-me"}

    enabled = {
        config.definition_id: config
        for config in resolve_provider_configs(
            ServiceSettings(_env_file=None, providers={"lmstudio": True}),
            catalog,
            environ=environ,
        )
    }["lmstudio"]
    disabled = {
        config.definition_id: config
        for config in resolve_provider_configs(
            ServiceSettings(_env_file=None, providers={"lmstudio": False}),
            catalog,
            environ=environ,
        )
    }["lmstudio"]

    assert enabled.enabled is True
    assert disabled.enabled is False
    assert disabled.base_url == enabled.base_url == "http://127.0.0.1:1234/v1"
    assert disabled.display_name == enabled.display_name == "LM Studio"
    assert disabled.api_key is not None
    assert disabled.api_key.get_secret_value() == "keep-me"


def test_enablement_naming_an_unknown_definition_stops_startup():
    settings = ServiceSettings(_env_file=None, providers={"nope": True})
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(settings, catalog, environ={})

    assert caught.value.details["setting"] == "providers.nope"
    assert "unknown integration 'nope'" in str(caught.value)


def test_an_environment_enable_flag_is_refused():
    settings = ServiceSettings(_env_file=None)
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            settings,
            catalog,
            environ={"INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED": "true"},
        )

    assert caught.value.details["setting"] == (
        "INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED"
    )


def test_a_managed_entry_keeps_working_with_a_key_from_the_environment():
    settings = ServiceSettings(_env_file=None, providers={"lmstudio": True})
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(
            settings,
            catalog,
            environ={"INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY": "sk-test"},
        )
    }

    assert configs["lmstudio"].enabled is True
    assert configs["lmstudio"].api_key is not None
    assert configs["lmstudio"].api_key.get_secret_value() == "sk-test"


def test_an_unknown_settings_group_stops_the_load(tmp_path: Path):
    document = _definition("probe")
    document["legacySettings"] = "nope"

    # The loader, not registration, owns the published name list, so startup
    # with injected providers cannot skip the check.
    with pytest.raises(IntegrationLoadError) as caught:
        _catalog(tmp_path, document)

    assert "integration 'probe'" in str(caught.value)
    assert "legacySettings" in str(caught.value)
    assert "settings group 'nope'" in str(caught.value)
    assert "registered: colibri, openai" in str(caught.value)


def test_an_override_definition_may_not_name_a_settings_group(tmp_path: Path):
    document = _definition("probe")
    document["legacySettings"] = "colibri"
    folder = tmp_path / "inference" / "probe"
    folder.mkdir(parents=True)
    (folder / "integration.yaml").write_text(
        yaml.safe_dump(document), encoding="utf-8"
    )

    with pytest.raises(IntegrationLoadError) as caught:
        load_catalog(shipped_catalog(), tmp_path, adapters=KNOWN_ADAPTERS)

    assert "integration 'probe'" in str(caught.value)
    assert "legacySettings" in str(caught.value)
    assert "only a shipped definition" in str(caught.value)


def test_the_environment_cannot_supply_a_common_value() -> None:
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    for name, value in {
        "INFERENCE_COLIBRI_ENABLED": "true",
        "INFERENCE_COLIBRI_BASE_URL": "http://127.0.0.1:9123",
        "INFERENCE_COLIBRI_DISPLAY_NAME": "Colibri env",
        "INFERENCE_COLIBRI_LOCALITY": "local",
        "INFERENCE_OPENAI_ENABLED": "true",
        "INFERENCE_OPENAI_BASE_URL": "https://env.test/v1",
        "INFERENCE_OPENAI_DISPLAY_NAME": "OpenAI env",
        "INFERENCE_OPENAI_LOCALITY": "cloud",
    }.items():
        with pytest.raises(ConfigurationError) as caught:
            resolve_provider_configs(
                ServiceSettings(_env_file=None), catalog, environ={name: value}
            )
        assert caught.value.details["setting"] == name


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


def test_the_shipped_catalog_registers_colibri():
    settings = ServiceSettings(_env_file=None, providers={"colibri": True})
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    providers = ProviderDiscoveryService(settings).build(catalog, environ={})

    assert [provider.provider_id for provider in providers] == ["colibri"]


def test_a_disabled_legacy_group_removes_its_provider():
    settings = ServiceSettings(_env_file=None, colibri={"enabled": False})
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    providers = ProviderDiscoveryService(settings).build(catalog, environ={})

    assert providers == []


def test_the_managed_map_can_disable_a_legacy_provider():
    settings = ServiceSettings(
        _env_file=None,
        providers={"colibri": False},
        colibri={"enabled": True},
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    providers = ProviderDiscoveryService(settings).build(catalog, environ={})

    assert providers == []


def test_an_enabled_provider_without_its_required_key_stops_registration():
    settings = ServiceSettings(_env_file=None, providers={"openai": True})
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(settings, catalog, environ={})

    # The failure must name the definition and the field to set, at startup.
    message = str(caught.value)
    assert "'openai'" in message
    assert "'api_key'" in message
    assert "INFERENCE_INTEGRATIONS_OPENAI__API_KEY" in message
    assert caught.value.details["field"] == "api_key"


def test_a_loopback_endpoint_needs_no_key_for_a_required_api_key():
    settings = ServiceSettings(
        _env_file=None,
        providers={"openai": True},
        openai=OpenAISettings(
            _env_file=None, base_url="http://127.0.0.1:1234/v1"
        ),
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    configs = {
        config.definition_id: config
        for config in resolve_provider_configs(settings, catalog, environ={})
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
        ServiceSettings(_env_file=None, providers={"probe": True}),
        catalog,
        environ={"INFERENCE_INTEGRATIONS_PROBE__API_KEY": "sk-live"},
    )

    # The block is one of the channels that supplies a field, so this must not
    # be refused with advice to set the variable it already set.
    assert config.api_key is not None


def test_a_missing_required_base_url_points_at_the_definition(
    tmp_path: Path,
) -> None:
    document = _in_process_definition()
    document["config"] = [{"name": "base_url", "required": True}]
    catalog = _catalog(tmp_path, document, adapters=IN_PROCESS_ADAPTERS)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None, providers={"local-engine": True}),
            catalog,
            environ={},
        )

    message = str(caught.value)
    assert "INFERENCE_INTEGRATIONS_LOCAL_ENGINE__BASE_URL" not in message
    assert "give the definition an endpoint" in message
    assert caught.value.details["field"] == "base_url"


def test_a_required_base_url_is_supplied_by_the_definition(tmp_path: Path) -> None:
    # The definition endpoint is a value, so `required` cannot fail here. This
    # used to depend on the settings group having no address.
    document = _definition("colibri", endpoint="http://127.0.0.1:8000")
    document["legacySettings"] = "colibri"
    document["config"] = [*document["config"], {"name": "base_url", "required": True}]
    catalog = _catalog(tmp_path, document)

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None, providers={"colibri": True}),
        catalog,
        environ={},
    )

    assert config.base_url == "http://127.0.0.1:8000"


def test_a_required_base_url_is_supplied_by_a_definition_with_a_group(
    tmp_path: Path,
) -> None:
    # The other half of the same rule: an unset group field leaves the
    # definition endpoint in place, so a required `base_url` is not refused.
    document = _definition("openai", endpoint="https://example.test/v1", local=False)
    document["name"] = "Definition OpenAI"
    document["legacySettings"] = "openai"
    document["config"] = [*document["config"], {"name": "base_url", "required": True}]
    catalog = _catalog(tmp_path, document)

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None, providers={"openai": True}),
        catalog,
        environ={},
    )

    # The definition owns all three identity values; nothing falls back to the
    # old Python constants.
    assert config.base_url == "https://example.test/v1"
    assert config.display_name == "Definition OpenAI"
    assert config.locality is Locality.CLOUD


def test_a_local_definition_cannot_be_overridden_to_a_remote_endpoint(
    tmp_path: Path,
) -> None:
    document = _definition("probe", endpoint="http://127.0.0.1:1234/v1", local=True)
    catalog = _catalog(tmp_path, document)

    with pytest.raises(ConfigurationError, match="non-loopback"):
        resolve_provider_configs(
            ServiceSettings(
                _env_file=None,
                integration_endpoints={"probe": "https://remote.example/v1"},
            ),
            catalog,
            environ={},
        )


def test_a_local_locality_cannot_describe_a_remote_endpoint(tmp_path: Path) -> None:
    document = _definition(
        "colibri", endpoint="https://remote.example/v1", local=False
    )
    document["legacySettings"] = "colibri"
    catalog = _catalog(tmp_path, document)
    settings = ServiceSettings(
        _env_file=None,
        colibri=ColibriSettings(
            _env_file=None,
            base_url="https://remote.example/v1",
            locality=Locality.LOCAL,
        ),
    )

    with pytest.raises(ConfigurationError, match="locality local"):
        resolve_provider_configs(settings, catalog, environ={})


def test_a_definition_endpoint_wins_for_a_legacy_group(tmp_path: Path) -> None:
    document = _definition("colibri", endpoint="http://127.0.0.1:9999")
    document["name"] = "Colibri definition"
    document["legacySettings"] = "colibri"
    catalog = _catalog(tmp_path, document)

    (config,) = resolve_provider_configs(
        ServiceSettings(_env_file=None),
        catalog,
        environ={},
    )

    assert config.base_url == "http://127.0.0.1:9999"
    assert config.display_name == "Colibri definition"
    assert config.locality is Locality.LOCAL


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
            ServiceSettings(_env_file=None, providers={"probe": True}),
            catalog,
            environ={},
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
            ServiceSettings(_env_file=None, providers={"probe": True}),
            catalog,
            environ={},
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


def test_a_config_field_nothing_consumes_stops_registration(tmp_path: Path):
    document = _definition("regionful")
    document["config"] = [{"name": "region", "required": True}, *document["config"]]
    catalog = _catalog(tmp_path, document)

    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(
            ServiceSettings(_env_file=None, providers={"regionful": True}),
            catalog,
            environ={},
        )

    # A declaration no route, endpoint or adapter setting reads is dead. The
    # rule is the one #329 and #330 set: no accepted field without a consumer.
    assert "nothing consumes it" in str(caught.value)
    assert caught.value.details["field"] == "config[0].name"
    assert caught.value.details["definition"] == "regionful"


def test_a_dead_config_field_is_refused_even_when_the_definition_is_disabled(
    tmp_path: Path,
):
    document = _definition("regionful")
    document["config"] = [{"name": "region", "required": True}, *document["config"]]
    catalog = _catalog(tmp_path, document)

    # A dead declaration is a definition error, not a deployment choice.
    with pytest.raises(ConfigurationError) as caught:
        resolve_provider_configs(ServiceSettings(_env_file=None), catalog, environ={})

    assert "nothing consumes it" in str(caught.value)


def test_a_required_config_field_the_adapter_owns_stops_the_load(tmp_path: Path):
    document = _definition("probe", endpoint="https://example.test/v1", local=False)
    document["config"] = [{"name": "verify_tls", "required": True}, *document["config"]]

    # The adapter's settings group always holds the field, so the flag could
    # never fail. The loader refuses it, and registration never sees it.
    with pytest.raises(IntegrationLoadError) as caught:
        _catalog(tmp_path, document)

    assert "config[0].required" in str(caught.value)
    assert "'verify_tls'" in str(caught.value)
    assert "openai-compatible" in str(caught.value)


def test_the_shipped_colibri_definition_reaches_its_definition_endpoint():
    settings = ServiceSettings(_env_file=None, providers={"colibri": True})
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    providers = ProviderDiscoveryService(settings).build(catalog, environ={})

    colibri = next(
        provider for provider in providers if provider.provider_id == "colibri"
    )
    assert colibri.display_name == "Colibri"
    assert colibri.locality is Locality.LOCAL
    # The definition endpoint reaches the wire, not only the resolved config.
    assert colibri._client is not None
    assert colibri._client.base_url == "http://127.0.0.1:8000"


def test_the_managed_map_enables_the_openai_definition():
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    providers = ProviderDiscoveryService(
        ServiceSettings(_env_file=None, providers={"openai": True})
    ).build(catalog, environ={"INFERENCE_INTEGRATIONS_OPENAI__API_KEY": "sk-test"})

    assert [provider.provider_id for provider in providers] == ["openai"]


def test_a_definition_id_becomes_the_provider_id(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    providers = ProviderDiscoveryService(
        ServiceSettings(_env_file=None, providers={"lmstudio": True})
    ).build(catalog, environ={})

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
        ServiceSettings(_env_file=None, providers={"lmstudio": True}),
        adapter_factories={
            "openai-compatible": lambda config, settings: _StubProvider(
                config.definition_id
            )
        },
    )

    providers = discovery.build(catalog, environ={})

    assert [provider.provider_id for provider in providers] == ["lmstudio"]


def test_an_adapter_without_a_factory_is_a_configuration_error(tmp_path: Path):
    catalog = _catalog(tmp_path, _definition())

    discovery = ProviderDiscoveryService(
        ServiceSettings(_env_file=None, providers={"lmstudio": True}),
        adapter_factories={},
    )

    with pytest.raises(ConfigurationError) as caught:
        discovery.build(catalog, environ={})

    assert "'lmstudio'" in str(caught.value)
    assert "'openai-compatible'" in str(caught.value)
    assert caught.value.details == {
        "definition": "lmstudio",
        "adapter": "openai-compatible",
    }


def test_the_registry_refuses_metadata_without_a_factory() -> None:
    with pytest.raises(RuntimeError, match="no factory"):
        verify_adapter_registry(
            {**KNOWN_ADAPTERS, "future-adapter": AdapterSpec(
                kind="inference",
                protocols=frozenset({"sse"}),
                routes=KNOWN_ADAPTERS["openai-compatible"].routes,
                settings_group=OpenAISettings,
            )},
            {},
        )


def test_the_registry_refuses_a_factory_without_metadata() -> None:
    with pytest.raises(RuntimeError, match="no spec"):
        verify_adapter_registry(
            {},
            {
                "openai-compatible": AdapterRegistration(
                    spec=KNOWN_ADAPTERS["openai-compatible"],
                    factory=lambda config, settings: None,
                )
            },
        )


def test_the_registry_refuses_a_second_spec_for_a_known_adapter() -> None:
    known = KNOWN_ADAPTERS["openai-compatible"]
    shadow = AdapterSpec(
        kind="inference",
        protocols=frozenset({"sse"}),
        routes=known.routes,
        settings_group=OpenAISettings,
    )
    assert shadow == known and shadow is not known

    with pytest.raises(RuntimeError, match="does not reuse"):
        verify_adapter_registry(
            {"openai-compatible": known},
            {
                "openai-compatible": AdapterRegistration(
                    spec=shadow, factory=lambda config, settings: None
                )
            },
        )


def test_a_failing_factory_is_isolated(tmp_path: Path, caplog):
    catalog = _catalog(tmp_path, _definition())

    def factory(config, settings):
        raise RuntimeError("bad provider")

    discovery = ProviderDiscoveryService(
        ServiceSettings(_env_file=None, providers={"lmstudio": True}),
        adapter_factories={"openai-compatible": factory},
    )

    assert discovery.build(catalog, environ={}) == []
    assert "Provider could not be constructed" in caplog.text
