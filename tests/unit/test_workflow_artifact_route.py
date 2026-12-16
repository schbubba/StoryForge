"""Byte staging route used by the host before a run starts."""

from __future__ import annotations

import hashlib
import os

from inference.workflow import WorkflowArtifactStore
from tests.support import LoopbackTestClient, make_app

PNG = b"\x89PNG\r\n\x1a\n" + b"brief-image"


def _stage(client: LoopbackTestClient, data: bytes, media_type: str = "image/png"):
    return client.post(
        "/v1/workflow/artifacts",
        params={"media_type": media_type},
        content=data,
        headers={"Content-Type": "application/octet-stream"},
    )


def test_the_store_route_writes_bytes_and_returns_a_relative_reference(tmp_path):
    with LoopbackTestClient(
        make_app([], artifact_root=str(tmp_path), artifact_max_bytes=1024)
    ) as client:
        response = _stage(client, PNG)

    assert response.status_code == 201, response.text
    body = response.json()
    digest = hashlib.sha256(PNG).hexdigest()
    assert body["artifact_id"] == digest
    assert body["sha256"] == digest
    assert body["media_type"] == "image/png"
    assert body["path"] == f"{digest}.png"
    assert body["byte_length"] == len(PNG)
    assert not os.path.isabs(body["path"])
    assert (tmp_path / body["path"]).read_bytes() == PNG
    assert (tmp_path / f"{digest}.json").is_file()
    stored = WorkflowArtifactStore(tmp_path).get(digest)
    assert stored.artifact_id == digest


def test_the_store_route_rejects_empty_bytes_and_bad_media_types():
    with LoopbackTestClient(make_app([])) as client:
        empty = _stage(client, b"")
        bad = _stage(client, PNG, media_type="not-a-media-type")
        missing = client.post(
            "/v1/workflow/artifacts",
            content=PNG,
            headers={"Content-Type": "application/octet-stream"},
        )

    assert empty.status_code == 400
    assert empty.json()["error"]["code"] == "invalid_request"
    assert bad.status_code == 400
    assert bad.json()["error"]["code"] == "invalid_request"
    assert missing.status_code == 422
    assert missing.json()["error"]["code"] == "invalid_request"


def test_the_read_route_returns_the_stored_bytes_and_media_type(tmp_path):
    digest = hashlib.sha256(PNG).hexdigest()
    with LoopbackTestClient(
        make_app([], artifact_root=str(tmp_path), artifact_max_bytes=1024)
    ) as client:
        staged = _stage(client, PNG)
        assert staged.status_code == 201, staged.text
        response = client.get(f"/v1/workflow/artifacts/{digest}")

    assert response.status_code == 200, response.text
    assert response.content == PNG
    assert response.headers["content-type"] == "image/png"
    assert response.headers["cache-control"] == "no-store"
    assert response.headers["etag"] == f'"{digest}"'
    assert str(tmp_path) not in response.text


def test_the_read_route_hides_missing_and_malformed_artifacts(tmp_path):
    with LoopbackTestClient(
        make_app([], artifact_root=str(tmp_path), artifact_max_bytes=1024)
    ) as client:
        missing = client.get(f"/v1/workflow/artifacts/{'0' * 64}")
        malformed = client.get("/v1/workflow/artifacts/not-a-hash")

    assert missing.status_code == 404
    assert missing.json()["error"]["code"] == "not_found"
    assert malformed.status_code == 400
    assert malformed.json()["error"]["code"] == "invalid_request"
    assert str(tmp_path) not in missing.text
    assert str(tmp_path) not in malformed.text


def test_the_read_route_reports_a_corrupt_artifact_as_a_server_error(tmp_path):
    digest = hashlib.sha256(PNG).hexdigest()
    with LoopbackTestClient(
        make_app([], artifact_root=str(tmp_path), artifact_max_bytes=1024)
    ) as client:
        staged = _stage(client, PNG)
        assert staged.status_code == 201, staged.text
        (tmp_path / f"{digest}.png").write_bytes(b"tampered")
        response = client.get(f"/v1/workflow/artifacts/{digest}")

    assert response.status_code == 500
    assert (
        response.json()["error"]["message"] == "Workflow artifact could not be read"
    )
    assert str(tmp_path) not in response.text


def test_the_store_route_uses_the_artifact_limit_not_the_json_limit(tmp_path):
    with LoopbackTestClient(
        make_app(
            [],
            artifact_root=str(tmp_path),
            max_request_bytes=16,
            artifact_max_bytes=2048,
        )
    ) as client:
        accepted = _stage(client, b"x" * 512)
        refused = _stage(client, b"x" * 2049)
        inference = client.post(
            "/v1/inference",
            json={"messages": [{"role": "user", "content": "x" * 512}]},
        )

    assert accepted.status_code == 201
    assert refused.status_code == 413
    assert refused.json()["error"]["details"]["max_bytes"] == 2048
    assert inference.status_code == 413
    assert inference.json()["error"]["details"]["max_bytes"] == 16
