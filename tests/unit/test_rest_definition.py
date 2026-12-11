"""Schema version 2: the closed blocks a ``rest`` media definition declares."""

from __future__ import annotations

import copy

import pytest
import yaml

from inference.integrations import AdapterSpec, load_text
from inference.integrations.loader import IntegrationLoadError

ADAPTERS = {
    "rest": AdapterSpec(kind="media", protocols=frozenset({"rest"})),
    "built-in-media": AdapterSpec(kind="media", protocols=frozenset({"none"})),
    "openai-compatible": AdapterSpec(kind="inference", protocols=frozenset({"sse"})),
}

SOURCE = "integrations/media/probe/integration.yaml"

BASE = {
    "schemaVersion": 2,
    "kind": "media",
    "id": "probe",
    "name": "Probe",
    "description": "A probe.",
    "version": "1.0",
    "adapter": "rest",
    "protocol": "rest",
    "endpoint": {"default": "https://api.example.test/v1"},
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
        "model": "probe-1",
        "licence": "CC0-1.0",
        "execution": "hosted",
        "capabilities": ["image", "hosted", "network"],
    },
}


def _load(document: dict | None = None):
    return load_text(
        yaml.safe_dump(document if document is not None else BASE),
        source=SOURCE,
        adapters=ADAPTERS,
    )


def _rejects(document: dict, *fragments: str) -> None:
    with pytest.raises(IntegrationLoadError) as caught:
        _load(document)
    message = str(caught.value)
    for fragment in fragments:
        assert fragment in message, message


def test_a_rest_definition_loads() -> None:
    loaded = _load()

    assert loaded.definition.adapter == "rest"
    assert loaded.definition.capabilities[0].request == "openai-image"
    assert loaded.definition.capabilities[0].response is not None
    assert loaded.definition.capabilities[0].response.result == "data[*].b64_json"


def test_a_rest_definition_declares_one_capability() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"].append({"id": "list"})

    _rejects(document, "capabilities", "one capability", "'generate'")


def test_a_rest_capability_needs_a_request_builder() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0].pop("request")

    _rejects(document, "capabilities[0].request", "needs a request builder")


def test_a_rest_capability_needs_a_response_block() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0].pop("response")

    _rejects(document, "capabilities[0].response", "needs a response block")


def test_a_rest_capability_needs_a_method_and_a_path() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0].pop("method")

    _rejects(document, "capabilities[0].method", "must appear together")


def test_a_rest_definition_needs_the_media_block() -> None:
    document = copy.deepcopy(BASE)
    document.pop("media")

    _rejects(document, "media", "must declare the media block")


def test_another_adapter_cannot_name_a_request_builder() -> None:
    document = copy.deepcopy(BASE)
    document["kind"] = "inference"
    document["adapter"] = "openai-compatible"
    document["protocol"] = "sse"
    document.pop("media")

    _rejects(
        document,
        "capabilities[0].request",
        "does not read a request builder",
    )


def test_an_unknown_request_builder_is_rejected() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["request"] = "chat"

    _rejects(document, "capabilities[0].request", "must be one of")


def test_an_unknown_result_kind_is_rejected() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"]["kind"] = "text"

    _rejects(document, "capabilities[0].response.kind", "must be one of")


# -- the result path --------------------------------------------------------


def test_a_result_path_with_an_empty_key_is_rejected() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"]["result"] = "data..b64_json"

    _rejects(document, "capabilities[0].response.result", "no empty key")


def test_a_result_path_holds_one_wildcard() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"]["result"] = "data[*].items[*]"

    _rejects(document, "capabilities[0].response.result", "at most one [*]")


def test_no_index_may_follow_a_wildcard() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"]["result"] = "data[*].items[0]"

    _rejects(document, "capabilities[0].response.result", "no index may follow [*]")


def test_a_result_path_rejects_other_grammar() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"]["result"] = "data[0:2]"

    _rejects(document, "capabilities[0].response.result", "not a key")


def test_bytes_encoding_reads_the_whole_body() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"] = {
        "kind": "bytes",
        "encoding": "bytes",
        "media_type": "image/png",
    }

    assert _load(document).definition.capabilities[0].response.encoding == "bytes"


def test_bytes_encoding_refuses_a_result_path() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"] = {
        "kind": "bytes",
        "result": "data",
        "encoding": "bytes",
        "media_type": "image/png",
    }

    _rejects(document, "capabilities[0].response.result", "remove 'result'")


def test_a_base64_result_needs_a_path() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"].pop("result")

    _rejects(document, "capabilities[0].response.result", "needs a result path")


def test_an_unsupported_media_type_is_rejected() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"]["media_type"] = "application/octet-stream"

    _rejects(
        document,
        "capabilities[0].response.media_type",
        "unsupported media type",
    )


def test_a_result_kind_must_fit_the_modality() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"]["kind"] = "video"

    _rejects(
        document,
        "capabilities[0].response.kind",
        "do not fit modality 'image'",
    )


def test_bytes_kind_fits_any_modality() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"] = {
        "kind": "bytes",
        "encoding": "bytes",
        "media_type": "image/png",
    }

    assert _load(document).definition.capabilities[0].response.kind == "bytes"


def test_bytes_must_fit_the_modality() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"] = {
        "kind": "bytes",
        "encoding": "bytes",
        "media_type": "audio/mpeg",
    }

    _rejects(
        document,
        "capabilities[0].response.media_type",
        "needs a 'image/...' media type",
    )


