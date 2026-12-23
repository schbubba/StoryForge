"""Unit checks for the generic operations MCP tools."""

from __future__ import annotations

import json
from types import SimpleNamespace
from typing import Any

import httpx
import pytest
from mcp_types import ElicitResult

from inference.mcp.configuration import load_settings
from inference.mcp.host import HostClient
from inference.mcp.server import StoryForgeGateway
from inference.mcp.tools import build_tool_definitions

TOKEN = "sf_svc_unit_token"


def _settings():
    return load_settings(
        {
            "STORYFORGE_MCP_HOST_URL": "http://127.0.0.1:5180",
            "STORYFORGE_MCP_TOKEN": TOKEN,
        }
    )


def _gateway(handler) -> tuple[StoryForgeGateway, list[httpx.Request]]:
    requests: list[httpx.Request] = []

    def wrapped(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        return handler(request)

    settings = _settings()
    host = HostClient(settings, transport=httpx.MockTransport(wrapped))
    return StoryForgeGateway(settings, host), requests


def _ctx(*, can_confirm: bool = True) -> Any:
    form = object() if can_confirm else None
    return SimpleNamespace(
        session=SimpleNamespace(
            client_capabilities=SimpleNamespace(elicitation=SimpleNamespace(form=form))
        )
    )


def _params(name: str, arguments: dict[str, Any], **extra: Any) -> Any:
    return SimpleNamespace(name=name, arguments=arguments, **extra)


def _payload(result: Any) -> dict[str, Any]:
    assert result.content
    return json.loads(result.content[0].text)


def _request_state(result: Any) -> str:
    dumped = result.model_dump(by_alias=True)
    token = dumped["requestState"]
    assert isinstance(token, str) and token
    return token


@pytest.mark.asyncio
async def test_read_tools_forward_bounded_typed_requests_to_host_api():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={"items": [{"id": "ok"}]})

    gateway, requests = _gateway(handler)

    cases = [
        (
            "list_operations",
            {"state": "open", "operationTypeKey": "engagement", "limit": 10, "offset": 5},
            "GET",
            "/api/operations",
            {"state": "open", "operationTypeKey": "engagement", "limit": "10", "offset": "5"},
        ),
        (
            "get_operation",
            {"operationId": "op/1"},
            "GET",
            "/api/operations/op%2F1",
            {},
        ),
        (
            "list_work_items",
            {
                "queueId": "queue_1",
                "assigneeType": "user",
                "assigneeId": "user_1",
                "status": "open",
                "operationId": "op_1",
                "dueBefore": "2026-12-31T00:00:00Z",
                "dueAfter": "2026-12-01T00:00:00Z",
                "limit": 100,
                "offset": 2,
            },
            "GET",
            "/api/operations/work-items",
            {
                "queueId": "queue_1",
                "assigneeType": "user",
                "assigneeId": "user_1",
                "status": "open",
                "operationId": "op_1",
                "dueBefore": "2026-12-31T00:00:00Z",
                "dueAfter": "2026-12-01T00:00:00Z",
                "limit": "100",
                "offset": "2",
            },
        ),
        (
            "get_work_item",
            {"workItemId": "wi_1"},
            "GET",
            "/api/operations/work-items/wi_1",
            {},
        ),
        (
            "list_queues",
            {"status": "active", "limit": 20, "offset": 0},
            "GET",
            "/api/operations/queues",
            {"status": "active", "limit": "20", "offset": "0"},
        ),
        (
            "get_queue",
            {"queueId": "queue_1"},
            "GET",
            "/api/operations/queues/queue_1",
            {},
        ),
        (
            "list_calendars",
            {},
            "GET",
            "/api/operations/calendars",
            {},
        ),
        (
            "get_resource_availability",
            {
                "resourceId": "res_1",
                "from": "2026-12-20T09:00:00Z",
                "to": "2026-12-20T17:00:00Z",
                "asOf": "2026-12-20T08:00:00Z",
            },
            "GET",
            "/api/operations/resources/res_1/availability",
            {
                "from": "2026-12-20T09:00:00Z",
                "to": "2026-12-20T17:00:00Z",
                "asOf": "2026-12-20T08:00:00Z",
            },
        ),
        (
            "list_events",
            {
                "type": "work_item.created",
                "subjectType": "work_item",
                "subjectId": "wi_1",
                "source": "api",
                "occurredAfter": "2026-12-01T00:00:00Z",
                "occurredBefore": "2026-12-31T00:00:00Z",
                "cursor": "cursor_1",
                "limit": 50,
            },
            "GET",
            "/api/operations/events",
            {
                "type": "work_item.created",
                "subjectType": "work_item",
                "subjectId": "wi_1",
                "source": "api",
                "occurredAfter": "2026-12-01T00:00:00Z",
                "occurredBefore": "2026-12-31T00:00:00Z",
                "cursor": "cursor_1",
                "limit": "50",
            },
        ),
    ]

    for name, arguments, method, path, params in cases:
        result = await gateway.on_call_tool(None, _params(name, arguments))
        assert result.is_error is not True, (name, result.content)
        request = requests[-1]
        assert request.method == method
        assert request.url.raw_path.decode().split("?", 1)[0] == path
        assert dict(request.url.params) == params
        assert request.headers["authorization"] == f"Bearer {TOKEN}"
        assert request.content == b""


