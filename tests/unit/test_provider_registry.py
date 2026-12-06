import pytest

from inference.contracts.exceptions import (
    ProviderAlreadyRegisteredError,
    ProviderNotFoundError,
)
from inference.providers.registry import ProviderRegistry
from tests.mocks.providers import MockProvider


def test_register_and_lookup():
    registry = ProviderRegistry()
    provider = MockProvider(provider_id="alpha")
    registry.register(provider)

    assert registry.get("alpha") is provider
    assert registry.ids() == ["alpha"]
    assert "alpha" in registry
    assert len(registry) == 1


def test_duplicate_registration_is_rejected():
    registry = ProviderRegistry()
    registry.register(MockProvider(provider_id="alpha"))
    with pytest.raises(ProviderAlreadyRegisteredError):
        registry.register(MockProvider(provider_id="alpha"))


def test_unknown_provider_raises_not_found():
    registry = ProviderRegistry()
    with pytest.raises(ProviderNotFoundError):
        registry.get("missing")
    assert registry.maybe_get("missing") is None


def test_registry_sorts_providers_deterministically():
    registry = ProviderRegistry()
    registry.register(MockProvider(provider_id="zeta"))
    registry.register(MockProvider(provider_id="alpha"))
    assert registry.ids() == ["alpha", "zeta"]


@pytest.mark.asyncio
async def test_lifecycle_calls_are_forwarded_and_failures_are_isolated():
    good = MockProvider(provider_id="good")
    broken = MockProvider(provider_id="broken")

    async def explode() -> None:
        raise RuntimeError("startup boom")

    broken.startup = explode  # type: ignore[method-assign]

    registry = ProviderRegistry()
    registry.register(good)
    registry.register(broken)

    await registry.startup_all()
    await registry.shutdown_all()

    assert good.startup_calls == 1
    assert good.shutdown_calls == 1
