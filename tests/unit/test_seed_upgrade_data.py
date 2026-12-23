"""Connection metadata is seeded and verified by the upgrade acceptance helper."""

from __future__ import annotations

import importlib.util
import json
import threading
import urllib.request
from pathlib import Path
from typing import Any

import pytest

ROOT = Path(__file__).resolve().parents[2]


def _load_helper() -> Any:
    spec = importlib.util.spec_from_file_location(
        "seed_upgrade_data",
        ROOT / "scripts" / "seed_upgrade_data.py",
    )
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


helper = _load_helper()


class FakeHost:
    """In-memory host responses for the seed and verify requests."""

    def __init__(self) -> None:
        self.calls: list[tuple[str, str, Any, Any]] = []
        self.organization_name = ""
        self.project_name = ""
        self.login_name = ""
        self.operation_title = ""
        self.connection: dict[str, Any] | None = None
        self.grant: dict[str, Any] | None = None

    def request(
        self,
        method: str,
        path: str,
        body: Any | None = None,
        headers: Any = None,
        expected: tuple[int, ...] = (200, 201, 202, 204),
    ) -> tuple[int, Any]:
        self.calls.append((method, path, body, headers))
        if method == "GET" and path == "/api/info":
            return 200, {"version": "1.0.0"}
        if method == "POST" and path == "/api/organizations":
            self.organization_name = body["name"]
            return 201, {"organizationId": "org-1"}
        if method == "PUT" and path == "/api/organizations/active":
            return 200, {}
        if method == "POST" and path == "/api/organizations/org-1/users":
            self.login_name = body["loginName"]
            return 201, {"userId": "user-1"}
        if method == "POST" and path == "/api/projects":
            self.project_name = body["name"]
            return 201, {"projectId": "project-1"}
        if method == "POST" and path == "/api/workflow-builder/drafts":
            return 201, {"draftId": "draft-1"}
        if method == "POST" and path == "/api/runs":
            return 201, {"runId": "run-1"}
        if method == "POST" and path == "/api/operations/operation-types":
            return 201, {"version": 1}
        if method == "POST" and path == "/api/operations/operation-types/upgrade_check/publish":
            return 200, {}
        if method == "POST" and path == "/api/operations":
            self.operation_title = body["title"]
            return 201, {"operationId": "operation-1"}
        if method == "POST" and path == "/api/connections":
            self.connection = {
                "connectionId": "conn-1",
                "ownerUserId": "user_local_owner",
                "serviceKind": body["serviceKind"],
                "label": body["label"],
                "accountLabel": body["accountLabel"],
                "status": "active",
                "secretSet": False,
            }
            return 201, dict(self.connection)
        if method == "PUT" and path == "/api/projects/project-1/connections/conn-1":
            assert self.connection is not None
            self.grant = {
                "grantId": "grant-1",
                "projectId": "project-1",
                "connectionId": "conn-1",
                "serviceKind": self.connection["serviceKind"],
                "label": self.connection["label"],
                "connectionStatus": "active",
                "operations": list(body["operations"]),
                "isDefault": body["default"],
                "grantedByUserId": "user_local_owner",
            }
            return 200, dict(self.grant)
        if method == "GET" and path == "/api/organizations":
            return 200, [{"organizationId": "org-1", "name": self.organization_name}]
        if method == "GET" and path == "/api/organizations/org-1/members":
            return 200, {
                "members": [
                    {
                        "userId": "user-1",
                        "loginName": self.login_name,
                        "roles": ["viewer"],
                    }
                ]
            }
        if method == "GET" and path == "/api/projects/project-1":
            return 200, {"projectId": "project-1", "name": self.project_name}
        if method == "GET" and path == "/api/runs/run-1":
            return 200, {"runId": "run-1", "projectId": "project-1"}
        if method == "PUT" and path == "/api/organizations/active":
            return 200, {}
        if method == "GET" and path == "/api/workflow-builder/drafts":
            return 200, [{"draftId": "draft-1"}]
        if method == "GET" and path == "/api/operations/operation-1":
            return 200, {"operationId": "operation-1", "title": self.operation_title}
        if method == "GET" and path == "/api/connections":
            return 200, {"connections": [self.connection] if self.connection else []}
        if method == "GET" and path == "/api/projects/project-1/connections":
            return 200, {"grants": [self.grant] if self.grant else []}
        raise AssertionError(f"unexpected request: {method} {path}")