@pytest.mark.asyncio
async def test_operations_read_tools_reject_out_of_bound_limits_and_bad_types():
    gateway, requests = _gateway(lambda _request: httpx.Response(200, json={}))

    too_large = await gateway.on_call_tool(
        None, _params("list_operations", {"limit": 101})
    )
    assert too_large.is_error is True
    assert _payload(too_large)["code"] == "invalid_arguments"

    zero = await gateway.on_call_tool(None, _params("list_events", {"limit": 0}))
    assert zero.is_error is True
    assert _payload(zero)["code"] == "invalid_arguments"

    wrong_type = await gateway.on_call_tool(
        None, _params("list_work_items", {"limit": "10"})
    )
    assert wrong_type.is_error is True
    assert _payload(wrong_type)["code"] == "invalid_arguments"
    assert requests == []


@pytest.mark.asyncio
async def test_create_work_item_requires_confirmation_and_sends_idempotency_key():
    def handler(_request: httpx.Request) -> httpx.Response:
        return httpx.Response(201, json={"workItemId": "wi_new", "title": "Follow up"})

    gateway, requests = _gateway(handler)
    arguments = {
        "title": "Follow up",
        "kind": "task",
        "priority": "high",
        "queueId": "queue_1",
        "dueAt": "2026-12-24T12:00:00Z",
        "completionCriteria": ["Call customer"],
        "dependsOnWorkItemIds": ["wi_dep"],
    }

    unavailable = await gateway.on_call_tool(None, _params("create_work_item", arguments))
    assert unavailable.is_error is True
    assert _payload(unavailable)["code"] == "confirmation_unavailable"
    assert requests == []

    pending = await gateway.on_call_tool(
        _ctx(), _params("create_work_item", arguments)
    )
    token = _request_state(pending)
    assert requests == []

    declined = await gateway.on_call_tool(
        _ctx(),
        _params(
            "create_work_item",
            arguments,
            request_state=token,
            input_responses={"confirm": ElicitResult(action="decline")},
        ),
    )
    assert declined.is_error is True
    assert _payload(declined)["code"] == "confirmation_declined"
    assert requests == []

    accepted = await gateway.on_call_tool(
        _ctx(),
        _params(
            "create_work_item",
            arguments,
            request_state=token,
            input_responses={
                "confirm": ElicitResult(action="accept", content={"confirm": True})
            },
        ),
    )
    assert accepted.is_error is not True
    assert _payload(accepted)["workItemId"] == "wi_new"
    request = requests[-1]
    assert request.method == "POST"
    assert request.url.path == "/api/operations/work-items"
    assert request.headers["idempotency-key"]
    assert json.loads(request.content) == {
        "title": "Follow up",
        "kind": "task",
        "priority": "high",
        "queueId": "queue_1",
        "dueAt": "2026-12-24T12:00:00Z",
        "completionCriteria": ["Call customer"],
        "dependsOnWorkItemIds": ["wi_dep"],
    }


