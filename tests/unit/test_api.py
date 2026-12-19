import json
import logging

import pytest

from inference.contracts import CONTRACT_VERSION
from inference.contracts.exceptions import ProviderExecutionError
from inference.integrations import (
    KNOWN_ADAPTERS,
    IntegrationLoadError,
    load_catalog,
    shipped_catalog,
)
from inference.workflow import WORKFLOW_STEP_CONTRACT_VERSION
from tests.mocks.providers import MockProvider, make_model
from tests.support import make_client


@pytest.fixture
def client():
    with make_client([MockProvider()]) as test_client:
        yield test_client


def _user_message(content: str = "hi") -> dict:
    return {"role": "user", "content": content}


class CrashOnDiscoveryProvider(MockProvider):
    async def discover_models(self):
        self.discovery_calls += 1
        raise RuntimeError("provider discovery failed")


def test_health_reports_healthy_service(client):
    response = client.get("/v1/health")
    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "healthy"
    assert body["service"] == "python-inference"
    assert body["contract_version"] == CONTRACT_VERSION
    assert (
        body["details"]["workflow_step_contract_version"]
        == WORKFLOW_STEP_CONTRACT_VERSION
    )
    assert body["providers"][0]["provider_id"] == "mock"
    assert body["providers"][0]["health"]["status"] == "healthy"


def test_health_reports_the_shipped_catalog_hash(client):
    expected = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)

    body = client.get("/v1/health").json()

    assert body["catalog_hash"] == expected.digest
    assert len(body["catalog_hash"]) == 64


def test_startup_fails_when_the_shipped_catalog_is_invalid(monkeypatch):
    def broken(*args, **kwargs):
        raise IntegrationLoadError(
            "integrations/inference/broken/integration.yaml", "id", "bad definition"
        )

    monkeypatch.setattr("inference.main.load_catalog", broken)

    # A bad shipped definition must stop the service, not surface per request.
    with pytest.raises(IntegrationLoadError):
        with make_client([MockProvider()]):
            pass


def test_health_returns_503_when_no_provider_is_available():
    with make_client([MockProvider(healthy=False)]) as client:
        response = client.get("/v1/health")
        assert response.status_code == 503
        assert response.json()["status"] == "unhealthy"
        # The hash is part of the health payload on the failure path too.
        assert len(response.json()["catalog_hash"]) == 64


def test_startup_survives_unexpected_model_discovery_error():
    provider = CrashOnDiscoveryProvider()
    with make_client([provider]) as client:
        assert client.get("/v1/health").status_code == 200
    assert provider.discovery_calls == 1


def test_startup_discovers_models_only_once():
    provider = MockProvider()
    with make_client([provider]) as client:
        assert client.get("/v1/health").status_code == 200
        assert provider.discovery_calls == 1
    assert provider.discovery_calls == 1


def test_routes_are_only_published_under_v1(client):
    assert client.get("/health").status_code == 404
    assert client.get("/models").status_code == 404
    assert client.get("/inference").status_code == 404


def test_unknown_route_is_a_normalized_404(client):
    response = client.get("/v1/nope")

    assert response.status_code == 404
    body = response.json()
    assert body["error"]["code"] == "not_found"
    assert body["error"]["message"] == "Not Found"
    assert body["contract_version"] == CONTRACT_VERSION


def test_method_not_allowed_is_a_normalized_405(client):
    response = client.post("/v1/health")

    assert response.status_code == 405
    body = response.json()
    assert body["error"]["code"] == "method_not_allowed"
    assert body["error"]["message"] == "Method Not Allowed"
    assert body["contract_version"] == CONTRACT_VERSION


def test_provider_endpoints(client):
    listing = client.get("/v1/providers")
    assert listing.status_code == 200
    provider = listing.json()["providers"][0]
    assert provider["provider_id"] == "mock"
    assert provider["version"] == "1.0.0-test"
    assert provider["capabilities"]["discovers_models"] is True

    detail = client.get("/v1/providers/mock")
    assert detail.status_code == 200
    assert detail.json()["transport"] == "in-process"


def test_unknown_provider_is_a_normalized_404(client):
    response = client.get("/v1/providers/nope")
    assert response.status_code == 404
    assert response.json()["error"]["code"] == "provider_not_found"


def test_model_endpoints_handle_nested_and_qualified_ids():
    provider = MockProvider(
        models=[make_model("mock-7b"), make_model("org/nested-model")]
    )
    with make_client([provider]) as client:
        listing = client.get("/v1/models").json()
        assert listing["count"] == 2

        nested = client.get("/v1/models/org/nested-model")
        assert nested.status_code == 200
        assert nested.json()["model_id"] == "org/nested-model"

        qualified = client.get("/v1/models/mock:mock-7b")
        assert qualified.status_code == 200
        assert qualified.json()["qualified_id"] == "mock:mock-7b"

        per_provider = client.get("/v1/providers/mock/models")
        assert per_provider.status_code == 200
        assert per_provider.json()["count"] == 2


