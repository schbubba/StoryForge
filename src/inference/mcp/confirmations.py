"""Signed confirmation state for consequential MCP actions."""

from __future__ import annotations

import hashlib
import hmac
import json
import secrets
import time
import uuid
from base64 import b64decode, b64encode
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from typing import Any

from mcp_types import (
    CallToolResult,
    ElicitRequest,
    ElicitRequestFormParams,
    ElicitResult,
    InputRequiredResult,
)

from .errors import error_result

CONFIRMATION_TTL_SECONDS = 300
CONFIRMATION_FIELD = "confirm"
IDEMPOTENCY_ACTIONS = frozenset({"start_run", "create_work_item", "request_reservation"})


def _b64_text(value: str) -> str:
    return b64encode(value.encode("utf-8")).decode("ascii")


def _b64_decode(value: str) -> str:
    return b64decode(value.encode("ascii")).decode("utf-8")


@dataclass(frozen=True)
class ConfirmationState:
    idempotency_key: str | None = None


class ConfirmationError(ValueError):
    """Raised when confirmation state is forged, stale, or mismatched."""


def _action_digest(action: str, arguments: dict[str, Any]) -> str:
    canonical = json.dumps(
        {"action": action, "arguments": arguments},
        sort_keys=True,
        separators=(",", ":"),
        ensure_ascii=False,
    )
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


class ConfirmationManager:
    """Issue and verify opaque, signed, expiring confirmation state."""

    def __init__(
        self,
        *,
        secret: bytes | None = None,
        now: Callable[[], float] = time.time,
        ttl_seconds: int = CONFIRMATION_TTL_SECONDS,
    ) -> None:
        self._secret = secret or secrets.token_bytes(32)
        self._now = now
        self._ttl_seconds = ttl_seconds

    def issue(
        self,
        action: str,
        arguments: dict[str, Any],
        *,
        idempotency_key: str | None = None,
    ) -> str:
        payload = {
            "v": 1,
            "action": action,
            "digest": _action_digest(action, arguments),
            "exp": self._now() + self._ttl_seconds,
            "key": idempotency_key,
            "nonce": secrets.token_hex(12),
        }
        encoded = _b64_text(
            json.dumps(payload, sort_keys=True, separators=(",", ":"), ensure_ascii=False)
        )
        signature = hmac.new(self._secret, encoded.encode("ascii"), hashlib.sha256).hexdigest()
        return f"{encoded}.{signature}"

    def verify(self, token: str, action: str, arguments: dict[str, Any]) -> ConfirmationState:
        try:
            encoded, signature = token.split(".", 1)
            expected = hmac.new(self._secret, encoded.encode("ascii"), hashlib.sha256).hexdigest()
            if not hmac.compare_digest(signature, expected):
                raise ConfirmationError(
                    "The confirmation request is invalid or expired. Retry the tool call."
                )
            payload = json.loads(_b64_decode(encoded))
        except ConfirmationError:
            raise
        except Exception:
            raise ConfirmationError(
                "The confirmation request is invalid or expired. Retry the tool call."
            ) from None

        if not isinstance(payload, dict) or payload.get("v") != 1:
            raise ConfirmationError(
                "The confirmation request is invalid or expired. Retry the tool call."
            )
        if payload.get("action") != action:
            raise ConfirmationError(
                "The confirmation request does not match this action. Retry the tool call."
            )
        digest = payload.get("digest")
        if not isinstance(digest, str) or not hmac.compare_digest(
            digest, _action_digest(action, arguments)
        ):
            raise ConfirmationError(
                "The confirmation request does not match these arguments. Retry the tool call."
            )
        expiry = payload.get("exp")
        if not isinstance(expiry, (int, float)) or self._now() > float(expiry):
            raise ConfirmationError(
                "The confirmation request is invalid or expired. Retry the tool call."
            )
        key = payload.get("key")
        if key is not None and not isinstance(key, str):
            raise ConfirmationError(
                "The confirmation request is invalid or expired. Retry the tool call."
            )
        return ConfirmationState(idempotency_key=key)


