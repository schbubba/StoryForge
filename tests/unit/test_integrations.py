"""The definition loader: parse, validate, and one duplicate rule.

Each test pins one rule from ``docs/design/declarative-integrations.md``. The
message matters as much as the rejection: it is the only thing an operator sees
when a definition is wrong, so every test checks the named file and field.
"""

from __future__ import annotations

import copy
import json
from fnmatch import fnmatchcase
from pathlib import Path

import pytest
import yaml

from inference.integrations import (
    DEFINITION_FILE_NAME,
    KNOWN_ADAPTERS,
    AdapterSpec,
    IntegrationLoadError,
    ShippedCatalogMissing,
    load_catalog,
    load_directory,
    load_text,
    shipped_catalog,
)
from inference.integrations import paths as integration_paths
from scripts.export_integration_schema import render

ROOT = Path(__file__).resolve().parents[2]
SOURCE = "integrations/inference/openai-compatible/integration.yaml"

ADAPTERS = {
    "openai-compatible": AdapterSpec(kind="inference", protocols=frozenset({"sse"})),
    "rest": AdapterSpec(kind="media", protocols=frozenset({"rest"})),
    "built-in-media": AdapterSpec(kind="media", protocols=frozenset({"none"})),
    "in-process": AdapterSpec(kind="inference", protocols=frozenset({"none"})),
    "colibri": AdapterSpec(kind="inference", protocols=frozenset({"sse"})),
}

#: An in-process engine: no endpoint, and no network protocol.
IN_PROCESS = {
    "schemaVersion": 2,
    "kind": "inference",
    "id": "in-process",
    "name": "In-process engine",
    "description": "Runs inside the service.",
    "version": "1.0",
    "adapter": "in-process",
    "protocol": "none",
    "auth": {"schemes": ["none"]},
    "capabilities": [{"id": "chat"}],
}

INFERENCE = {
    "schemaVersion": 2,
    "kind": "inference",
    "id": "openai-compatible",
    "name": "OpenAI-compatible API",
    "description": "One chat contract for providers that implement the OpenAI API.",
    "version": "1.0",
    "adapter": "openai-compatible",
    "protocol": "sse",
    "endpoint": {"default": "https://api.openai.com/v1", "configurable": True},
    "auth": {
        "schemes": ["bearer"],
        "fields": [
            {"name": "api_key", "secret": True, "required": True},
            {
                "name": "base_url",
                "secret": False,
                "required": False,
                "default": "https://api.openai.com/v1",
            },
        ],
    },
    "capabilities": [{"id": "chat"}, {"id": "list_models"}],
    "unsupported": [
        {
            "feature": "video_generation",
            "reason": "The chat contract has no video request.",
        }
    ],
}

MEDIA = {
    "schemaVersion": 2,
    "kind": "media",
    "id": "openai-images",
    "name": "OpenAI image generation",
    "description": "Image generation over the images API.",
    "version": "1.0",
    "adapter": "rest",
    "protocol": "rest",
    "endpoint": {"default": "https://api.openai.com/v1"},
    "auth": {
        "schemes": ["bearer"],
        "fields": [{"name": "api_key", "secret": True, "required": True}],
    },
    "config": [{"name": "size", "default": "1024x1024"}],
    "capabilities": [
        {
            "id": "generate",
            "method": "POST",
            "path": "images/generations",
            "request": "openai-image",
            "response": {
                "kind": "image",
                "result": "data[*].b64_json",
                "encoding": "base64",
                "media_type": "image/png",
            },
        }
    ],
    "media": {
        "modality": "image",
        "model": "gpt-image-1",
        "licence": "Proprietary, OpenAI terms",
        "execution": "hosted",
        "capabilities": ["image", "hosted", "network"],
    },
}

BUILT_IN = {
    "schemaVersion": 2,
    "kind": "media",
    "id": "built-in-probe",
    "name": "Built-in probe",
    "description": "A probe.",
    "version": "1.0",
    "adapter": "built-in-media",
    "protocol": "none",
    "auth": {
        "schemes": ["none"],
        "fields": [{"name": "api_key", "secret": True}],
    },
    "config": [{"name": "size", "default": "1024x1024"}],
    "capabilities": [{"id": "generate"}],
    "media": {
        "modality": "image",
        "model": "probe-v1",
        "licence": "CC0-1.0",
        "execution": "local",
    },
}


def _load(document: dict | None = None, *, source: str = SOURCE, adapters=ADAPTERS):
    return load_text(
        yaml.safe_dump(document if document is not None else INFERENCE),
        source=source,
        adapters=adapters,
    )


def _rejects(document: dict, *fragments: str, adapters=ADAPTERS) -> str:
    with pytest.raises(IntegrationLoadError) as caught:
        _load(document, adapters=adapters)
    message = str(caught.value)
    for fragment in fragments:
        assert fragment in message, message
    return message


def _write(root: Path, kind: str, integration_id: str, document: dict) -> Path:
    directory = root / kind / integration_id
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / DEFINITION_FILE_NAME
    path.write_text(yaml.safe_dump(document), encoding="utf-8")
    return path


