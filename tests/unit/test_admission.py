import asyncio
import json

import httpx
import pytest

from inference.contracts import ChatMessage, InferenceRequest, MessageRole
from inference.contracts.capabilities import ProviderCapabilities
from inference.contracts.exceptions import AdmissionRejectedError
from inference.main import create_app
from inference.services.admission import AdmissionController
from inference.services.container import build_container
from tests.mocks.media import BlockingImageEngine
from tests.mocks.providers import MockProvider
from tests.support import make_settings


class BlockingProvider(MockProvider):
    """Holds its admission slot until the test releases it."""

    def __init__(self) -> None:
        super().__init__()
        self.entered = asyncio.Event()
        self.released = asyncio.Event()

    async def infer(self, request, model):
        self.entered.set()
        await self.released.wait()
        return await super().infer(request, model)


class WiderEngineProvider(MockProvider):
    """Advertises two concurrent generations."""

    def capabilities(self) -> ProviderCapabilities:
        return super().capabilities().model_copy(update={"max_concurrency": 2})


def _message(content: str = "hi") -> dict:
    return {"role": "user", "content": content}


def _media_payload(engine: str) -> dict:
    return {
        "modality": "image",
        "prompt": "Mara waits at the switchboard.",
        "inputs": [
            {
                "artifact_id": "episode-1:scene-1",
                "version": 1,
                "artifact_type": "scene",
                "content_hash": "a" * 64,
            }
        ],
        "engine": engine,
        "width": 640,
        "height": 360,
    }


@pytest.mark.asyncio
async def test_full_queue_is_rejected_immediately_then_drains():
    controller = AdmissionController(
        queue_depth=1, wait_seconds=5.0, retry_after_seconds=3.0
    )
    provider = MockProvider()
    first = await controller.acquire(provider)

    waiter = asyncio.create_task(controller.acquire(provider))
    await asyncio.sleep(0.01)  # let the waiter take the only queue slot

    with pytest.raises(AdmissionRejectedError) as excinfo:
        await controller.acquire(provider)
    assert excinfo.value.details["reason"] == "queue_full"
    assert excinfo.value.retry_after_seconds == 3.0
    assert excinfo.value.http_status == 429
    assert excinfo.value.retryable is True

    first.release()
    second = await asyncio.wait_for(waiter, timeout=1.0)
    second.release()


@pytest.mark.asyncio
async def test_waiter_gives_up_with_a_retry_hint():
    controller = AdmissionController(
        queue_depth=1, wait_seconds=0.05, retry_after_seconds=2.0
    )
    provider = MockProvider()
    lease = await controller.acquire(provider)
    try:
        with pytest.raises(AdmissionRejectedError) as excinfo:
            await controller.acquire(provider)
    finally:
        lease.release()

    assert excinfo.value.details["reason"] == "wait_timeout"
    assert excinfo.value.retry_after_seconds == 2.0


@pytest.mark.asyncio
async def test_capacity_comes_from_the_advertised_max_concurrency():
    controller = AdmissionController(
        queue_depth=0, wait_seconds=1.0, retry_after_seconds=1.0
    )
    provider = WiderEngineProvider()

    first = await controller.acquire(provider)
    second = await controller.acquire(provider)
    with pytest.raises(AdmissionRejectedError) as excinfo:
        await controller.acquire(provider)
    assert "max_concurrency=2" in excinfo.value.message

    first.release()
    second.release()


