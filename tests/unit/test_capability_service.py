import pytest

from inference.contracts import Capability
from inference.contracts.exceptions import CapabilityNotSupportedError
from inference.providers.registry import ProviderRegistry
from inference.services.capability_service import CapabilityService
from inference.services.model_registry import ModelRegistry
from tests.mocks.providers import MockProvider, make_model


def _service(*providers: MockProvider) -> CapabilityService:
    registry = ProviderRegistry()
    for provider in providers:
        registry.register(provider)
    return CapabilityService(registry, ModelRegistry(registry, cache_ttl_seconds=0))


@pytest.mark.asyncio
async def test_report_aggregates_provider_and_model_capabilities():
    provider = MockProvider(
        models=[
            make_model("plain", structured_output=False),
            make_model("json", structured_output=True, tool_calling=True),
        ]
    )
    report = await _service(provider).report()

    assert "structured_output" in report.capabilities
    assert "tool_calling" in report.capabilities
    assert report.providers[0].model_count == 2
    assert {entry.model_id for entry in report.models} == {"plain", "json"}


def test_ensure_raises_with_missing_capabilities():
    service = _service(MockProvider())
    model = make_model("plain", structured_output=False)

    with pytest.raises(CapabilityNotSupportedError) as excinfo:
        service.ensure(model, [Capability.TEXT_GENERATION, Capability.STRUCTURED_OUTPUT])

    assert excinfo.value.details["missing"] == ["structured_output"]
    assert excinfo.value.http_status == 400


def test_ensure_passes_when_all_capabilities_are_advertised():
    service = _service(MockProvider())
    model = make_model("plain", tool_calling=True)
    service.ensure(model, [Capability.TEXT_GENERATION, Capability.TOOL_CALLING])
