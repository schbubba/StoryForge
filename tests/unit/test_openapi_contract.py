"""Pin the checked-in OpenAPI document.

``openapi.json`` is a build artifact for the .NET client, not documentation prose,
so it is committed and compared here. When this fails, run
``python scripts/export_openapi.py`` and commit the result with the change.
"""

from __future__ import annotations

import json
from pathlib import Path

from inference.contracts.models import (
    MAX_IDENTIFIER_CHARS,
    MAX_MESSAGE_CHARS,
    MAX_MESSAGES,
)
from inference.contracts.version import CONTRACT_VERSION
from inference.main import create_app
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_app

ARTIFACT = Path(__file__).resolve().parents[2] / "openapi.json"
ERROR_REF = "#/components/schemas/ErrorResponse"


def _operation(schema: dict, path: str, method: str) -> dict:
    return schema["paths"][path][method]


def _response_ref(operation: dict, status: str) -> str | None:
    return operation["responses"][status]["content"]["application/json"]["schema"].get(
        "$ref"
    )


def _rendered() -> str:
    return json.dumps(create_app().openapi(), indent=2, sort_keys=True) + "\n"


def test_committed_openapi_document_matches_the_application():
    assert ARTIFACT.exists(), (
        "openapi.json is missing; run `python scripts/export_openapi.py`"
    )
    assert _rendered() == ARTIFACT.read_text(encoding="utf-8"), (
        "openapi.json is stale; run `python scripts/export_openapi.py` and commit it"
    )


def test_documented_schema_url_serves_the_normalised_document():
    app = make_app([])
    with TestClient(app) as client:
        response = client.get("/v1/openapi.json")
        default_paths = [client.get(path).status_code for path in ("/docs", "/redoc")]
        default_schema = client.get("/openapi.json").status_code

    assert response.status_code == 200, response.text
    assert response.json() == app.openapi()
    # The namespace is the whole documented surface: the FastAPI default paths
    # must not stay live beside it.
    assert default_schema == 404
    assert default_paths == [404, 404]


def test_wire_contract_is_namespaced_versioned_and_open():
    schema = create_app().openapi()
    assert all(path.startswith("/v1/") for path in schema["paths"])

    components = schema["components"]["schemas"]
    assert components["ServiceHealthResponse"]["properties"]["contract_version"]
    assert components["InferenceResponse"]["properties"]["contract_version"]
    assert components["ErrorResponse"]["properties"]["contract_version"]

    capabilities = components["ProviderCapabilities"]["properties"]["values"]
    assert capabilities["type"] == "array"
    assert capabilities["items"] == {"type": "string"}
    assert "extensions" in components["InferenceRequest"]["properties"]


def test_openapi_version_and_contract_version_are_pinned():
    schema = create_app().openapi()
    assert schema["openapi"] == "3.1.0"
    assert schema["info"]["version"] == CONTRACT_VERSION


def test_every_declared_error_uses_the_error_envelope():
    schema = create_app().openapi()
    for path, item in schema["paths"].items():
        for method, operation in item.items():
            if method not in {"get", "post", "put", "patch", "delete"}:
                continue
            assert "500" in operation["responses"], (path, method)
            for status, response in operation["responses"].items():
                if status.startswith("2"):
                    continue
                if path == "/v1/health" and status == "503":
                    # Health keeps its diagnostic body on 503; it is not an
                    # ErrorResponse.
                    assert response["content"]["application/json"]["schema"][
                        "$ref"
                    ] == "#/components/schemas/ServiceHealthResponse"
                    continue
                assert _response_ref(operation, status) == ERROR_REF, (
                    path,
                    method,
                    status,
                )


def test_metrics_success_response_is_text_plain_only():
    schema = create_app().openapi()
    response = _operation(schema, "/v1/metrics", "get")["responses"]["200"]

    assert set(response["content"]) == {"text/plain"}
    assert response["content"]["text/plain"]["schema"] == {"type": "string"}


def test_inference_operations_declare_their_error_statuses():
    schema = create_app().openapi()
    inference = _operation(schema, "/v1/inference", "post")
    for status in ("400", "404", "422", "429", "500", "502", "503", "504"):
        assert status in inference["responses"]
        assert _response_ref(inference, status) == ERROR_REF

    stream = _operation(schema, "/v1/inference/stream", "post")
    assert "text/event-stream" in stream["responses"]["200"]["content"]
    # Request failures happen before the stream starts, so the same statuses
    # are declared here as on the non-streaming endpoint.
    for status in ("400", "404", "422", "429", "500", "502", "503", "504"):
        assert _response_ref(stream, status) == ERROR_REF


def test_nullable_scalars_are_type_arrays():
    components = create_app().openapi()["components"]["schemas"]

    assert components["ChatMessage"]["properties"]["content"]["type"] == [
        "string",
        "null",
    ]
    assert components["InferenceResponse"]["properties"]["latency_ms"]["type"] == [
        "number",
        "null",
    ]
    assert components["InferenceOutput"]["properties"]["structured"]["type"] == [
        "object",
        "null",
    ]


def test_no_nullable_scalar_anyof_wrappers_remain():
    """Kiota turns anyOf nullable scalars into wrapper classes; only $ref may stay."""
    offenders = []

    def walk(node, path):
        if isinstance(node, dict):
            any_of = node.get("anyOf")
            if isinstance(any_of, list) and {"type": "null"} in any_of:
                remaining = [part for part in any_of if part != {"type": "null"}]
                if len(remaining) != 1 or "$ref" not in remaining[0]:
                    offenders.append(path)
            for key, value in node.items():
                walk(value, f"{path}/{key}")
        elif isinstance(node, list):
            for index, value in enumerate(node):
                walk(value, f"{path}/{index}")

    walk(create_app().openapi(), "")
    assert offenders == []


def test_stream_event_schema_is_published_for_the_client():
    schema = create_app().openapi()
    components = schema["components"]["schemas"]

    assert "StreamEvent" in components
    assert "delta" in components["StreamEvent"]["properties"]
    stream = _operation(schema, "/v1/inference/stream", "post")
    assert stream["responses"]["200"]["content"]["text/event-stream"]["schema"] == {
        "$ref": "#/components/schemas/StreamEvent"
    }


def test_request_limits_are_published_in_the_contract():
    schema = create_app().openapi()
    components = schema["components"]["schemas"]

    messages = components["InferenceRequest"]["properties"]["messages"]
    assert messages["maxItems"] == MAX_MESSAGES
    content = components["ChatMessage"]["properties"]["content"]
    assert content["maxLength"] == MAX_MESSAGE_CHARS
    request_id = components["InferenceRequest"]["properties"]["request_id"]
    assert request_id["maxLength"] == MAX_IDENTIFIER_CHARS

    for path in ("/v1/inference", "/v1/inference/stream"):
        operation = _operation(schema, path, "post")
        assert _response_ref(operation, "413") == ERROR_REF