# -- the two design examples ----------------------------------------------


def test_a_valid_inference_definition_loads() -> None:
    loaded = _load()

    assert loaded.definition.id == "openai-compatible"
    assert loaded.definition.protocol == "sse"
    assert [capability.id for capability in loaded.definition.capabilities] == [
        "chat",
        "list_models",
    ]
    assert loaded.source == SOURCE
    assert len(loaded.digest) == 64
    assert set(loaded.digest) <= set("0123456789abcdef")


def test_the_non_inference_example_loads() -> None:
    loaded = _load(
        MEDIA,
        source="integrations/media/openai-images/integration.yaml",
    )

    assert loaded.definition.kind == "media"
    response = loaded.definition.capabilities[0].response
    assert response is not None
    assert response.kind == "image"
    assert response.result == "data[*].b64_json"
    assert loaded.definition.media is not None
    assert loaded.definition.media.model == "gpt-image-1"


# -- parsing ---------------------------------------------------------------


def test_malformed_yaml_names_the_file() -> None:
    with pytest.raises(IntegrationLoadError) as caught:
        load_text("kind: [", source=SOURCE, adapters=ADAPTERS)

    assert SOURCE in str(caught.value)
    assert "invalid YAML" in str(caught.value)


def test_a_missing_file_directory_is_not_an_error(tmp_path: Path) -> None:
    assert load_directory(tmp_path / "absent", adapters=ADAPTERS) == ()


def test_a_file_with_another_name_is_rejected(tmp_path: Path) -> None:
    path = tmp_path / "inference" / "openai-compatible" / "provider.yaml"
    path.parent.mkdir(parents=True)
    path.write_text(yaml.safe_dump(INFERENCE), encoding="utf-8")

    with pytest.raises(IntegrationLoadError) as caught:
        load_directory(tmp_path, adapters=ADAPTERS)

    assert str(path) in str(caught.value)
    assert f"must be named '{DEFINITION_FILE_NAME}'" in str(caught.value)


def test_a_yml_suffix_is_rejected(tmp_path: Path) -> None:
    path = tmp_path / "inference" / "openai-compatible" / "integration.yml"
    path.parent.mkdir(parents=True)
    path.write_text(yaml.safe_dump(INFERENCE), encoding="utf-8")

    with pytest.raises(IntegrationLoadError) as caught:
        load_directory(tmp_path, adapters=ADAPTERS)

    assert str(path) in str(caught.value)
    assert "must be named 'integration.yaml', not 'integration.yml'" in str(caught.value)


def test_a_merge_key_is_named() -> None:
    text = (
        "defaults: &defaults\n  schemes: [bearer]\n"
        + yaml.safe_dump(INFERENCE).replace(
            "auth:\n", "auth:\n  <<: *defaults\n", 1
        )
    )

    with pytest.raises(IntegrationLoadError) as caught:
        load_text(text, source=SOURCE, adapters=ADAPTERS)

    assert "merge keys ('<<') are not supported" in str(caught.value)


def test_a_duplicate_yaml_key_is_rejected() -> None:
    text = yaml.safe_dump(INFERENCE) + "\ncapabilities: []\n"

    with pytest.raises(IntegrationLoadError) as caught:
        load_text(text, source=SOURCE, adapters=ADAPTERS)

    assert "duplicate key 'capabilities'" in str(caught.value)


def test_a_file_that_is_not_utf8_names_the_file(tmp_path: Path) -> None:
    path = tmp_path / "inference" / "broken" / DEFINITION_FILE_NAME
    path.parent.mkdir(parents=True)
    path.write_bytes(b"\xff\xfe\x00")

    with pytest.raises(IntegrationLoadError) as caught:
        load_directory(tmp_path, adapters=ADAPTERS)

    assert "not valid UTF-8" in str(caught.value)


def test_an_unsupported_schema_version_needs_a_newer_build() -> None:
    document = copy.deepcopy(INFERENCE)
    document["schemaVersion"] = 3

    _rejects(document, SOURCE, "schemaVersion", "needs a newer build")


@pytest.mark.parametrize("declared", [True, 1.0, "1", 0, 1])
def test_a_schema_version_that_is_not_the_integer_two_is_rejected(
    declared: object,
) -> None:
    document = copy.deepcopy(INFERENCE)
    document["schemaVersion"] = declared

    _rejects(document, "schemaVersion", "must be the integer 2")


def test_a_missing_required_field_is_named() -> None:
    document = copy.deepcopy(INFERENCE)
    del document["protocol"]

    _rejects(document, "protocol: required field is missing")


# -- unknown fields --------------------------------------------------------


def test_an_unknown_top_level_field_suggests_the_real_one() -> None:
    document = copy.deepcopy(INFERENCE)
    document["adapterId"] = "openai-compatible"

    _rejects(
        document,
        "adapterId: unknown field",
        "did you mean 'adapter'",
    )