@pytest.mark.asyncio
async def test_update_work_item_and_request_reservation_confirm_and_forward_bounded_writes():
    def handler(request: httpx.Request) -> httpx.Response:
        if request.method == "PATCH":
            return httpx.Response(200, json={"workItemId": "wi_1", "title": "Updated"})
        return httpx.Response(201, json={"reservationSetId": "rs_1", "status": "held"})

    gateway, requests = _gateway(handler)

    update_args = {
        "workItemId": "wi_1",
        "title": "Updated",
        "priority": "urgent",
        "expectedVersion": 3,
    }
    pending_update = await gateway.on_call_tool(
        _ctx(), _params("update_work_item", update_args)
    )
    update_token = _request_state(pending_update)
    accepted_update = await gateway.on_call_tool(
        _ctx(),
        _params(
            "update_work_item",
            update_args,
            request_state=update_token,
            input_responses={
                "confirm": ElicitResult(action="accept", content={"confirm": True})
            },
        ),
    )
    assert accepted_update.is_error is not True
    update_request = requests[-1]
    assert update_request.method == "PATCH"
    assert update_request.url.path == "/api/operations/work-items/wi_1"
    assert "idempotency-key" not in update_request.headers
    assert json.loads(update_request.content) == {
        "title": "Updated",
        "priority": "urgent",
        "expectedVersion": 3,
    }

    reservation_args = {
        "resourceId": "res_1",
        "startAt": "2026-12-24T09:00:00Z",
        "endAt": "2026-12-24T11:00:00Z",
        "quantity": 2,
        "operationId": "op_1",
        "holdMinutes": 15,
    }
    pending_reservation = await gateway.on_call_tool(
        _ctx(), _params("request_reservation", reservation_args)
    )
    reservation_token = _request_state(pending_reservation)
    accepted_reservation = await gateway.on_call_tool(
        _ctx(),
        _params(
            "request_reservation",
            reservation_args,
            request_state=reservation_token,
            input_responses={
                "confirm": ElicitResult(action="accept", content={"confirm": True})
            },
        ),
    )
    assert accepted_reservation.is_error is not True
    reservation_request = requests[-1]
    assert reservation_request.method == "POST"
    assert reservation_request.url.path == "/api/operations/reservations"
    assert reservation_request.headers["idempotency-key"]
    assert json.loads(reservation_request.content) == {
        "resourceId": "res_1",
        "startAt": "2026-12-24T09:00:00Z",
        "endAt": "2026-12-24T11:00:00Z",
        "operationId": "op_1",
        "quantity": 2,
        "holdMinutes": 15,
    }


@pytest.mark.asyncio
async def test_operations_tools_surface_safe_forbidden_and_not_found_errors():
    def forbid(_request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            403,
            json={"title": "role lacks operations.work.write for internal user"},
        )

    gateway, requests = _gateway(forbid)
    result = await gateway.on_call_tool(None, _params("list_work_items", {}))
    assert result.is_error is True
    payload = _payload(result)
    assert payload["code"] == "forbidden"
    assert payload["hostStatus"] == 403
    assert "role lacks" not in payload["error"]
    assert len(requests) == 1

    def not_found(_request: httpx.Request) -> httpx.Response:
        return httpx.Response(404, json={"title": "The requested operation was not found."})

    gateway, _ = _gateway(not_found)
    missing = await gateway.on_call_tool(
        None, _params("get_operation", {"operationId": "op-missing"})
    )
    assert missing.is_error is True
    missing_payload = _payload(missing)
    assert missing_payload["code"] == "not_found"
    assert missing_payload["hostStatus"] == 404
    assert "op-missing" not in missing_payload["error"]


def test_operations_tools_are_in_the_catalog_and_forbidden_tools_are_absent():
    names = [tool.name for tool in build_tool_definitions()]
    expected = {
        "list_operations",
        "get_operation",
        "list_work_items",
        "get_work_item",
        "list_queues",
        "get_queue",
        "list_calendars",
        "get_resource_availability",
        "list_events",
        "create_work_item",
        "update_work_item",
        "request_reservation",
    }
    assert expected <= set(names)
    for forbidden in (
        "approve",
        "reject",
        "decision",
        "rule",
        "integration",
        "batch",
        "retry",
        "builder",
        "audit",
        "export",
    ):
        assert not any(forbidden in name for name in names)
