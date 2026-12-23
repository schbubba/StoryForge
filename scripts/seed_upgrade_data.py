"""Seed, verify and probe a host for the upgrade/rollback acceptance test.

The helper uses only the standard library and talks to the real host HTTP API
in LocalOwner mode. It seeds non-secret connection metadata and a project
connection grant, and verifies them after each upgrade or rollback transition.
It never prints passwords, tokens or absolute host paths.
It also serves a tiny loopback runtime health stub so the acceptance scripts do
not need a model provider or the Python inference runtime. The stub is only a
health responder: a run queued by the seeding step may fail after it starts,
which is intentional; the test only checks that the run record survives.

Usage:
  seed_upgrade_data.py seed --base-url URL --state-file FILE
  seed_upgrade_data.py verify --base-url URL --state-file FILE
  seed_upgrade_data.py wait-host --base-url URL [--timeout 45]
  seed_upgrade_data.py check-readiness --base-url URL --expect ok|mismatch
      [--timeout 30]
  seed_upgrade_data.py serve-runtime-stub --port PORT
      [--step-contract 1.1.0] [--ready-file FILE]
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
import time
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

SEED_PASSWORD = "Upgrade acceptance password 2026"
OPERATION_TYPE_KEY = "upgrade_check"
CONNECTION_SERVICE_KIND = "inference:openai"
CONNECTION_PUBLIC_CONFIG = {
    "organization": "upgrade-acceptance",
    "service_tier": "flex",
}
CONNECTION_GRANT_OPERATIONS = ["chat"]
MISMATCH_CONTRACT = "9.9.9"


class ProbeFailure(RuntimeError):
    """A host API or acceptance probe failed."""


class Api:
    """Small JSON client for the loopback host."""

    def __init__(self, base_url: str, timeout: float = 15.0) -> None:
        self.base_url = base_url.rstrip("/")
        self.timeout = timeout

    def request(
        self,
        method: str,
        path: str,
        body: Any | None = None,
        headers: dict[str, str] | None = None,
        expected: tuple[int, ...] = (200, 201, 202, 204),
    ) -> tuple[int, Any]:
        data = None if body is None else json.dumps(body).encode("utf-8")
        request_headers = {"Accept": "application/json"}
        if data is not None:
            request_headers["Content-Type"] = "application/json"
        if headers:
            request_headers.update(headers)
        request = urllib.request.Request(
            f"{self.base_url}{path}",
            data=data,
            headers=request_headers,
            method=method,
        )
        try:
            with urllib.request.urlopen(request, timeout=self.timeout) as response:
                status = response.status
                raw = response.read().decode("utf-8", errors="replace")
        except urllib.error.HTTPError as error:
            status = error.code
            raw = error.read().decode("utf-8", errors="replace")
        except (urllib.error.URLError, TimeoutError, OSError) as error:
            raise ProbeFailure(f"{method} {path} could not reach the host: {error}") from error
        try:
            parsed: Any = json.loads(raw) if raw else None
        except json.JSONDecodeError:
            parsed = raw
        if status not in expected:
            detail = raw[:500].replace("\n", " ")
            raise ProbeFailure(f"{method} {path} returned HTTP {status}: {detail}")
        return status, parsed


def require_key(payload: Any, *keys: str) -> Any:
    if not isinstance(payload, dict):
        raise ProbeFailure(f"expected a JSON object, got {type(payload).__name__}")
    for key in keys:
        if payload.get(key):
            return payload[key]
    raise ProbeFailure(f"response has none of the keys {', '.join(keys)}")


def safe_marker() -> str:
    stamp = time.strftime("%Y%m%d%H%M%S", time.gmtime())
    suffix = re.sub(r"[^a-z0-9]", "", os.environ.get("RANDOM", "seed"))[:4] or "seed"
    return f"{stamp}-{suffix}-{os.getpid()}"


def _seed_operation(api: Api, marker: str, operation_title: str) -> str:
    _, operation_type = api.request(
        "POST",
        "/api/operations/operation-types",
        {
            "typeKey": OPERATION_TYPE_KEY,
            "label": "Upgrade check",
            "description": "Seeded operation type for upgrade acceptance.",
            "schema": {
                "initialState": "intake",
                "states": ["intake", "active", "closed", "cancelled"],
                "transitions": {
                    "intake": ["active", "cancelled"],
                    "active": ["closed", "cancelled"],
                    "closed": [],
                    "cancelled": [],
                },
                "fields": [
                    {
                        "name": "summary",
                        "type": "long_text",
                        "required": False,
                        "searchable": False,
                        "maxLength": 400,
                    }
                ],
                "requiredRelations": [],
                "defaultWorkTemplate": None,
                "numberingPolicy": None,
                "retentionHint": "standard",
            },
        },
        headers={"Idempotency-Key": f"seed-type-{marker}"},
        expected=(201,),
    )
    if not isinstance(operation_type, dict) or not operation_type.get("version"):
        raise ProbeFailure("operation type draft does not report a version")
    api.request(
        "POST",
        f"/api/operations/operation-types/{OPERATION_TYPE_KEY}/publish",
        {},
        headers={"Idempotency-Key": f"seed-publish-{marker}"},
        expected=(200,),
    )
    _, operation = api.request(
        "POST",
        "/api/operations",
        {
            "operationTypeKey": OPERATION_TYPE_KEY,
            "title": operation_title,
            "description": "Operation seeded before an upgrade.",
            "fields": {"summary": "Seeded for upgrade and rollback acceptance."},
        },
        headers={"Idempotency-Key": f"seed-operation-{marker}"},
        expected=(201,),
    )
    return str(require_key(operation, "operationId"))


def _seed_connection(
    api: Api, marker: str, project_id: str
) -> tuple[str, str, str, str]:
    connection_label = f"Upgrade connection {marker}"
    connection_account_label = f"upgrade-{marker}"
    _, connection = api.request(
        "POST",
        "/api/connections",
        {
            "serviceKind": CONNECTION_SERVICE_KIND,
            "label": connection_label,
            "accountLabel": connection_account_label,
            "publicConfig": CONNECTION_PUBLIC_CONFIG,
        },
        expected=(201,),
    )
    connection_id = require_key(connection, "connectionId")
    if not isinstance(connection, dict) or (
        connection.get("serviceKind") != CONNECTION_SERVICE_KIND
        or connection.get("label") != connection_label
        or connection.get("accountLabel") != connection_account_label
        or connection.get("status") != "active"
    ):
        raise ProbeFailure("the created connection metadata does not match the seed request")
    _, grant = api.request(
        "PUT",
        f"/api/projects/{project_id}/connections/{connection_id}",
        {"operations": CONNECTION_GRANT_OPERATIONS, "default": True},
        expected=(200,),
    )
    grant_id = require_key(grant, "grantId")
    return connection_id, connection_label, connection_account_label, grant_id


def seed(api: Api, marker: str, state_file: Path) -> None:
    org_name = f"Upgrade acceptance org {marker}"
    project_name = f"Upgrade project {marker}"
    operation_title = f"Upgrade operation {marker}"
    draft_name = f"Upgrade draft {marker}"
    login_name = f"upgrade-{marker}"
    display_name = f"Upgrade member {marker}"

    _, info = api.request("GET", "/api/info")
    if not isinstance(info, dict) or not info.get("version"):
        raise ProbeFailure("host /api/info did not report a version")
    _, organization = api.request(
        "POST",
        "/api/organizations",
        {"name": org_name, "description": "Upgrade and rollback acceptance data."},
    )
    organization_id = require_key(organization, "organizationId")
    api.request("PUT", "/api/organizations/active", {"organizationId": organization_id})
    _, member = api.request(
        "POST",
        f"/api/organizations/{organization_id}/users",
        {
            "displayName": display_name,
            "loginName": login_name,
            "password": SEED_PASSWORD,
            "roles": ["viewer"],
        },
    )
    user_id = require_key(member, "userId")
    _, project = api.request(
        "POST",
        "/api/projects",
        {
            "name": project_name,
            "description": "Project seeded before an upgrade.",
            "organizationId": organization_id,
        },
    )
    project_id = require_key(project, "projectId")
    _, draft = api.request(
        "POST",
        "/api/workflow-builder/drafts",
        {"template": "text-generation"},
    )
    draft_id = require_key(draft, "draftId")
    _, run = api.request(
        "POST",
        "/api/runs",
        {
            "projectId": project_id,
            "workflowId": "example-story",
            "version": "1.0.0",
            "inputs": {},
            "requestKey": f"upgrade-{marker}",
        },
    )
    run_id = require_key(run, "runId")
    operation_id = _seed_operation(api, marker, operation_title)
    connection_id, connection_label, connection_account_label, grant_id = (
        _seed_connection(api, marker, str(project_id))
    )

    state = {
        "marker": marker,
        "organizationId": organization_id,
        "organizationName": org_name,
        "userId": user_id,
        "loginName": login_name,
        "projectId": project_id,
        "projectName": project_name,
        "draftId": draft_id,
        "draftName": draft_name,
        "runId": run_id,
        "operationId": operation_id,
        "operationTitle": operation_title,
        "operationTypeKey": OPERATION_TYPE_KEY,
        "connectionId": connection_id,
        "connectionServiceKind": CONNECTION_SERVICE_KIND,
        "connectionLabel": connection_label,
        "connectionAccountLabel": connection_account_label,
        "connectionGrantId": grant_id,
        "connectionGrantOperations": CONNECTION_GRANT_OPERATIONS,
    }
    state_file.parent.mkdir(parents=True, exist_ok=True)
    state_file.write_text(json.dumps(state, indent=2) + "\n", encoding="utf-8")
    print(
        "seed: created organization, member role, project, draft, run, "
        f"operations data, connection metadata and project grant ({len(state)} fields)"
    )


def _verify_organization_and_member(api: Api, state: dict[str, Any]) -> None:
    organization_id = state["organizationId"]
    _, organizations = api.request("GET", "/api/organizations")
    organization = next(
        (
            item
            for item in organizations
            if isinstance(item, dict) and item.get("organizationId") == organization_id
        ),
        None,
    )
    if organization is None or organization.get("name") != state["organizationName"]:
        raise ProbeFailure("the seeded organization is missing after the transition")
    _, members = api.request("GET", f"/api/organizations/{organization_id}/members")
    member = next(
        (
            item
            for item in members.get("members", [])
            if isinstance(item, dict) and item.get("userId") == state["userId"]
        ),
        None,
    )
    if member is None:
        raise ProbeFailure("the seeded organization member is missing after the transition")
    if member.get("loginName") != state["loginName"]:
        raise ProbeFailure("the seeded organization member login name changed")
    if "viewer" not in (member.get("roles") or []):
        raise ProbeFailure("the seeded organization member role is missing")


def _verify_project_and_records(api: Api, state: dict[str, Any]) -> None:
    _, project = api.request("GET", f"/api/projects/{state['projectId']}")
    if not isinstance(project, dict) or project.get("name") != state["projectName"]:
        raise ProbeFailure("the seeded project is missing after the transition")
    _, run = api.request("GET", f"/api/runs/{state['runId']}")
    if not isinstance(run, dict) or run.get("runId") != state["runId"]:
        raise ProbeFailure("the seeded run is missing after the transition")
    if run.get("projectId") != state["projectId"]:
        raise ProbeFailure("the seeded run is linked to a different project")
    api.request(
        "PUT",
        "/api/organizations/active",
        {"organizationId": state["organizationId"]},
    )
    _, drafts = api.request("GET", "/api/workflow-builder/drafts")
    draft = next(
        (
            item
            for item in drafts
            if isinstance(item, dict) and item.get("draftId") == state["draftId"]
        ),
        None,
    )
    if draft is None:
        raise ProbeFailure("the seeded workflow-builder draft is missing after the transition")
    _, operation = api.request("GET", f"/api/operations/{state['operationId']}")
    if not isinstance(operation, dict) or operation.get("title") != state["operationTitle"]:
        raise ProbeFailure("the seeded operations record is missing after the transition")


def _verify_connection_and_grant(api: Api, state: dict[str, Any]) -> None:
    _, connections = api.request("GET", "/api/connections")
    connection = next(
        (
            item
            for item in connections.get("connections", [])
            if isinstance(item, dict) and item.get("connectionId") == state["connectionId"]
        ),
        None,
    )
    if connection is None:
        raise ProbeFailure("the seeded connection metadata is missing after the transition")
    if connection.get("serviceKind") != state["connectionServiceKind"]:
        raise ProbeFailure("the seeded connection service kind changed")
    if connection.get("label") != state["connectionLabel"]:
        raise ProbeFailure("the seeded connection label changed")
    if connection.get("accountLabel") != state["connectionAccountLabel"]:
        raise ProbeFailure("the seeded connection account label changed")
    if connection.get("status") != "active":
        raise ProbeFailure("the seeded connection is not active after the transition")
    _, grants = api.request("GET", f"/api/projects/{state['projectId']}/connections")
    grant = next(
        (
            item
            for item in grants.get("grants", [])
            if isinstance(item, dict) and item.get("connectionId") == state["connectionId"]
        ),
        None,
    )
    if grant is None:
        raise ProbeFailure("the seeded project connection grant is missing after the transition")
    if grant.get("grantId") != state["connectionGrantId"]:
        raise ProbeFailure("the seeded project connection grant id changed")
    if grant.get("serviceKind") != state["connectionServiceKind"]:
        raise ProbeFailure("the seeded project connection grant service kind changed")
    if grant.get("label") != state["connectionLabel"]:
        raise ProbeFailure("the seeded project connection grant label changed")
    if grant.get("connectionStatus") != "active":
        raise ProbeFailure("the seeded project connection grant connection is not active")
    if "chat" not in (grant.get("operations") or []):
        raise ProbeFailure("the seeded project connection grant operations changed")
    if grant.get("isDefault") is not True:
        raise ProbeFailure("the seeded project connection grant is no longer the default")


def verify(api: Api, state_file: Path) -> None:
    if not state_file.is_file():
        raise ProbeFailure("the acceptance state file does not exist")
    state = json.loads(state_file.read_text(encoding="utf-8"))
    _verify_organization_and_member(api, state)
    _verify_project_and_records(api, state)
    _verify_connection_and_grant(api, state)
    print(
        "verify: organization, role, project, run, draft, operations data "
        "and connection metadata with project grant survived"
    )


def wait_host(api: Api, timeout: float) -> None:
    deadline = time.monotonic() + timeout
    last_error = "no response"
    while time.monotonic() < deadline:
        try:
            status, _ = api.request("GET", "/api/info", expected=(200,))
            if status == 200:
                print("wait-host: host is answering")
                return
        except ProbeFailure as error:
            last_error = str(error)
        time.sleep(0.5)
    raise ProbeFailure(f"the host did not become ready within {timeout:.0f}s: {last_error}")


def readiness_checks(api: Api) -> tuple[str, dict[str, dict[str, Any]]]:
    _, payload = api.request("GET", "/api/health/ready", expected=(200,))
    if not isinstance(payload, dict):
        raise ProbeFailure("readiness did not return a JSON object")
    checks = {
        item.get("name", ""): item
        for item in payload.get("checks", [])
        if isinstance(item, dict)
    }
    return str(payload.get("status", "")), checks


def check_readiness(api: Api, expect: str, timeout: float) -> None:
    deadline = time.monotonic() + timeout
    last = ""
    while time.monotonic() < deadline:
        try:
            status, checks = readiness_checks(api)
        except ProbeFailure as error:
            last = str(error)
            time.sleep(0.5)
            continue
        runtime = checks.get("runtime", {})
        runtime_status = runtime.get("status")
        detail = str(runtime.get("detail") or "")
        if expect == "ok":
            if runtime_status == "ok":
                print("check-readiness: runtime compatibility is ok")
                return
        else:
            if (
                status == "degraded"
                and runtime_status == "degraded"
                and "workflow step contract" in detail
                and "1.1.0" in detail
                and MISMATCH_CONTRACT in detail
            ):
                print("check-readiness: mismatch reported as degraded with a clear detail")
                return
        last = f"status={status} runtime={runtime_status} detail={detail}"
        time.sleep(0.5)
    raise ProbeFailure(
        f"readiness did not report the expected '{expect}' state within "
        f"{timeout:.0f}s: {last}"
    )


def runtime_config_payload() -> dict[str, Any]:
    """Minimal runtime config accepted by the host connection defaults sync."""
    return {
        "integrations": [
            {
                "definition_id": "openai",
                "display_name": "OpenAI",
                "enabled": True,
                "accepts_api_key": True,
                "api_key_set": False,
                "public_config": [
                    {"name": "organization", "type": "string", "allowed": None},
                    {"name": "project", "type": "string", "allowed": None},
                    {
                        "name": "service_tier",
                        "type": "string",
                        "allowed": ["auto", "default", "flex", "priority"],
                    },
                ],
            }
        ],
        "media_integrations": [],
        "redacted_fields": [],
        "restart_required": False,
    }


class RuntimeStubHandler(BaseHTTPRequestHandler):
    step_contract = "1.1.0"

    def _send_json(self, status: int, payload: Any) -> None:
        body = json.dumps(payload).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self) -> None:  # noqa: N802 - http.server API
        path = self.path.split("?", 1)[0]
        if path == "/v1/health":
            self._send_json(
                200,
                {
                    "status": "ok",
                    "version": "1.0.0",
                    "contract_version": "1.0.0",
                    "catalog_hash": "0" * 64,
                    "details": {
                        "workflow_step_contract_version": self.step_contract,
                    },
                },
            )
            return
        if path == "/v1/admin/config":
            self._send_json(200, runtime_config_payload())
            return
        parts = path.strip("/").split("/")
        if (
            len(parts) == 5
            and parts[:3] == ["v1", "admin", "connections"]
            and parts[4] == "credential"
        ):
            self._send_json(
                200,
                {
                    "api_key_set": False,
                    "api_key_source": "unset",
                    "warning": None,
                    "restart_required": False,
                },
            )
            return
        self._send_json(
            404, {"error": "not found in the upgrade acceptance stub"}
        )

    def do_POST(self) -> None:  # noqa: N802 - http.server API
        self.do_GET()

    def log_message(self, format: str, *args: Any) -> None:  # noqa: A002
        return


def create_runtime_stub_server(port: int, step_contract: str) -> ThreadingHTTPServer:
    handler = type(
        "BoundRuntimeStubHandler",
        (RuntimeStubHandler,),
        {"step_contract": step_contract},
    )
    server = ThreadingHTTPServer(("127.0.0.1", port), handler)
    server.daemon_threads = True
    return server


def serve_runtime_stub(port: int, step_contract: str, ready_file: Path | None) -> None:
    server = create_runtime_stub_server(port, step_contract)
    if ready_file is not None:
        ready_file.parent.mkdir(parents=True, exist_ok=True)
        ready_file.write_text(
            f"{server.server_address[1]}\n{step_contract}\n", encoding="utf-8"
        )
    try:
        server.serve_forever(poll_interval=0.2)
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    subparsers = parser.add_subparsers(dest="command", required=True)

    seed_parser = subparsers.add_parser("seed")
    seed_parser.add_argument("--base-url", required=True)
    seed_parser.add_argument("--state-file", type=Path, required=True)
    seed_parser.add_argument("--marker")

    verify_parser = subparsers.add_parser("verify")
    verify_parser.add_argument("--base-url", required=True)
    verify_parser.add_argument("--state-file", type=Path, required=True)

    wait_parser = subparsers.add_parser("wait-host")
    wait_parser.add_argument("--base-url", required=True)
    wait_parser.add_argument("--timeout", type=float, default=45.0)

    ready_parser = subparsers.add_parser("check-readiness")
    ready_parser.add_argument("--base-url", required=True)
    ready_parser.add_argument("--expect", choices=("ok", "mismatch"), required=True)
    ready_parser.add_argument("--timeout", type=float, default=30.0)

    stub_parser = subparsers.add_parser("serve-runtime-stub")
    stub_parser.add_argument("--port", type=int, required=True)
    stub_parser.add_argument("--step-contract", default="1.1.0")
    stub_parser.add_argument("--ready-file", type=Path)

    args = parser.parse_args(argv)
    try:
        if args.command == "serve-runtime-stub":
            serve_runtime_stub(args.port, args.step_contract, args.ready_file)
            return 0
        api = Api(args.base_url)
        if args.command == "seed":
            seed(api, args.marker or safe_marker(), args.state_file)
        elif args.command == "verify":
            verify(api, args.state_file)
        elif args.command == "wait-host":
            wait_host(api, args.timeout)
        elif args.command == "check-readiness":
            check_readiness(api, args.expect, args.timeout)
        return 0
    except ProbeFailure as error:
        print(f"upgrade-acceptance: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