def test_a_union_error_reports_the_field_without_the_branch_tag() -> None:
    document = copy.deepcopy(INFERENCE)
    document["config"] = [{"name": "settings", "default": {"a": 1}}]

    message = _rejects(document, "config[0].default:")

    assert ".dict" not in message


def test_a_config_field_takes_a_list_of_literal_strings() -> None:
    document = copy.deepcopy(INFERENCE)
    document["config"] = [
        {"name": "excluded_model_patterns", "default": ["*embedding*", "*tts*"]}
    ]

    loaded = _load(document)

    assert loaded.definition.config[0].default == ["*embedding*", "*tts*"]


def test_public_config_fields_declare_types_and_allowed_values() -> None:
    document = copy.deepcopy(INFERENCE)
    document["publicConfig"] = [
        {"name": "organization", "type": "string"},
        {"name": "service_tier", "allowed": ["auto", "flex"]},
        {"name": "max_concurrency", "type": "integer"},
    ]

    loaded = _load(document)

    fields = loaded.definition.publicConfig
    assert [field.name for field in fields] == [
        "organization",
        "service_tier",
        "max_concurrency",
    ]
    assert fields[0].type == "string"
    assert fields[1].allowed == ("auto", "flex")
    assert fields[2].type == "integer"


def test_public_config_field_needs_a_type_or_allowed_values() -> None:
    document = copy.deepcopy(INFERENCE)
    document["publicConfig"] = [{"name": "organization"}]

    _rejects(
        document,
        "publicConfig[0]",
        "needs a type or at least one allowed value",
    )


@pytest.mark.parametrize(
    "field",
    [
        {"name": "access_token", "type": "string"},
        {"name": "client_secret", "type": "string"},
        {"name": "web_endpoint", "type": "string"},
        {"name": "host", "type": "string"},
        {"name": "key", "type": "string"},
    ],
)
def test_public_config_refuses_secret_and_endpoint_names(field: dict) -> None:
    document = copy.deepcopy(INFERENCE)
    document["publicConfig"] = [field]

    message = _rejects(document, "publicConfig[0].name")

    assert "publicConfig" in message
    assert "secret" in message or "endpoint" in message


def test_public_config_allowed_values_need_a_string_type() -> None:
    document = copy.deepcopy(INFERENCE)
    document["publicConfig"] = [
        {"name": "retries", "type": "integer", "allowed": ["1", "2"]}
    ]

    _rejects(document, "publicConfig[0].allowed", "allowed values are strings")


def test_public_config_allowed_values_are_non_empty_and_unique() -> None:
    empty = copy.deepcopy(INFERENCE)
    empty["publicConfig"] = [{"name": "region", "allowed": []}]
    _rejects(empty, "publicConfig[0].allowed", "must not be empty")

    repeated = copy.deepcopy(INFERENCE)
    repeated["publicConfig"] = [{"name": "region", "allowed": ["eu", "eu"]}]
    _rejects(repeated, "publicConfig[0].allowed", "is repeated")


def test_public_config_refuses_duplicate_and_declared_names() -> None:
    duplicate = copy.deepcopy(INFERENCE)
    duplicate["publicConfig"] = [
        {"name": "organization", "type": "string"},
        {"name": "organization", "type": "string"},
    ]
    _rejects(duplicate, "publicConfig[1].name", "declared twice")

    declared = copy.deepcopy(INFERENCE)
    declared["config"] = [{"name": "region", "default": "eu"}]
    declared["publicConfig"] = [{"name": "region", "type": "string"}]
    _rejects(declared, "publicConfig[0].name", "already declared")


def test_a_config_list_default_holds_no_placeholders() -> None:
    document = copy.deepcopy(INFERENCE)
    document["config"] = [
        {"name": "excluded_model_patterns", "default": ["*{model}*"]}
    ]

    _rejects(document, "config[0].default", "literal strings")


def test_a_list_field_given_a_mapping_says_list() -> None:
    document = copy.deepcopy(INFERENCE)
    document["capabilities"] = {"id": "chat"}

    _rejects(document, "capabilities: must be a list")


def test_an_unknown_capability_field_names_the_nested_field() -> None:
    document = copy.deepcopy(INFERENCE)
    document["capabilities"][1]["tool_calls"] = True

    _rejects(document, "capabilities[1].tool_calls: unknown field")


# -- adapters, kinds and protocols ------------------------------------------


def test_an_unknown_adapter_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["adapter"] = "cohere"

    _rejects(
        document,
        "adapter: unknown adapter 'cohere'",
        "registered: built-in-media, colibri, in-process, openai-compatible, rest",
    )


def test_a_media_definition_may_not_name_a_settings_group() -> None:
    document = copy.deepcopy(MEDIA)
    document["legacySettings"] = "openai"

    # Only an inference definition registers a provider, so the field would be
    # inert on a media file. The loader refuses it instead.
    _rejects(
        document,
        "legacySettings",
        "integration 'openai-images'",
        "only an inference definition",
    )


def test_a_kind_that_disagrees_with_the_adapter_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["adapter"] = "rest"

    _rejects(document, "kind", "handles kind 'media', not 'inference'")