def test_capabilities_endpoint_reports_models_and_providers(client):
    body = client.get("/v1/capabilities").json()
    assert "text_generation" in body["capabilities"]
    assert body["providers"][0]["provider_id"] == "mock"
    assert "text_generation" in body["models"][0]["capabilities"]["values"]


def test_inference_endpoint_returns_a_normalized_response(client):
    response = client.post("/v1/inference", json={"messages": [_user_message()]})
    assert response.status_code == 200
    body = response.json()
    assert body["provider_id"] == "mock"
    assert body["model_id"] == "mock-7b"
    assert body["output"]["text"] == "mock[mock-7b]: hi"
    assert body["finish_reason"] == "stop"
    assert body["usage"]["total_tokens"] > 0
    assert body["contract_version"] == CONTRACT_VERSION


def test_contradictory_requests_are_rejected_before_execution(client):
    both = client.post(
        "/v1/inference",
        json={"model": "mock-7b", "selection": {}, "messages": [_user_message()]},
    )
    assert both.status_code == 422
    assert both.json()["error"]["code"] == "invalid_request"

    required_without_tools = client.post(
        "/v1/inference",
        json={"messages": [_user_message()], "parameters": {"tool_choice": "required"}},
    )
    assert required_without_tools.status_code == 422
    assert required_without_tools.json()["error"]["code"] == "invalid_request"


def test_recognized_extensions_are_honoured(client):
    response = client.post(
        "/v1/inference",
        json={"messages": [_user_message()], "extensions": {"trace_id": "abc"}},
    )
    assert response.status_code == 200
    assert response.json()["metadata"]["trace_id"] == "abc"


def test_unrecognized_extensions_are_rejected(client):
    response = client.post(
        "/v1/inference",
        json={"messages": [_user_message()], "extensions": {"future_hint": 1}},
    )
    assert response.status_code == 422
    assert response.json()["error"]["code"] == "invalid_request"


def test_parameters_the_model_cannot_honour_are_rejected(client):
    for parameter in ("seed", "top_k"):
        response = client.post(
            "/v1/inference",
            json={"messages": [_user_message()], "parameters": {parameter: 1}},
        )
        assert response.status_code == 400
        body = response.json()["error"]
        assert body["code"] == "capability_not_supported"
        # The requirement is checked by the capability service, so it reports
        # the gap as a missing requirement rather than a parameter-level refusal.
        assert body["details"]["missing"] == [parameter]


def test_output_budget_above_the_model_is_rejected(client):
    response = client.post(
        "/v1/inference",
        json={"messages": [_user_message()], "parameters": {"max_tokens": 4096}},
    )
    assert response.status_code == 400
    body = response.json()["error"]
    assert body["code"] == "invalid_request"
    assert body["details"] == {"max_tokens": 4096, "max_output_tokens": 128}


def test_streaming_endpoint_emits_sse_events(client):
    response = client.post(
        "/v1/inference/stream", json={"messages": [_user_message("hello")]}
    )
    assert response.status_code == 200
    assert response.headers["content-type"].startswith("text/event-stream")

    event_names = [
        line.removeprefix("event: ")
        for line in response.text.splitlines()
        if line.startswith("event: ")
    ]
    assert event_names[0] == "metadata"
    assert event_names[-1] == "done"
    assert "delta" in event_names

    payloads = [
        json.loads(line.removeprefix("data: "))
        for line in response.text.splitlines()
        if line.startswith("data: ")
    ]
    text = "".join(
        payload["delta"] for payload in payloads if payload["type"] == "delta"
    )
    assert text == "mock[mock-7b]: hello"
    assert payloads[-1]["finish_reason"] == "stop"
    assert payloads[0]["contract_version"] == CONTRACT_VERSION


def test_validation_errors_do_not_echo_request_inputs(client):
    secret = "private prompt: do not echo this"
    response = client.post(
        "/v1/inference",
        json={
            "messages": [
                {"role": "user", "content": {"prompt": secret}}
            ]
        },
    )

    assert response.status_code == 422
    assert secret not in response.text

    errors = response.json()["error"]["details"]["errors"]
    assert errors
    for error in errors:
        assert set(error) == {"type", "loc", "msg"}
        assert "input" not in error
        assert "ctx" not in error


