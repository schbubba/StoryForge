import pytest
from pydantic import ValidationError

from inference.contracts import (
    Capability,
    CapabilityNotSupportedError,
    CapabilitySet,
    ChatMessage,
    FinishReason,
    GenerationParameters,
    InferenceRequest,
    MessageRole,
    Modality,
    ModelCapabilities,
    ModelInfo,
    ModelNotFoundError,
    ResponseFormat,
    ResponseFormatType,
    ToolChoice,
    ToolDefinition,
    Usage,
)


def test_capability_set_defaults_claim_nothing():
    caps = CapabilitySet()
    assert caps.values == []
    assert caps.supported() == []
    assert caps.supports(Capability.TEXT_GENERATION) is False


def test_capability_set_keeps_unknown_identifiers():
    caps = CapabilitySet(values=["quantum_entanglement", "streaming"])

    assert caps.supports("quantum_entanglement")
    assert caps.unknown() == ["quantum_entanglement"]
    assert caps.supported() == [Capability.STREAMING]


def test_capability_of_and_missing_preserves_order_without_duplicates():
    caps = CapabilitySet.of(Capability.TEXT_GENERATION, Capability.STREAMING)
    assert caps.values == ["streaming", "text_generation"]
    assert caps.supports_all([Capability.TEXT_GENERATION, Capability.STREAMING])
    assert caps.missing(
        [Capability.TEXT_GENERATION, Capability.TOOL_CALLING, Capability.TOOL_CALLING]
    ) == ["tool_calling"]


def test_model_capabilities_default_to_text_only():
    caps = ModelCapabilities.of(Capability.TEXT_GENERATION)
    assert caps.input_modalities == {Modality.TEXT}
    assert caps.output_modalities == {Modality.TEXT}
    assert caps.values == ["text_generation"]
    assert caps.supported() == [Capability.TEXT_GENERATION]


def test_contract_version_is_published():
    from inference.contracts import CONTRACT_VERSION

    assert CONTRACT_VERSION == "1.0.0"


def test_workflow_step_contract_version_is_published():
    from inference.workflow import WORKFLOW_STEP_CONTRACT_VERSION

    assert WORKFLOW_STEP_CONTRACT_VERSION == "1.1.0"


def test_model_info_qualified_id():
    model = ModelInfo(model_id="org/model", provider_id="openai")
    assert model.qualified_id == "openai:org/model"


def test_generation_parameters_reject_invalid_values():
    with pytest.raises(ValidationError):
        GenerationParameters(temperature=3.0)
    with pytest.raises(ValidationError):
        GenerationParameters(top_p=0.0)
    with pytest.raises(ValidationError):
        GenerationParameters(response_format=ResponseFormat(type=ResponseFormatType.JSON_SCHEMA))
    with pytest.raises(ValidationError):
        GenerationParameters(stop=["END", "END"])
    with pytest.raises(ValidationError):
        GenerationParameters(
            tools=[ToolDefinition(name="lookup")], tool_choice=ToolChoice.NONE
        )
    with pytest.raises(ValidationError):
        GenerationParameters(tool_choice=ToolChoice.REQUIRED)


def test_chat_message_shape_is_validated():
    with pytest.raises(ValidationError):
        ChatMessage(role=MessageRole.USER, content="   ")
    with pytest.raises(ValidationError):
        ChatMessage(role=MessageRole.TOOL, content="result")
    assert ChatMessage(role=MessageRole.ASSISTANT).content is None


def test_usage_total_is_derived():
    usage = Usage(prompt_tokens=3, completion_tokens=4)
    assert usage.total_tokens == 7


def test_inference_request_requires_messages_and_rejects_unknown_fields():
    with pytest.raises(ValidationError):
        InferenceRequest(messages=[])
    with pytest.raises(ValidationError):
        InferenceRequest(
            messages=[{"role": "user", "content": "hi"}], unexpected="field"
        )


def test_inference_request_rejects_model_and_selection_together():
    with pytest.raises(ValidationError):
        InferenceRequest(
            model="mock-7b",
            selection={},
            messages=[{"role": "user", "content": "hi"}],
        )


def test_request_extensions_are_explicitly_recognized():
    request = InferenceRequest(
        messages=[{"role": "user", "content": "hi"}],
        extensions={"trace_id": "abc"},
    )
    assert request.extensions.trace_id == "abc"
    empty = InferenceRequest(messages=[{"role": "user", "content": "hi"}])
    assert empty.extensions.trace_id is None

    with pytest.raises(ValidationError):
        InferenceRequest(
            messages=[{"role": "user", "content": "hi"}],
            extensions={"future_hint": 1},
        )


def test_inference_request_rejects_conflicting_provider_qualifier():
    with pytest.raises(ValidationError):
        InferenceRequest(
            model="lmstudio:gpt",
            provider="openai",
            messages=[{"role": "user", "content": "hi"}],
        )


def test_finish_reason_values_are_stable():
    assert FinishReason.STOP.value == "stop"
    assert FinishReason.LENGTH.value == "length"


def test_errors_carry_normalized_details():
    exc = ModelNotFoundError(
        "missing", provider_id="mock", model_id="m", details={"searched": ["mock"]}
    )
    detail = exc.to_error_detail()
    assert (exc.http_status, detail.code) == (404, "model_not_found")
    assert detail.provider_id == "mock"
    assert detail.details == {"searched": ["mock"]}
    assert CapabilityNotSupportedError("nope").http_status == 400