def test_a_protocol_the_adapter_does_not_support_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["protocol"] = "rest"

    _rejects(document, "protocol", "does not support protocol 'rest'", "sse")


@pytest.mark.parametrize("flag", ["streaming", "tools", "structured_output"])
def test_a_capability_cannot_claim_a_flag_the_adapter_owns(flag: str) -> None:
    # The adapter advertises what it can send. A definition that claims a flag
    # would not reach it, so the loader refuses the field.
    document = copy.deepcopy(INFERENCE)
    document["capabilities"][0][flag] = True

    _rejects(document, f"capabilities[0].{flag}: unknown field")


def test_a_quirks_section_is_rejected() -> None:
    # A provider quirk is adapter code. The registry is gone, so a definition
    # cannot name one.
    document = copy.deepcopy(INFERENCE)
    document["quirks"] = ["anthropic-tool-blocks"]

    _rejects(document, "quirks")


# -- fields and substitutions ---------------------------------------------


def test_a_secret_field_must_not_carry_a_default() -> None:
    document = copy.deepcopy(INFERENCE)
    document["auth"]["fields"][0]["default"] = "sk-live"

    _rejects(
        document,
        "auth.fields[0].default",
        "must not carry a default",
        "secret store",
    )


def test_a_duplicate_auth_field_name_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["auth"]["fields"].append({"name": "api_key", "secret": False})

    _rejects(document, "auth.fields[2].name", "already declared in auth.fields[0]")


def test_a_field_declared_twice_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["config"] = [{"name": "api_key"}]

    _rejects(document, "config[0].name", "already declared in auth.fields[0]")


def test_an_undeclared_placeholder_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["capabilities"][0].update({"method": "POST", "path": "chat/{deployment}"})

    _rejects(document, "capabilities[0].path", "undeclared field 'deployment'")


def test_a_declared_placeholder_is_accepted() -> None:
    document = copy.deepcopy(INFERENCE)
    document["config"] = [{"name": "deployment", "required": True}]
    document["capabilities"][0].update({"method": "POST", "path": "chat/{deployment}"})

    loaded = _load(document)

    assert loaded.definition.capabilities[0].path == "chat/{deployment}"


@pytest.mark.parametrize("path", ["chat/{deployment", "chat/{}", "chat/deployment}"])
def test_a_malformed_placeholder_is_rejected(path: str) -> None:
    document = copy.deepcopy(INFERENCE)
    document["capabilities"][0].update({"method": "POST", "path": path})

    _rejects(document, "capabilities[0].path", "'{name}' placeholder")


def test_method_and_path_must_appear_together() -> None:
    document = copy.deepcopy(INFERENCE)
    document["capabilities"][0]["method"] = "POST"

    _rejects(document, "capabilities[0].method", "must appear together")


def test_duplicate_capability_ids_are_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["capabilities"][1]["id"] = "chat"

    _rejects(document, "capabilities[1].id", "duplicate capability 'chat'")


# -- required, where it can and cannot be enforced --------------------------


@pytest.mark.parametrize("name", ["display_name", "locality"])
def test_required_is_refused_on_a_name_the_definition_always_supplies(name: str) -> None:
    # `name` fills the first and the endpoint fills the second, so the flag could
    # never fail. Refuse it instead of ignoring it.
    document = copy.deepcopy(INFERENCE)
    document["config"] = [{"name": name, "required": True}]

    _rejects(document, "config[0].required", f"'{name}'", "cannot fail")


def test_required_is_refused_on_a_common_auth_field() -> None:
    document = copy.deepcopy(INFERENCE)
    document["auth"]["fields"].append(
        {"name": "display_name", "secret": False, "required": True}
    )

    _rejects(document, "auth.fields[2].required", "'display_name'", "cannot fail")


def _shipped_openai() -> dict:
    """The real definition, so the rule reads the real adapter settings table."""
    path = ROOT / "integrations" / "inference" / "openai" / "integration.yaml"
    return yaml.safe_load(path.read_text(encoding="utf-8"))


def _load_shipped(document: dict):
    return load_text(
        yaml.safe_dump(document),
        source="integrations/inference/openai/integration.yaml",
        adapters=KNOWN_ADAPTERS,
    )


@pytest.mark.parametrize(
    "name", ["verify_tls", "request_timeout_seconds", "max_concurrency"]
)
def test_required_is_refused_on_a_field_the_adapter_settings_group_owns(
    name: str,
) -> None:
    # The settings model always holds a value, so the flag could never fail.
    document = _shipped_openai()
    document["config"] = [{"name": name, "required": True}]

    with pytest.raises(IntegrationLoadError) as caught:
        _load_shipped(document)

    message = str(caught.value)
    assert "config[0].required" in message, message
    assert f"'{name}'" in message, message
    assert "openai-compatible" in message, message
    assert "cannot fail" in message, message