def test_invalid_requests_use_the_normalized_error_envelope(client):
    empty = client.post("/v1/inference", json={"messages": []})
    assert empty.status_code == 422
    assert empty.json()["error"]["code"] == "invalid_request"

    unknown_field = client.post(
        "/v1/inference", json={"messages": [_user_message()], "bogus": True}
    )
    assert unknown_field.status_code == 422

    bad_parameter = client.post(
        "/v1/inference",
        json={"messages": [_user_message()], "parameters": {"temperature": 9}},
    )
    assert bad_parameter.status_code == 422


def test_unknown_model_is_a_normalized_404(client):
    response = client.post(
        "/v1/inference", json={"model": "ghost", "messages": [_user_message()]}
    )
    assert response.status_code == 404
    assert response.json()["error"]["code"] == "model_not_found"


def test_unsupported_capability_is_a_normalized_400(client):
    response = client.post(
        "/v1/inference",
        json={
            "messages": [_user_message()],
            "parameters": {"response_format": {"type": "json_object"}},
        },
    )
    assert response.status_code == 400
    body = response.json()["error"]
    assert body["code"] == "capability_not_supported"
    assert body["details"]["missing"] == ["structured_output"]


def test_provider_failure_is_normalized_to_bad_gateway():
    with make_client([MockProvider(fail_with=RuntimeError("kaboom"))]) as client:
        response = client.post("/v1/inference", json={"messages": [_user_message()]})
        assert response.status_code == 502
        body = response.json()["error"]
        assert body["code"] == "provider_error"
        assert response.json()["contract_version"] == CONTRACT_VERSION
        # Diagnostics stay out of the public message.
        assert "kaboom" not in body["message"]


def test_upstream_path_stays_in_logs_not_the_public_error(caplog):
    caplog.set_level(logging.WARNING)
    path = "/srv/private/models/weights.bin"
    upstream = ProviderExecutionError(
        f"The provider failed to open {path}",
        provider_id="mock",
        model_id="mock-7b",
        details={"path": path, "error": "OSError"},
    )

    with make_client([MockProvider(fail_with=upstream)]) as client:
        response = client.post("/v1/inference", json={"messages": [_user_message()]})

    assert response.status_code == 502
    body = response.json()["error"]
    assert body["message"] == "The inference provider failed"
    assert path not in response.text
    assert body["details"] == {}
    assert any(path in record.getMessage() for record in caplog.records)


def test_metrics_endpoint_exposes_counters_after_inference(client):
    client.post("/v1/inference", json={"messages": [_user_message()]})
    response = client.get("/v1/metrics")
    assert response.status_code == 200
    assert "inference_requests_total" in response.text
    assert 'outcome="success"' in response.text


def test_metrics_can_be_disabled():
    with make_client([MockProvider()], expose_metrics=False) as client:
        assert client.get("/v1/metrics").status_code == 404


def test_stream_request_failures_are_http_errors_not_200_events(client):
    unknown = client.post(
        "/v1/inference/stream",
        json={"model": "ghost", "messages": [_user_message()]},
    )
    assert unknown.status_code == 404
    assert unknown.json()["error"]["code"] == "model_not_found"

    unsupported = client.post(
        "/v1/inference/stream",
        json={
            "messages": [_user_message()],
            "parameters": {"response_format": {"type": "json_object"}},
        },
    )
    assert unsupported.status_code == 400
    assert unsupported.json()["error"]["code"] == "capability_not_supported"


def test_correlation_id_is_shared_by_header_and_body(client):
    response = client.post(
        "/v1/inference",
        json={"messages": [_user_message()]},
        headers={"x-request-id": "trace-abc.123"},
    )
    assert response.status_code == 200
    assert response.headers["x-request-id"] == "trace-abc.123"
    assert response.json()["request_id"] == "trace-abc.123"


def test_client_supplied_body_id_wins_and_is_echoed(client):
    response = client.post(
        "/v1/inference",
        json={"messages": [_user_message()], "request_id": "client-owned-1"},
        headers={"x-request-id": "trace-abc.123"},
    )
    assert response.json()["request_id"] == "client-owned-1"
    assert response.headers["x-request-id"] == "client-owned-1"


def test_unsafe_incoming_correlation_id_is_replaced(client):
    response = client.get("/v1/health", headers={"x-request-id": "bad id; drop"})
    assert response.status_code == 200
    assert response.headers["x-request-id"].startswith("req_")


def test_streaming_uses_one_correlation_id(client):
    response = client.post(
        "/v1/inference/stream",
        json={"messages": [_user_message()]},
        headers={"x-request-id": "trace-stream-1"},
    )
    assert response.status_code == 200
    frames = [
        json.loads(line.removeprefix("data: "))
        for line in response.text.splitlines()
        if line.startswith("data: ")
    ]
    assert {frame["request_id"] for frame in frames} == {"trace-stream-1"}
    assert response.headers["x-request-id"] == "trace-stream-1"
