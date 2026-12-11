import httpx
import pytest

from inference.contracts.models import (
    MAX_IDENTIFIER_CHARS,
    MAX_MESSAGE_CHARS,
    MAX_MESSAGES,
)
from inference.main import create_app
from inference.services.container import build_container
from tests.mocks.providers import MockProvider
from tests.support import make_client, make_settings


def _message(content: str = "hi") -> dict:
    return {"role": "user", "content": content}


def test_oversized_body_is_rejected_before_parsing():
    with make_client([MockProvider()], max_request_bytes=1024) as client:
        response = client.post(
            "/v1/inference", json={"messages": [_message("x" * 4000)]}
        )

    assert response.status_code == 413
    body = response.json()
    assert body["error"]["code"] == "request_too_large"
    assert body["error"]["details"]["max_bytes"] == 1024
    assert body["contract_version"]


def test_body_within_the_limit_is_accepted():
    with make_client([MockProvider()], max_request_bytes=1024) as client:
        response = client.post("/v1/inference", json={"messages": [_message()]})

    assert response.status_code == 200


async def _body_chunks():
    yield b'{"messages": [{"role": "user", "content": "'
    for _ in range(8):
        yield b"y" * 512


@pytest.mark.asyncio
async def test_small_chunked_body_is_accepted():
    provider = MockProvider()
    settings = make_settings()
    container = await build_container(settings, [provider])
    app = create_app(settings, [provider])
    app.state.container = container
    body = b'{"messages": [{"role": "user", "content": "hi"}]}'

    async def chunks():
        for index in range(0, len(body), 16):
            yield body[index : index + 16]

    try:
        async with httpx.AsyncClient(
            transport=httpx.ASGITransport(app=app), base_url="http://127.0.0.1"
        ) as client:
            response = await client.post(
                "/v1/inference",
                content=chunks(),
                headers={"content-type": "application/json"},
            )
        assert response.status_code == 200
        assert response.json()["output"]["text"] == "mock[mock-7b]: hi"
    finally:
        await container.aclose()


@pytest.mark.asyncio
async def test_chunked_body_is_rejected_without_a_content_length():
    app = create_app(make_settings(max_request_bytes=1024))
    async with httpx.AsyncClient(
        transport=httpx.ASGITransport(app=app), base_url="http://127.0.0.1"
    ) as client:
        response = await client.post(
            "/v1/inference",
            content=_body_chunks(),
            headers={"content-type": "application/json"},
        )

    assert response.status_code == 413
    assert response.json()["error"]["code"] == "request_too_large"


def test_too_many_messages_are_rejected():
    messages = [_message() for _ in range(MAX_MESSAGES + 1)]
    with make_client([MockProvider()]) as client:
        response = client.post("/v1/inference", json={"messages": messages})

    assert response.status_code == 422
    body = response.json()["error"]
    assert body["code"] == "invalid_request"
    assert any("messages" in str(error["loc"]) for error in body["details"]["errors"])


def test_oversized_message_content_is_rejected():
    with make_client([MockProvider()]) as client:
        response = client.post(
            "/v1/inference",
            json={"messages": [_message("x" * (MAX_MESSAGE_CHARS + 1))]},
        )

    assert response.status_code == 422
    body = response.json()["error"]
    assert body["code"] == "invalid_request"
    assert any(
        "content" in str(error["loc"]) for error in body["details"]["errors"]
    )


def test_request_id_and_trace_id_are_bounded():
    too_long = "r" * (MAX_IDENTIFIER_CHARS + 1)
    with make_client([MockProvider()]) as client:
        long_id = client.post(
            "/v1/inference",
            json={"messages": [_message()], "request_id": too_long},
        )
        bad_chars = client.post(
            "/v1/inference",
            json={"messages": [_message()], "request_id": "has space"},
        )
        long_trace = client.post(
            "/v1/inference",
            json={"messages": [_message()], "extensions": {"trace_id": too_long}},
        )

    assert long_id.status_code == 422
    assert bad_chars.status_code == 422
    assert long_trace.status_code == 422