def test_required_is_refused_on_a_settings_owned_auth_field() -> None:
    document = _shipped_openai()
    document["auth"]["fields"].append(
        {"name": "request_timeout_seconds", "secret": False, "required": True}
    )

    with pytest.raises(IntegrationLoadError) as caught:
        _load_shipped(document)

    message = str(caught.value)
    assert "auth.fields[1].required" in message, message
    assert "'request_timeout_seconds'" in message, message
    assert "cannot fail" in message, message


def test_a_required_field_the_settings_group_does_not_own_is_accepted() -> None:
    document = _shipped_openai()
    document["config"] = [{"name": "deployment", "required": True}]

    loaded = _load_shipped(document)

    assert loaded.definition.config[0].required is True


def test_a_settings_owned_field_with_required_false_is_accepted() -> None:
    document = _shipped_openai()
    document["config"] = [{"name": "verify_tls", "required": False}]

    loaded = _load_shipped(document)

    assert loaded.definition.config[0].required is False


def test_a_required_base_url_is_still_accepted() -> None:
    # A definition whose named settings group holds no address can genuinely
    # lack one, so the flag is enforced; registration proves the refusal below.
    document = copy.deepcopy(INFERENCE)
    document["auth"]["fields"] = [
        field for field in document["auth"]["fields"] if field["name"] != "base_url"
    ]
    document["config"] = [{"name": "base_url", "required": True}]

    loaded = _load(document)

    assert loaded.definition.config[0].name == "base_url"
    assert loaded.definition.config[0].required is True


def test_a_required_api_key_is_still_accepted() -> None:
    # A remote endpoint can genuinely lack a key, so the flag has meaning.
    loaded = _load()

    assert loaded.definition.auth.fields[0].name == "api_key"
    assert loaded.definition.auth.fields[0].required is True


@pytest.mark.parametrize("section", ["auth.fields", "config"])
def test_a_media_definition_refuses_required_until_it_is_enforced(
    section: str,
) -> None:
    # The built-in media adapter checks no required value, so nothing would.
    document = copy.deepcopy(BUILT_IN)
    if section == "auth.fields":
        document["auth"]["fields"][0]["required"] = True
        field = "auth.fields[0].required"
    else:
        document["config"][0]["required"] = True
        field = "config[0].required"

    _rejects(document, field, "media", "checks no required value")


def test_a_rest_media_definition_accepts_required() -> None:
    loaded = _load(MEDIA, source="integrations/media/openai-images/integration.yaml")

    assert loaded.definition.auth.fields[0].required is True


# -- endpoints -------------------------------------------------------------


def test_an_endpoint_must_not_carry_credentials() -> None:
    document = copy.deepcopy(INFERENCE)
    document["endpoint"] = {"default": "https://user:secret@api.openai.com/v1"}

    _rejects(document, "endpoint.default", "must not carry credentials")


def test_a_placeholder_in_the_endpoint_must_be_declared() -> None:
    document = copy.deepcopy(INFERENCE)
    document["endpoint"] = {"default": "https://{region}.api.openai.com/v1"}

    _rejects(document, "endpoint.default", "undeclared field 'region'")


def test_a_declared_placeholder_in_the_endpoint_is_accepted() -> None:
    document = copy.deepcopy(INFERENCE)
    document["config"] = [{"name": "region", "required": True}]
    document["endpoint"] = {"default": "https://{region}.api.openai.com/v1"}

    loaded = _load(document)

    assert loaded.definition.endpoint.default == "https://{region}.api.openai.com/v1"


def test_an_in_process_definition_needs_no_endpoint() -> None:
    loaded = _load(IN_PROCESS, source="integrations/inference/in-process/integration.yaml")

    assert loaded.definition.endpoint is None
    assert loaded.definition.protocol == "none"


def test_an_in_process_definition_must_not_declare_an_endpoint() -> None:
    document = copy.deepcopy(IN_PROCESS)
    document["endpoint"] = {"default": "http://127.0.0.1:9000", "local": True}

    _rejects(document, "endpoint", "must not declare an endpoint")


def test_a_network_definition_needs_an_endpoint() -> None:
    document = copy.deepcopy(INFERENCE)
    del document["endpoint"]

    _rejects(document, "endpoint is required when protocol is 'sse'")


def test_an_uppercase_https_scheme_is_accepted() -> None:
    document = copy.deepcopy(INFERENCE)
    document["endpoint"] = {"default": "HTTPS://api.openai.com/v1"}

    loaded = _load(document)

    assert loaded.definition.endpoint.default == "HTTPS://api.openai.com/v1"


def test_an_endpoint_without_a_host_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["endpoint"] = {"default": "https://"}

    _rejects(document, "endpoint.default", "absolute URL with a host")


def test_an_endpoint_with_whitespace_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["endpoint"] = {"default": "https://api.openai.com/v1 "}

    _rejects(document, "endpoint.default", "must not start or end with whitespace")


def test_a_plain_http_endpoint_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["endpoint"] = {"default": "http://127.0.0.1:8080"}

    _rejects(document, "endpoint.default", "must use https", "endpoint.local")


