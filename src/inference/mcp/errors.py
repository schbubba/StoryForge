"""Tool result and error helpers for the MCP gateway."""

from __future__ import annotations

import json
from typing import Any

from mcp.shared.exceptions import MCPError
from mcp_types import INTERNAL_ERROR, INVALID_PARAMS, CallToolResult, TextContent

from .host import HostError

_MCP_ERROR_CODES = {
    "authentication_required": -32001,
    "forbidden": -32002,
    "not_found": -32003,
    "conflict": -32004,
    "artifact_too_large": -32005,
    "host_timeout": -32006,
    "host_unavailable": -32007,
    "host_redirect": -32008,
    "host_invalid_response": -32009,
    "validation_error": INVALID_PARAMS,
}


class ToolArgumentError(ValueError):
    """Raised when tool arguments fail local validation."""


def require_str(arguments: dict[str, Any], name: str) -> str:
    value = arguments.get(name)
    if not isinstance(value, str) or not value.strip():
        raise ToolArgumentError(f"'{name}' must be a non-empty string.")
    return value.strip()


def optional_str(arguments: dict[str, Any], name: str) -> str | None:
    if name not in arguments or arguments[name] is None:
        return None
    value = arguments[name]
    if not isinstance(value, str):
        raise ToolArgumentError(f"'{name}' must be a string.")
    return value


def optional_int(arguments: dict[str, Any], name: str, *, minimum: int) -> int | None:
    if name not in arguments or arguments[name] is None:
        return None
    value = arguments[name]
    if isinstance(value, bool) or not isinstance(value, int) or value < minimum:
        raise ToolArgumentError(f"'{name}' must be an integer of at least {minimum}.")
    return value


def optional_bool(arguments: dict[str, Any], name: str) -> bool | None:
    if name not in arguments or arguments[name] is None:
        return None
    value = arguments[name]
    if not isinstance(value, bool):
        raise ToolArgumentError(f"'{name}' must be a boolean.")
    return value


def json_payload(data: Any) -> str:
    return json.dumps(data, ensure_ascii=False, indent=2)


def error_result(
    code: str,
    message: str,
    *,
    host_status: int | None = None,
    diagnostics: list[dict[str, str]] | None = None,
    metadata: dict[str, Any] | None = None,
) -> CallToolResult:
    payload: dict[str, Any] = {"code": code, "error": message}
    if host_status is not None:
        payload["hostStatus"] = host_status
    if diagnostics:
        payload["diagnostics"] = diagnostics
    if metadata is not None:
        payload["artifact"] = metadata
    return CallToolResult(
        content=[TextContent(type="text", text=json_payload(payload))],
        isError=True,
    )


def json_result(data: Any) -> CallToolResult:
    return CallToolResult(content=[TextContent(type="text", text=json_payload(data))])


def host_error_result(error: HostError) -> CallToolResult:
    return error_result(
        error.code,
        error.message,
        host_status=error.status,
        diagnostics=error.diagnostics,
    )


def mcp_error(error: HostError, *, metadata: dict[str, Any] | None = None) -> MCPError:
    data: dict[str, Any] = {"code": error.code}
    if error.status is not None:
        data["hostStatus"] = error.status
    if error.diagnostics:
        data["diagnostics"] = error.diagnostics
    if metadata is not None:
        data["artifact"] = metadata
    return MCPError(
        code=_MCP_ERROR_CODES.get(error.code, INTERNAL_ERROR),
        message=f"{error.code}: {error.message}",
        data=data,
    )