@pytest.mark.asyncio
async def test_busy_engine_returns_429_with_retry_after_for_both_endpoints():
    provider = BlockingProvider()
    settings = make_settings(
        admission_queue_depth=0,
        admission_wait_seconds=1.0,
        admission_retry_after_seconds=7.0,
    )
    container = await build_container(settings, [provider])
    app = create_app(settings, [provider])
    app.state.container = container
    payload = {"messages": [_message()]}

    try:
        transport = httpx.ASGITransport(app=app)
        async with httpx.AsyncClient(
            transport=transport, base_url="http://127.0.0.1"
        ) as client:
            first = asyncio.create_task(client.post("/v1/inference", json=payload))
            await asyncio.wait_for(provider.entered.wait(), timeout=2.0)

            busy = await client.post("/v1/inference", json=payload)
            assert busy.status_code == 429
            assert busy.headers["retry-after"] == "7"
            assert busy.json()["error"]["code"] == "admission_rejected"
            assert busy.json()["error"]["details"]["reason"] == "queue_full"

            # A stream is rejected before its 200: no SSE body is started.
            streamed = await client.post("/v1/inference/stream", json=payload)
            assert streamed.status_code == 429
            assert streamed.headers["retry-after"] == "7"
            assert streamed.headers["content-type"].startswith("application/json")

            provider.released.set()
            admitted = await asyncio.wait_for(first, timeout=2.0)
            assert admitted.status_code == 200
            assert admitted.json()["output"]["text"] == "mock[mock-7b]: hi"
    finally:
        await container.aclose()


@pytest.mark.asyncio
async def test_media_generation_uses_the_engine_advertised_capacity():
    controller = AdmissionController(
        queue_depth=0, wait_seconds=1.0, retry_after_seconds=1.0
    )

    first = await controller.admit_media_engine("dual-image", 2)
    second = await controller.admit_media_engine("dual-image", 2)
    with pytest.raises(AdmissionRejectedError) as excinfo:
        await controller.admit_media_engine("dual-image", 2)
    assert "media engine 'dual-image'" in excinfo.value.message
    assert "max_concurrency=2" in excinfo.value.message
    assert excinfo.value.details["engine_id"] == "dual-image"
    assert excinfo.value.details["reason"] == "queue_full"

    first.release()
    second.release()


@pytest.mark.asyncio
async def test_a_queued_media_request_is_admitted_after_a_release():
    controller = AdmissionController(
        queue_depth=1, wait_seconds=5.0, retry_after_seconds=1.0
    )
    first = await controller.admit_media_engine("blocking-image", 1)

    waiter = asyncio.create_task(controller.admit_media_engine("blocking-image", 1))
    await asyncio.sleep(0.01)  # let the waiter take the only queue slot

    first.release()
    second = await asyncio.wait_for(waiter, timeout=1.0)
    second.release()


@pytest.mark.asyncio
async def test_a_media_waiter_gives_up_with_the_engine_named():
    controller = AdmissionController(
        queue_depth=1, wait_seconds=0.05, retry_after_seconds=2.0
    )
    lease = await controller.admit_media_engine("blocking-image", 1)
    try:
        with pytest.raises(AdmissionRejectedError) as excinfo:
            await controller.admit_media_engine("blocking-image", 1)
    finally:
        lease.release()

    assert excinfo.value.details["reason"] == "wait_timeout"
    assert excinfo.value.details["engine_id"] == "blocking-image"
    assert excinfo.value.retry_after_seconds == 2.0


@pytest.mark.asyncio
async def test_a_busy_media_engine_returns_429_with_retry_after():
    engine = BlockingImageEngine()
    settings = make_settings(
        admission_queue_depth=0,
        admission_wait_seconds=1.0,
        admission_retry_after_seconds=7.0,
    )
    container = await build_container(settings, [], media_engines=[engine])
    app = create_app(settings, [], media_engines=[engine])
    app.state.container = container
    payload = _media_payload("blocking-image")

    try:
        transport = httpx.ASGITransport(app=app)
        async with httpx.AsyncClient(
            transport=transport, base_url="http://127.0.0.1"
        ) as client:
            first = asyncio.create_task(
                client.post("/v1/media/generate", json=payload)
            )
            await asyncio.wait_for(engine.entered.wait(), timeout=2.0)

            busy = await client.post("/v1/media/generate", json=payload)
            assert busy.status_code == 429
            assert busy.headers["retry-after"] == "7"
            error = busy.json()["error"]
            assert error["code"] == "admission_rejected"
            assert error["details"]["reason"] == "queue_full"
            assert error["details"]["engine_id"] == "blocking-image"

            engine.released.set()
            admitted = await asyncio.wait_for(first, timeout=2.0)
            assert admitted.status_code == 200
            assert admitted.json()["provenance"]["engine_id"] == "blocking-image"
    finally:
        await container.aclose()