def test_a_local_endpoint_may_use_http() -> None:
    document = copy.deepcopy(INFERENCE)
    document["endpoint"] = {"default": "http://127.0.0.1:8080", "local": True}

    assert _load(document).definition.endpoint.local is True


def test_a_local_endpoint_must_use_a_loopback_host() -> None:
    document = copy.deepcopy(INFERENCE)
    document["endpoint"] = {"default": "http://example.com", "local": True}

    _rejects(document, "endpoint.default", "loopback")


# -- catalog ---------------------------------------------------------------


def test_a_second_override_entry_is_rejected(tmp_path: Path) -> None:
    shipped = tmp_path / "shipped"
    overrides = tmp_path / "overrides"
    _write(shipped, "inference", "openai-compatible", INFERENCE)
    _write(overrides, "inference", "first", INFERENCE)
    _write(overrides, "inference", "second", INFERENCE)

    with pytest.raises(IntegrationLoadError) as caught:
        load_catalog(shipped, overrides, adapters=ADAPTERS)

    assert "a second definition for inference 'openai-compatible'" in str(caught.value)
    assert "remove one" in str(caught.value)


def test_an_override_replaces_the_shipped_definition(tmp_path: Path) -> None:
    shipped = tmp_path / "shipped"
    overrides = tmp_path / "overrides"
    _write(shipped, "inference", "openai-compatible", INFERENCE)
    changed = copy.deepcopy(INFERENCE)
    changed["description"] = "Local override."
    _write(overrides, "inference", "openai-compatible", changed)

    shipped_only = load_catalog(shipped, adapters=ADAPTERS)
    merged = load_catalog(shipped, overrides, adapters=ADAPTERS)

    entry = merged.get("inference", "openai-compatible")
    assert entry is not None
    assert entry.definition.description == "Local override."
    assert merged.digest != shipped_only.digest
    assert len(merged) == 1


def test_a_user_definition_with_another_version_is_a_conflict(tmp_path: Path) -> None:
    shipped = tmp_path / "shipped"
    overrides = tmp_path / "overrides"
    _write(shipped, "inference", "openai-compatible", INFERENCE)
    changed = copy.deepcopy(INFERENCE)
    changed["version"] = "2.0"
    _write(overrides, "inference", "openai-compatible", changed)

    with pytest.raises(IntegrationLoadError) as caught:
        load_catalog(shipped, overrides, adapters=ADAPTERS)

    message = str(caught.value)
    assert "version: version '2.0' conflicts with '1.0'" in message
    assert "remove one" in message


def test_an_id_that_is_not_path_safe_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["id"] = "OpenAI Compatible"

    _rejects(document, "id", "must match")


def test_a_limits_section_is_rejected_as_unknown() -> None:
    # Limits were accepted but never applied. Their removal is the contract:
    # a definition cannot declare a bound the runtime ignores.
    document = copy.deepcopy(INFERENCE)
    document["limits"] = {"timeoutSeconds": 5}

    _rejects(document, "limits")


def test_a_definition_that_still_declares_limits_fails_a_directory_load(
    tmp_path: Path,
) -> None:
    # The startup path reads a directory, not one text document, so the real
    # operator entry point must refuse the removed field too.
    document = copy.deepcopy(INFERENCE)
    document["limits"] = {"timeoutSeconds": 5}
    _write(tmp_path, "inference", "openai-compatible", document)

    with pytest.raises(IntegrationLoadError) as caught:
        load_directory(tmp_path, adapters=ADAPTERS)

    assert "limits" in str(caught.value)
    assert DEFINITION_FILE_NAME in str(caught.value)


def test_an_auth_scheme_outside_the_closed_list_is_rejected() -> None:
    document = copy.deepcopy(INFERENCE)
    document["auth"]["schemes"] = ["cookie"]

    _rejects(document, "auth.schemes[0]", "must be one of")


def test_two_shipped_definitions_with_the_same_id_are_an_error(
    tmp_path: Path,
) -> None:
    _write(tmp_path, "inference", "first", INFERENCE)
    _write(tmp_path, "inference", "second", INFERENCE)

    with pytest.raises(IntegrationLoadError) as caught:
        load_catalog(tmp_path, adapters=ADAPTERS)

    assert "already exists" in str(caught.value)
    assert "shipped definitions must be unique" in str(caught.value)


def test_the_catalog_lists_one_kind(tmp_path: Path) -> None:
    shipped = tmp_path / "shipped"
    _write(shipped, "inference", "openai-compatible", INFERENCE)
    _write(shipped, "media", "openai-images", MEDIA)

    catalog = load_catalog(shipped, adapters=ADAPTERS)

    assert [entry.definition.id for entry in catalog.for_kind("media")] == [
        "openai-images"
    ]
    assert len(catalog.for_kind("inference")) == 1