def client_can_confirm(ctx: Any) -> bool:
    try:
        capabilities = ctx.session.client_capabilities
        elicitation = getattr(capabilities, "elicitation", None)
        return getattr(elicitation, "form", None) is not None
    except Exception:
        return False


def confirmation_message(action: str, arguments: dict[str, Any]) -> str:
    if action == "start_run":
        inputs = arguments.get("inputs", {})
        try:
            summary = json.dumps(inputs, sort_keys=True, ensure_ascii=False)
        except (TypeError, ValueError):
            summary = "{}"
        if len(summary) > 500:
            summary = summary[:500] + "..."
        return (
            f"Start workflow run?\n"
            f"Workflow: {arguments.get('workflowId')}@{arguments.get('version')}\n"
            f"Project: {arguments.get('projectId')}\n"
            f"Inputs: {summary}\n"
            "Confirm only if you want the StoryForge host to start this run."
        )
    if action == "create_work_item":
        return (
            "Create operations work item?\n"
            f"Title: {arguments.get('title')}\n"
            f"Priority: {arguments.get('priority', 'default')}\n"
            "Confirm only if you want the StoryForge host to create this work item."
        )
    if action == "update_work_item":
        return (
            "Update operations work item?\n"
            f"Work item: {arguments.get('workItemId')}\n"
            "Confirm only if you want the StoryForge host to update this work item."
        )
    if action == "request_reservation":
        return (
            "Request resource reservation?\n"
            f"Resource: {arguments.get('resourceId')}\n"
            f"Start: {arguments.get('startAt')}\n"
            f"End: {arguments.get('endAt')}\n"
            "Confirm only if you want the StoryForge host to create this reservation hold."
        )
    return (
        f"Cancel workflow run?\nRun: {arguments.get('runId')}\n"
        "Confirm only if you want the StoryForge host to cancel this run."
    )


def confirmation_schema() -> dict[str, Any]:
    return {
        "type": "object",
        "properties": {
            CONFIRMATION_FIELD: {
                "type": "boolean",
                "title": "Confirm",
                "description": "Set to true to allow this StoryForge action.",
            }
        },
        "required": [CONFIRMATION_FIELD],
        "additionalProperties": False,
    }



async def run_confirmed(
    confirmations: ConfirmationManager,
    ctx: Any,
    params: Any,
    *,
    action: str,
    arguments: dict[str, Any],
    execute: Callable[[ConfirmationState], Awaitable[CallToolResult]],
) -> CallToolResult | InputRequiredResult:
    responses = getattr(params, "input_responses", None)
    request_state = getattr(params, "request_state", None)
    if responses is None and request_state is None:
        if not client_can_confirm(ctx):
            return error_result(
                "confirmation_unavailable",
                "This MCP client cannot ask the user for confirmation. "
                "Use a client with form elicitation to start or cancel a run.",
            )
        idempotency_key = uuid.uuid4().hex if action in IDEMPOTENCY_ACTIONS else None
        token = confirmations.issue(
            action,
            arguments,
            idempotency_key=idempotency_key,
        )
        request = ElicitRequest(
            params=ElicitRequestFormParams(
                message=confirmation_message(action, arguments),
                requestedSchema=confirmation_schema(),
            )
        )
        return InputRequiredResult(
            resultType="input_required",
            inputRequests={CONFIRMATION_FIELD: request},
            requestState=token,
        )
    if not request_state or responses is None:
        return error_result(
            "confirmation_required",
            "This action requires explicit user confirmation. Retry the tool call.",
        )
    try:
        state = confirmations.verify(request_state, action, arguments)
    except ConfirmationError as exc:
        return error_result("confirmation_invalid", str(exc))
    response = responses.get(CONFIRMATION_FIELD)
    if not isinstance(response, ElicitResult):
        return error_result(
            "confirmation_invalid",
            "The confirmation response is invalid. Retry the tool call.",
        )
    if response.action != "accept":
        return error_result(
            "confirmation_declined",
            "The user declined or cancelled this action.",
        )
    content = response.content or {}
    if content.get(CONFIRMATION_FIELD) is not True:
        return error_result(
            "confirmation_declined",
            "The user did not confirm this action.",
        )
    return await execute(state)