@pytest.mark.asyncio
async def test_a_completed_stream_releases_its_slot():
    container = await build_container(
        make_settings(admission_queue_depth=0), [MockProvider()]
    )
    request = InferenceRequest(
        model="mock-7b",
        messages=[ChatMessage(role=MessageRole.USER, content="hi")],
    )
    try:
        # With a zero-depth queue a leaked slot would make the second call 429.
        for _ in range(2):
            events = [event async for event in container.inference.stream(request)]
            assert events[-1].type.value == "done"
    finally:
        await container.aclose()


@pytest.mark.parametrize("finalizer", [False, True], ids=["same-task", "finalizer-task"])
@pytest.mark.asyncio
async def test_a_stream_closed_before_its_first_delta_releases_its_slot(finalizer):
    container = await build_container(
        make_settings(admission_queue_depth=0), [MockProvider()]
    )
    request = InferenceRequest(
        model="mock-7b",
        messages=[ChatMessage(role=MessageRole.USER, content="hi")],
    )
    try:
        stream = container.inference.stream(request)
        metadata = await stream.__anext__()
        assert metadata.type.value == "metadata"
        # An SSE client that disconnects after metadata, before the first delta.
        # The framework closes the generator from its own task, i.e. a copied
        # context, which is what the `finalizer` case exercises.
        if finalizer:
            await asyncio.create_task(stream.aclose())
        else:
            await stream.aclose()

        # With a zero-depth queue a leaked slot would make this 429.
        events = [event async for event in container.inference.stream(request)]
        assert events[-1].type.value == "done"
    finally:
        await container.aclose()


def _sse_scope(body: bytes) -> dict:
    return {
        "type": "http",
        "asgi": {"version": "3.0", "spec_version": "2.4"},
        "http_version": "1.1",
        "method": "POST",
        "scheme": "http",
        "path": "/v1/inference/stream",
        "raw_path": b"/v1/inference/stream",
        "query_string": b"",
        "root_path": "",
        "headers": [
            (b"content-type", b"application/json"),
            (b"host", b"localhost"),
            (b"content-length", str(len(body)).encode()),
        ],
        "client": ("127.0.0.1", 1234),
        "server": ("127.0.0.1", 80),
    }


@pytest.mark.asyncio
async def test_a_client_that_disconnects_after_metadata_frees_the_slot_at_once():
    """The real SSE route: Starlette never closes the body iterator itself.

    With ASGI spec 2.4 a disconnect surfaces as an OSError from ``send`` while
    the stream is suspended, so the slot must be freed as the response unwinds,
    not by a later garbage collection.
    """
    provider = MockProvider()
    settings = make_settings(admission_queue_depth=0)
    container = await build_container(settings, [provider])
    app = create_app(settings, [provider])
    app.state.container = container
    body = json.dumps({"messages": [_message()]}).encode()

    async def receive():
        return {"type": "http.request", "body": body, "more_body": False}

    async def send(message):
        if message["type"] == "http.response.body":
            # The client vanished on the metadata frame, before any delta.
            raise OSError("client disconnected")

    request = InferenceRequest(
        model="mock-7b",
        messages=[ChatMessage(role=MessageRole.USER, content="hi")],
    )
    try:
        with pytest.raises(OSError):
            await app(_sse_scope(body), receive, send)

        # Deliberately no gc.collect(): unwinding the response frees the slot.
        events = [event async for event in container.inference.stream(request)]
        assert events[-1].type.value == "done"
    finally:
        await container.aclose()
