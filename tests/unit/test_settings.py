import pytest
from pydantic import ValidationError

from inference.configuration.settings import (
    AirLLMSettings,
    ColibriSettings,
    OpenAISettings,
    ServiceSettings,
)
from inference.contracts import Locality


def test_defaults_do_not_hardcode_endpoints_or_models():
    settings = ServiceSettings(_env_file=None)
    assert settings.airllm.models == []
    assert settings.colibri.base_url is None
    assert settings.openai.enabled is False
    assert settings.openai.base_url == "https://api.openai.com/v1"
    assert settings.openai.api_key is None
    assert settings.host == "127.0.0.1"
    assert settings.max_request_bytes == 1_048_576
    # Nothing optional is claimed for a Colibri model until an operator opts in.
    assert settings.colibri.tool_capable_models == []
    assert settings.colibri.stop_sequence_capable_models == []
    assert settings.colibri.structured_output_capable_models == []
    assert settings.colibri.message_name_capable_models == []


def test_auto_loading_models_is_opt_in(monkeypatch):
    monkeypatch.delenv("INFERENCE_AUTO_LOAD_MODELS", raising=False)
    settings = ServiceSettings(_env_file=None)
    # Loading an AirLLM model can download gigabytes; a request must never take
    # that decision on the operator's behalf.
    assert settings.auto_load_models is False


def test_environment_variables_are_read(monkeypatch):
    monkeypatch.setenv("INFERENCE_PORT", "9099")
    monkeypatch.setenv("INFERENCE_LOG_LEVEL", "debug")
    monkeypatch.setenv(
        "INFERENCE_AIRLLM_MODELS",
        '[{"model_id": "tiny", "reference": "org/tiny", "context_window": 2048}]',
    )
    monkeypatch.setenv("INFERENCE_COLIBRI_BASE_URL", "http://127.0.0.1:8000/v1")
    monkeypatch.setenv("INFERENCE_MAX_REQUEST_BYTES", "2048")
    monkeypatch.setenv(
        "INFERENCE_COLIBRI_STOP_SEQUENCE_CAPABLE_MODELS", '["inkling-*"]'
    )

    settings = ServiceSettings(_env_file=None)

    assert settings.port == 9099
    assert settings.log_level == "DEBUG"
    assert settings.airllm.models[0].reference == "org/tiny"
    assert settings.airllm.models[0].context_window == 2048
    # A trailing /v1 is tolerated because that is what OpenAI clients use.
    assert settings.colibri.base_url == "http://127.0.0.1:8000/v1"
    assert settings.max_request_bytes == 2048
    assert settings.colibri.stop_sequence_capable_models == ["inkling-*"]


def test_invalid_compression_is_rejected():
    with pytest.raises(ValidationError):
        AirLLMSettings(_env_file=None, compression="2bit")


def test_duplicate_airllm_model_ids_are_rejected():
    with pytest.raises(ValidationError):
        AirLLMSettings(
            _env_file=None,
            models=[
                {"model_id": "same", "reference": "org/a"},
                {"model_id": "same", "reference": "org/b"},
            ],
        )


def test_colibri_base_url_must_be_http():
    with pytest.raises(ValidationError):
        ColibriSettings(_env_file=None, base_url="colibri:8000")


def test_openai_reads_its_environment_and_key(monkeypatch):
    settings = OpenAISettings(_env_file=None, api_key="  sk-test  ")
    assert settings.api_key == "sk-test"
    assert settings.configured is True

    monkeypatch.setenv("INFERENCE_OPENAI_ENABLED", "true")
    monkeypatch.setenv("INFERENCE_OPENAI_API_KEY", "sk-env")
    monkeypatch.setenv("INFERENCE_OPENAI_BASE_URL", "https://gateway.test/v1/")
    monkeypatch.setenv("INFERENCE_OPENAI_LOCALITY", "local")
    service = ServiceSettings(_env_file=None)

    assert service.openai.enabled is True
    assert service.openai.api_key == "sk-env"
    assert service.openai.base_url == "https://gateway.test/v1"
    assert service.openai.locality is Locality.LOCAL


def test_openai_base_url_must_be_https_off_loopback():
    with pytest.raises(ValidationError):
        OpenAISettings(_env_file=None, base_url="http://api.openai.com/v1")
    with pytest.raises(ValidationError):
        OpenAISettings(_env_file=None, base_url="http://10.0.0.5:1234/v1")
    with pytest.raises(ValidationError):
        OpenAISettings(_env_file=None, base_url="https://")
    with pytest.raises(ValidationError):
        OpenAISettings(_env_file=None, base_url="https://user:key@api.openai.com/v1")


def test_openai_loopback_endpoints_accept_http_without_a_key():
    for url in (
        "http://127.0.0.1:1234/v1",
        "http://127.0.0.2:1234/v1",
        "http://localhost:1234/v1",
        "http://[::1]:1234/v1",
    ):
        settings = OpenAISettings(_env_file=None, base_url=url)
        assert settings.base_url == url
        assert settings.loopback is True
        assert settings.configured is True
        # Locality is explicit configuration, not inferred from the address.
        assert settings.locality is Locality.CLOUD

    remote = OpenAISettings(_env_file=None, base_url="https://api.openai.com/v1")
    assert remote.loopback is False
    assert remote.configured is False
    assert remote.locality is Locality.CLOUD

    local = OpenAISettings(
        _env_file=None, base_url="http://127.0.0.1:1234/v1", locality="local"
    )
    assert local.locality is Locality.LOCAL
