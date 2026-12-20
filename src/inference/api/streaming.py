"""Streaming inference response helpers for API routes."""

from __future__ import annotations

from collections.abc import AsyncIterator

from fastapi import Request
from fastapi.responses import StreamingResponse
from starlette.types import Receive, Scope, Send

from ..contracts.diagnostics import ErrorOccurrence
from ..contracts.exceptions import InferenceError
from ..contracts.requests import InferenceRequest
from ..contracts.responses import ErrorDetail, StreamEvent, StreamEventType
from ..monitoring.diagnostics import build_error_occurrence, occurrence_log_extra
from ..monitoring.logging import bind_log_context, clear_log_context, get_logger
from ..services.container import ServiceContainer
from ..services.inference_service import StreamPreparation

logger = get_logger("inference.api.routes")


def encode_event(event: StreamEvent) -> str:
    return f"event: {event.type.value}\ndata: {event.model_dump_json()}\n\n"


class ReleasingStreamingResponse(StreamingResponse):
    """An SSE response that frees its admission slot when it unwinds.

    Starlette never closes ``body_iterator`` itself, so a client that
    disconnects at a send boundary would otherwise leave the slot to the loop's
    async-generator finalizer, which can be arbitrarily late.
    """

    def __init__(
        self, content: AsyncIterator[str], *, preparation: StreamPreparation
    ) -> None:
        super().__init__(
            content,
            media_type="text/event-stream",
            headers={
                "Cache-Control": "no-cache",
                "Connection": "keep-alive",
                "X-Accel-Buffering": "no",
            },
        )
        self._content: AsyncIterator[str] = content
        self._preparation: StreamPreparation = preparation

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        try:
            await super().__call__(scope, receive, send)
        finally:
            # Close the stream first so the provider stops, but release the slot
            # even when that close is itself cancelled.
            try:
                await self._content.aclose()
            finally:
                self._preparation.release()


def stream_error_frame(request_id: str, error: ErrorDetail) -> str:
    """Encode one terminal SSE error frame for a failed stream."""
    return encode_event(
        StreamEvent(type=StreamEventType.ERROR, request_id=request_id, error=error)
    )


def record_stream_occurrence(
    container: ServiceContainer, occurrence: ErrorOccurrence
) -> None:
    """Store a direct-runtime occurrence when the diagnostic store exists."""
    store = getattr(container, "diagnostic_occurrences", None)
    recorder = getattr(store, "record", None)
    if callable(recorder):
        recorder(occurrence)


async def stream_event_source(
    container: ServiceContainer,
    payload: InferenceRequest,
    preparation: StreamPreparation,
    http_request: Request,
) -> AsyncIterator[str]:
    """Yield SSE frames for a prepared stream and emit terminal error frames."""
    trace_id = getattr(http_request.state, "trace_id", None) or payload.request_id
    token = bind_log_context(trace_id=trace_id, request_id=payload.request_id)
    try:
        async for event in container.inference.stream(payload, preparation):
            yield encode_event(event)
    except InferenceError as exc:
        occurrence = build_error_occurrence(
            exc,
            operation="inference.stream",
            source_boundary="inference.service",
            trace_id=trace_id,
            request_id=payload.request_id,
            integration_id=exc.provider_id,
        )
        logger.error(
            "Streaming request failed: %s",
            exc.message,
            extra={
                "error": exc.code,
                "error_message": exc.message,
                "provider_id": exc.provider_id,
                "model_id": exc.model_id,
                "error_details": exc.details,
                **occurrence_log_extra(occurrence),
            },
        )
        record_stream_occurrence(container, occurrence)
        yield stream_error_frame(payload.request_id, exc.to_error_detail())
    except Exception as exc:  # noqa: BLE001 - last-resort stream guard
        occurrence = build_error_occurrence(
            exc,
            code="runtime.unhandled-exception",
            operation="inference.stream",
            source_boundary="inference.service",
            trace_id=trace_id,
            request_id=payload.request_id,
        )
        logger.exception(
            "Unhandled error while streaming",
            extra=occurrence_log_extra(occurrence),
        )
        record_stream_occurrence(container, occurrence)
        yield stream_error_frame(
            payload.request_id,
            ErrorDetail(code="internal_error", message="Internal server error"),
        )
    finally:
        clear_log_context(token)


__all__ = [
    "ReleasingStreamingResponse",
    "encode_event",
    "record_stream_occurrence",
    "stream_error_frame",
    "stream_event_source",
]