def test_the_catalog_hash_is_stable_and_covers_content(tmp_path: Path) -> None:
    first = tmp_path / "one"
    second = tmp_path / "two"
    _write(first, "inference", "openai-compatible", INFERENCE)
    _write(second, "inference", "openai-compatible", INFERENCE)

    assert load_catalog(first, adapters=ADAPTERS).digest == load_catalog(
        second, adapters=ADAPTERS
    ).digest

    changed = copy.deepcopy(INFERENCE)
    changed["description"] = "Changed."
    _write(second, "inference", "openai-compatible", changed)

    assert load_catalog(first, adapters=ADAPTERS).digest != load_catalog(
        second, adapters=ADAPTERS
    ).digest


def test_loading_never_writes_to_the_directories(tmp_path: Path) -> None:
    shipped = tmp_path / "shipped"
    overrides = tmp_path / "overrides"
    _write(shipped, "inference", "openai-compatible", INFERENCE)
    _write(overrides, "inference", "openai-compatible", INFERENCE)
    before = sorted(
        (path.relative_to(tmp_path), path.read_bytes(), path.stat().st_mtime_ns)
        for path in tmp_path.rglob("*")
        if path.is_file()
    )

    load_catalog(shipped, overrides, adapters=ADAPTERS)

    after = sorted(
        (path.relative_to(tmp_path), path.read_bytes(), path.stat().st_mtime_ns)
        for path in tmp_path.rglob("*")
        if path.is_file()
    )
    assert after == before


# -- the published schema --------------------------------------------------


def test_shipped_catalog_is_the_authoring_directory_in_a_checkout() -> None:
    assert shipped_catalog() == ROOT / "integrations"