def test_seed_and_verify_connection_metadata_and_project_grant(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    host = FakeHost()
    state_file = tmp_path / "state.json"

    helper.seed(host, "marker-1", state_file)
    state = json.loads(state_file.read_text(encoding="utf-8"))

    assert state["connectionId"] == "conn-1"
    assert state["connectionServiceKind"] == "inference:openai"
    assert state["connectionLabel"] == "Upgrade connection marker-1"
    assert state["connectionAccountLabel"] == "upgrade-marker-1"
    assert state["connectionGrantId"] == "grant-1"
    assert state["connectionGrantOperations"] == ["chat"]

    connection_call = next(
        call
        for call in host.calls
        if call[0] == "POST" and call[1] == "/api/connections"
    )
    payload = connection_call[2]
    assert payload == {
        "serviceKind": "inference:openai",
        "label": "Upgrade connection marker-1",
        "accountLabel": "upgrade-marker-1",
        "publicConfig": {
            "organization": "upgrade-acceptance",
            "service_tier": "flex",
        },
    }
    assert "apiKey" not in payload
    assert "secret" not in json.dumps(payload)
    grant_call = next(
        call
        for call in host.calls
        if call[0] == "PUT" and call[1].endswith("/connections/conn-1")
    )
    assert grant_call[2] == {"operations": ["chat"], "default": True}
    assert "connection metadata and project grant" in capsys.readouterr().out

    helper.verify(host, state_file)
    assert "connection metadata with project grant survived" in capsys.readouterr().out


@pytest.mark.parametrize(
    ("change", "message"),
    [
        (lambda host: setattr(host, "connection", None), "connection metadata is missing"),
        (
            lambda host: host.connection.update({"label": "changed"}),
            "connection label changed",
        ),
        (
            lambda host: host.connection.update({"status": "disabled"}),
            "connection is not active",
        ),
        (lambda host: setattr(host, "grant", None), "project connection grant is missing"),
        (
            lambda host: host.grant.update({"isDefault": False}),
            "project connection grant is no longer the default",
        ),
        (
            lambda host: host.grant.update({"operations": ["list_models"]}),
            "project connection grant operations changed",
        ),
    ],
)
def test_verify_detects_changed_or_missing_connection_data(
    tmp_path: Path,
    change: Any,
    message: str,
) -> None:
    host = FakeHost()
    state_file = tmp_path / "state.json"
    helper.seed(host, "marker-1", state_file)
    assert host.connection is not None and host.grant is not None

    change(host)

    with pytest.raises(helper.ProbeFailure, match=message):
        helper.verify(host, state_file)


def test_runtime_stub_serves_config_credential_and_health_routes() -> None:
    server = helper.create_runtime_stub_server(0, "1.1.0")
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        base = f"http://127.0.0.1:{server.server_address[1]}"
        with urllib.request.urlopen(f"{base}/v1/admin/config", timeout=5) as response:
            assert response.status == 200
            config = json.loads(response.read().decode("utf-8"))
        openai = next(
            entry
            for entry in config["integrations"]
            if entry["definition_id"] == "openai"
        )
        assert openai["enabled"] is True
        assert openai["accepts_api_key"] is True
        fields = {field["name"]: field for field in openai["public_config"]}
        assert fields["organization"]["type"] == "string"
        assert fields["service_tier"]["allowed"] == [
            "auto",
            "default",
            "flex",
            "priority",
        ]
        assert config["media_integrations"] == []
        with urllib.request.urlopen(
            f"{base}/v1/admin/connections/conn-smoke/credential", timeout=5
        ) as credential:
            status = json.loads(credential.read().decode("utf-8"))
        assert status["api_key_set"] is False
        assert status["api_key_source"] == "unset"
        with urllib.request.urlopen(f"{base}/v1/health", timeout=5) as health:
            assert json.loads(health.read().decode("utf-8"))["status"] == "ok"
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=5)
