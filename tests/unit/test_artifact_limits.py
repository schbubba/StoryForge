import asyncio
import hashlib
from concurrent.futures import ThreadPoolExecutor

import pytest

from inference.api.schemas import RuntimeConfig
from inference.configuration.settings import ServiceSettings
from inference.workflow.artifacts import ArtifactError, WorkflowArtifactStore
from inference.workflow.contracts import WorkflowStepRequest
from inference.workflow.service import WorkflowStepService


def test_the_default_limits_are_exposed_in_runtime_config():
    settings = ServiceSettings()
    config = RuntimeConfig()

    assert settings.artifact_max_bytes == 67_108_864
    assert settings.artifact_store_max_bytes == 1_073_741_824
    assert config.artifact_max_bytes == settings.artifact_max_bytes
    assert config.artifact_store_max_bytes == settings.artifact_store_max_bytes


def test_an_artifact_over_the_limit_fails_and_writes_nothing(tmp_path):
    store = WorkflowArtifactStore(tmp_path, max_bytes=5)

    with pytest.raises(ArtifactError, match="limit is 5 bytes"):
        store.put_bytes(b"123456", "text/plain")

    assert list(tmp_path.iterdir()) == []


def test_concurrent_writes_cannot_cross_the_disk_limit(tmp_path):
    store = WorkflowArtifactStore(tmp_path, max_total_bytes=1200)

    def write(value: bytes) -> bool:
        try:
            store.put_bytes(value, "text/plain")
            return True
        except ArtifactError:
            return False

    with ThreadPoolExecutor(max_workers=2) as pool:
        results = list(pool.map(write, [b"a" * 600, b"b" * 600]))

    assert results.count(True) == 1
    assert sum(path.stat().st_size for path in tmp_path.iterdir()) <= 1200


def test_a_step_reports_the_artifact_limit_and_writes_nothing(tmp_path):
    store = WorkflowArtifactStore(tmp_path, max_bytes=5)
    service = WorkflowStepService(inference=None, media=None, artifacts=store)
    request = WorkflowStepRequest(
        run_id="run_1",
        workflow_id="test",
        workflow_version="1.0.0",
        step_id="bundle",
        type_id="bundle.package",
        type_version="1.0.0",
        output_name="bundle",
        inputs={
            "documents": {
                "files": [
                    {
                        "name": "a.md",
                        "mediaType": "text/markdown",
                        "text": "123456",
                    }
                ]
            }
        },
    )

    result = asyncio.run(service.execute(request))

    assert result.status == "failed"
    assert any("limit is 5 bytes" in item for item in result.diagnostics)
    assert list(tmp_path.iterdir()) == []


def test_the_store_refuses_a_write_that_crosses_the_disk_limit(tmp_path):
    store = WorkflowArtifactStore(tmp_path, max_total_bytes=600)
    first = store.put_bytes(b"123456", "text/plain")

    with pytest.raises(ArtifactError, match="limit is 600 bytes"):
        store.put_bytes(b"abcdef", "text/plain")

    assert store.path_for(first.artifact_id).read_bytes() == b"123456"
    assert len(list(tmp_path.glob("*.tmp"))) == 0
    assert len(list(tmp_path.glob("*.json"))) == 1
    assert sum(path.stat().st_size for path in tmp_path.iterdir()) <= 600
    second_hash = hashlib.sha256(b"abcdef").hexdigest()
    assert not (tmp_path / f"{second_hash}.txt").exists()
    assert not (tmp_path / f"{second_hash}.json").exists()