def test_shipped_catalog_fails_when_the_package_ships_none(
    monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    monkeypatch.setattr(integration_paths, "_PACKAGE_CATALOG", tmp_path / "package")
    monkeypatch.setattr(integration_paths, "_SOURCE_CATALOG", tmp_path / "source")

    with pytest.raises(ShippedCatalogMissing) as caught:
        shipped_catalog()

    assert "built without its definitions" in str(caught.value)


def test_the_shipped_definitions_load() -> None:
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    assert sorted(catalog.entries) == [
        ("inference", "anthropic"),
        ("inference", "colibri"),
        ("inference", "deepseek"),
        ("inference", "gemini"),
        ("inference", "groq"),
        ("inference", "llamacpp"),
        ("inference", "lmstudio"),
        ("inference", "localai"),
        ("inference", "ollama"),
        ("inference", "openai"),
        ("inference", "openrouter"),
        ("inference", "together"),
        ("media", "ace-step"),
        ("media", "deepgram-aura-2"),
        ("media", "fake-image"),
        ("media", "fake-music"),
        ("media", "fake-sound-effect"),
        ("media", "fake-speech"),
        ("media", "fake-video"),
        ("media", "kokoro"),
        ("media", "openai-images"),
        ("media", "together-images"),
    ]
    anthropic = catalog.get("inference", "anthropic")
    colibri = catalog.get("inference", "colibri")
    llamacpp = catalog.get("inference", "llamacpp")
    lmstudio = catalog.get("inference", "lmstudio")
    openai = catalog.get("inference", "openai")
    assert (
        anthropic is not None
        and colibri is not None
        and llamacpp is not None
        and lmstudio is not None
        and openai is not None
    )
    assert anthropic.definition.adapter == "anthropic"
    assert anthropic.definition.endpoint is not None
    assert anthropic.definition.endpoint.default == "https://api.anthropic.com"
    assert openai.definition.adapter == "openai-compatible"
    assert llamacpp.definition.adapter == "openai-compatible"
    assert llamacpp.definition.endpoint is not None
    assert llamacpp.definition.endpoint.default == "http://127.0.0.1:9931/v1"
    assert llamacpp.definition.endpoint.local is True
    assert llamacpp.definition.auth.schemes == ("none", "bearer")
    assert lmstudio.definition.adapter == "openai-compatible"
    assert lmstudio.definition.endpoint is not None
    assert lmstudio.definition.endpoint.default == "http://127.0.0.1:1234/v1"
    assert lmstudio.definition.endpoint.local is True
    assert lmstudio.definition.auth.schemes == ("none",)
    assert colibri.definition.endpoint is not None
    assert colibri.definition.endpoint.configurable is True
    assert openai.definition.endpoint is not None
    assert openai.definition.endpoint.default.startswith("https://")
    assert {entry.definition.adapter for entry in catalog.entries.values()} <= set(
        KNOWN_ADAPTERS
    )


@pytest.mark.parametrize(
    (
        "provider_id",
        "endpoint",
        "local",
        "max_tokens_field",
        "json_schema_supported",
    ),
    [
        (
            "gemini",
            "https://generativelanguage.googleapis.com/v1beta/openai",
            False,
            "max_tokens",
            True,
        ),
        (
            "groq",
            "https://api.groq.com/openai/v1",
            False,
            "max_completion_tokens",
            True,
        ),
        (
            "openrouter",
            "https://openrouter.ai/api/v1",
            False,
            "max_tokens",
            True,
        ),
        ("together", "https://api.together.ai/v1", False, "max_tokens", True),
        ("deepseek", "https://api.deepseek.com", False, "max_tokens", False),
        ("ollama", "http://127.0.0.1:11434/v1", True, "max_tokens", True),
        ("localai", "http://127.0.0.1:8080/v1", True, "max_tokens", True),
    ],
)
def test_a_new_text_provider_names_its_endpoint_and_tuning(
    provider_id: str,
    endpoint: str,
    local: bool,
    max_tokens_field: str,
    json_schema_supported: bool,
) -> None:
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    entry = catalog.get("inference", provider_id)

    assert entry is not None
    assert entry.definition.adapter == "openai-compatible"
    assert entry.definition.endpoint is not None
    assert entry.definition.endpoint.default == endpoint
    assert entry.definition.endpoint.local is local
    config = {field.name: field.default for field in entry.definition.config}
    assert config["max_tokens_field"] == max_tokens_field
    assert config["json_schema_supported"] is json_schema_supported


@pytest.mark.parametrize(
    ("provider_id", "model_id"),
    [
        ("gemini", "gemini-2.5-flash-preview-tts"),
        ("gemini", "gemini-2.5-flash-native-audio-preview"),
        ("groq", "whisper-large-v3"),
        ("groq", "llama-guard-4-12b"),
        ("together", "black-forest-labs/FLUX.1-schnell"),
        ("together", "stabilityai/stable-diffusion-xl-base-1.0"),
        ("together", "Wan-AI/Wan2.1-T2V-14B"),
        ("together", "BAAI/bge-large-en-v1.5"),
        ("together", "Salesforce/Llama-Rank-V1"),
        ("ollama", "all-minilm"),
        ("ollama", "bge-m3"),
        ("localai", "stablediffusion"),
        ("localai", "musicgen"),
        ("localai", "piper"),
    ],
)
def test_a_shipped_exclusion_hides_a_non_chat_model(
    provider_id: str, model_id: str
) -> None:
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    entry = catalog.get("inference", provider_id)

    assert entry is not None
    config = {field.name: field.default for field in entry.definition.config}
    patterns = config["excluded_model_patterns"]
    assert any(fnmatchcase(model_id, pattern) for pattern in patterns), patterns


def test_the_published_schema_expresses_the_endpoint_rule() -> None:
    schema = json.loads(render())
    rules = [entry for entry in schema.get("allOf", []) if "if" in entry]

    assert len(rules) == 1
    rule = rules[0]
    assert rule["if"] == {
        "properties": {"protocol": {"const": "none"}},
        "required": ["protocol"],
    }
    assert rule["then"] == {"properties": {"endpoint": {"type": "null"}}}
    assert rule["else"] == {
        "required": ["endpoint"],
        "properties": {"endpoint": {"type": "object"}},
    }


MISSING = object()


@pytest.mark.parametrize("protocol", ["none", "sse", "rest"])
@pytest.mark.parametrize("endpoint", [MISSING, None, "object"])
def test_the_published_endpoint_rule_agrees_with_the_loader(
    protocol: str, endpoint: object
) -> None:
    """The published rule and the loader must accept and reject the same files."""
    document = copy.deepcopy(
        {"none": IN_PROCESS, "sse": INFERENCE, "rest": MEDIA}[protocol]
    )
    assert document["protocol"] == protocol
    if endpoint is MISSING:
        document.pop("endpoint", None)
    elif endpoint is None:
        document["endpoint"] = None
    else:
        document["endpoint"] = {"default": "https://api.example.com"}

    try:
        _load(document)
    except IntegrationLoadError:
        loader_accepts = False
    else:
        loader_accepts = True

    rule = next(
        entry for entry in json.loads(render())["allOf"] if "if" in entry
    )
    branch = (
        rule["then"] if document["protocol"] == "none" else rule["else"]
    )
    schema_accepts = all(name in document for name in branch.get("required", []))
    for name, condition in branch.get("properties", {}).items():
        if name not in document:
            continue
        if condition.get("type") == "null" and document[name] is not None:
            schema_accepts = False
        if condition.get("type") == "object" and not isinstance(
            document[name], dict
        ):
            schema_accepts = False

    assert schema_accepts is loader_accepts


def test_shipped_definitions_declare_public_config_fields() -> None:
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    openai = catalog.get("inference", "openai")
    assert openai is not None
    fields = {field.name: field for field in openai.definition.publicConfig}
    assert set(fields) == {"organization", "project", "service_tier"}
    assert fields["organization"].type == "string"
    assert fields["service_tier"].allowed == ("auto", "default", "flex", "priority")

    images = catalog.get("media", "openai-images")
    assert images is not None
    assert [field.name for field in images.definition.publicConfig] == [
        "organization",
        "project",
    ]


def test_the_committed_json_schema_matches_the_models() -> None:
    path = ROOT / "schemas" / "integration.schema.json"

    assert path.is_file(), (
        "schemas/integration.schema.json is missing; run "
        "`python scripts/export_integration_schema.py`"
    )
    assert path.read_text(encoding="utf-8") == render(), (
        "schemas/integration.schema.json is stale against the models; run "
        "`python scripts/export_integration_schema.py` and commit the result"
    )