def test_a_request_builder_must_fit_the_modality() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["request"] = "openai-speech"

    _rejects(
        document,
        "capabilities[0].request",
        "'openai-speech' builds a speech body",
    )


def test_a_speech_definition_needs_the_speech_builder() -> None:
    document = copy.deepcopy(BASE)
    document["media"]["modality"] = "speech"
    document["capabilities"][0]["request"] = "prompt-json"
    document["capabilities"][0]["response"] = {
        "kind": "audio",
        "result": "data",
        "encoding": "base64",
        "media_type": "audio/mpeg",
    }

    _rejects(
        document,
        "capabilities[0].request",
        "needs the 'openai-speech' builder",
    )


def test_a_local_endpoint_cannot_return_a_url() -> None:
    document = copy.deepcopy(BASE)
    document["endpoint"]["local"] = True
    document["capabilities"][0]["response"] = {
        "kind": "image",
        "result": "data[*].url",
        "encoding": "url",
        "media_type": "image/png",
    }

    _rejects(
        document,
        "capabilities[0].response.encoding",
        "cannot fetch a result URL",
    )


def test_a_speech_builder_needs_the_speech_modality() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["response"] = {
        "kind": "audio",
        "result": "data",
        "encoding": "base64",
        "media_type": "audio/mpeg",
    }
    document["media"]["modality"] = "speech"
    document["capabilities"][0]["request"] = "openai-image"

    _rejects(
        document,
        "capabilities[0].request",
        "'openai-image' builds an image body",
    )


# -- auth ------------------------------------------------------------------


def test_api_key_header_needs_a_header_name() -> None:
    document = copy.deepcopy(BASE)
    document["auth"]["schemes"] = ["api-key-header"]

    _rejects(document, "auth.header", "needs the header name")


def test_a_header_without_the_api_key_header_scheme_is_rejected() -> None:
    document = copy.deepcopy(BASE)
    document["auth"]["header"] = "x-key"

    _rejects(document, "auth.header", "applies to the 'api-key-header' scheme")


def test_oauth2_is_refused() -> None:
    document = copy.deepcopy(BASE)
    document["auth"]["schemes"] = ["oauth2"]

    _rejects(document, "auth.schemes", "no OAuth handshake")


def test_a_keyed_rest_definition_needs_an_api_key_field() -> None:
    document = copy.deepcopy(BASE)
    document["auth"]["fields"] = []

    _rejects(document, "auth.fields", "needs an 'api_key' field")


def test_a_reserved_header_is_rejected() -> None:
    document = copy.deepcopy(BASE)
    document["auth"]["schemes"] = ["api-key-header"]
    document["auth"]["header"] = "Host"

    _rejects(document, "auth.header", "is a transport header")


# -- settings and required values -------------------------------------------


def test_a_rest_endpoint_is_not_configurable() -> None:
    document = copy.deepcopy(BASE)
    document["endpoint"]["configurable"] = True

    _rejects(document, "endpoint.configurable", "no runtime endpoint override")


def test_config_may_not_name_the_model() -> None:
    document = copy.deepcopy(BASE)
    document["config"].append({"name": "model", "default": "other"})

    _rejects(document, "config", "takes its model from the media block")


def test_a_timeout_must_be_positive() -> None:
    document = copy.deepcopy(BASE)
    document["config"].append({"name": "request_timeout_seconds", "default": 0})

    _rejects(document, "request_timeout_seconds", "positive number")


def test_verify_tls_must_be_a_boolean() -> None:
    document = copy.deepcopy(BASE)
    document["config"].append({"name": "verify_tls", "default": "yes"})

    _rejects(document, "verify_tls", "must be true or false")


def test_a_path_placeholder_needs_a_default() -> None:
    document = copy.deepcopy(BASE)
    document["config"].append({"name": "account_id"})
    document["capabilities"][0]["path"] = "accounts/{account_id}/images"

    _rejects(document, "capabilities[0].path", "has no value")


def test_a_required_value_needs_a_source() -> None:
    document = copy.deepcopy(BASE)
    document["config"].append({"name": "account_id", "required": True})

    _rejects(document, "config[1].required", "no default supplies it")


def test_a_required_value_with_a_default_loads() -> None:
    document = copy.deepcopy(BASE)
    document["config"].append(
        {"name": "account_id", "required": True, "default": "acct"}
    )

    assert _load(document).definition.config[1].name == "account_id"


# -- path placeholders ------------------------------------------------------


def test_a_path_may_name_the_model() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["path"] = "models/{model}/images"

    loaded = _load(document)

    assert loaded.definition.capabilities[0].path == "models/{model}/images"


def test_a_config_value_fills_a_path_placeholder() -> None:
    document = copy.deepcopy(BASE)
    document["config"].append({"name": "account_id", "default": "acct"})
    document["capabilities"][0]["path"] = "accounts/{account_id}/images"

    loaded = _load(document)

    assert loaded.definition.capabilities[0].path == "accounts/{account_id}/images"


def test_a_path_placeholder_must_be_declared() -> None:
    document = copy.deepcopy(BASE)
    document["capabilities"][0]["path"] = "models/{region}/images"

    _rejects(document, "capabilities[0].path", "undeclared field 'region'")
