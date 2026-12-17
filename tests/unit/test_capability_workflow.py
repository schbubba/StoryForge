"""Capability token verification and workflow connection enforcement."""

from __future__ import annotations

import asyncio
import base64
import json
import time
from pathlib import Path
from typing import Any

import pytest
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import ec, utils

from inference.contracts.models import FinishReason, Usage
from inference.contracts.responses import InferenceOutput, InferenceResponse
from inference.integrations import KNOWN_ADAPTERS, load_catalog, shipped_catalog
from inference.providers.registration import resolve_provider_configs
from inference.security.capabilities import (
    CapabilityError,
    CapabilityKeyFileError,
    WorkflowCapabilityVerifier,
)
from inference.services.container import build_container
from inference.storage.credentials import (
    ActiveConnectionCredential,
    ConnectionCredentialMismatchError,
    current_connection_credential,
    reset_active_connection_credential,
    set_active_connection_credential,
)
from inference.storage.vault import SecretVaultError
from inference.workflow import WorkflowArtifactStore, WorkflowStepRequest
from inference.workflow.service import WorkflowStepService
from tests.support import make_settings


def _b64(value: bytes) -> str:
    return base64.urlsafe_b64encode(value).rstrip(b"=").decode("ascii")


def _keys():
    private = ec.generate_private_key(ec.SECP256R1())
    numbers = private.public_key().public_numbers()
    x = numbers.x.to_bytes(32, "big")
    y = numbers.y.to_bytes(32, "big")
    jwk = {
        "kid": "kid-one",
        "kty": "EC",
        "crv": "P-256",
        "x": _b64(x),
        "y": _b64(y),
        "alg": "ES256",
        "use": "sig",
    }
    return private, jwk


def _token(
    private,
    *,
    kid: str = "kid-one",
    claims: dict[str, Any] | None = None,
    header: dict[str, Any] | None = None,
) -> str:
    now = int(time.time())
    body = {
        "ver": 1,
        "jti": "cap_test_one",
        "runId": "run-one",
        "stepId": "step-one",
        "attempt": 1,
        "projectId": "project-one",
        "connectionId": "conn-one",
        "operations": ["chat"],
        "iat": now - 5,
        "exp": now + 60,
        "aud": "storyforge-runtime",
    }
    body.update(claims or {})
    head = {"alg": "ES256", "kid": kid, "typ": "JWT"}
    head.update(header or {})
    signing_input = (
        f"{_b64(json.dumps(head).encode())}.{_b64(json.dumps(body).encode())}"
    )
    der = private.sign(signing_input.encode(), ec.ECDSA(hashes.SHA256()))
    r, s = utils.decode_dss_signature(der)
    signature = r.to_bytes(32, "big") + s.to_bytes(32, "big")
    return f"{signing_input}.{_b64(signature)}"


def _write_keys(path: Path, jwk: dict[str, Any], *, mapping: bool = False) -> Path:
    document = {jwk["kid"]: jwk} if mapping else {"keys": [jwk]}
    path.write_text(json.dumps(document), encoding="utf-8")
    return path


def _request(token: str | None, *, connection_id: str | None = "conn-one"):
    kwargs: dict[str, Any] = {}
    if token is not None:
        kwargs = {
            "service_kind": "inference:openai",
            "operation": "chat",
            "connection_id": connection_id,
            "capability_token": token,
            "attempt": 1,
            "project_id": "project-one",
        }
    return WorkflowStepRequest(
        run_id="run-one",
        workflow_id="workflow-one",
        workflow_version="1.0.0",
        step_id="step-one",
        type_id="text.generate",
        type_version="1.0.0",
        configuration={"template": "Hello {{name}}", "format": "text"},
        inputs={"name": "world"},
        output_name="text",
        service_kind=kwargs.get("service_kind"),
        operation=kwargs.get("operation"),
        connection_id=kwargs.get("connection_id"),
        capability_token=kwargs.get("capability_token"),
        attempt=kwargs.get("attempt"),
        project_id=kwargs.get("project_id"),
    )


def _response() -> InferenceResponse:
    return InferenceResponse(
        request_id="req_test",
        provider_id="openai",
        model_id="model-one",
        output=InferenceOutput(text="done"),
        finish_reason=FinishReason.STOP,
        usage=Usage(),
    )


class _Inference:
    def __init__(self) -> None:
        self.calls: list[str | None] = []

    async def infer(self, request):
        active = current_connection_credential()
        self.calls.append(active.api_key if active is not None else None)
        return _response()


class _Store:
    def __init__(self, secret: str | None = "vault-key") -> None:
        self.secret = secret
        self.reads: list[str] = []
        self.revision = 1

    def stored_revision(self) -> int:
        return self.revision

    def read(self, secret_ref: str) -> str | None:
        self.reads.append(secret_ref)
        return self.secret


class _BrokenStore(_Store):
    def stored_revision(self) -> int:
        raise SecretVaultError("Secret vault 'C:/private/vault.json': unreadable")


def _service(tmp_path, *, store=None, verifier=None):
    inference = _Inference()
    service = WorkflowStepService(
        inference=inference,
        media=None,
        artifacts=WorkflowArtifactStore(tmp_path),
        secret_store=store,
        capabilities=verifier,
    )
    return service, inference


def test_verifier_accepts_jwks_and_map_keys(tmp_path) -> None:
    private, jwk = _keys()
    token = _token(private)
    for mapping in (False, True):
        path = _write_keys(tmp_path / f"keys-{mapping}.json", jwk, mapping=mapping)
        verifier = WorkflowCapabilityVerifier.from_file(path)
        claims = verifier.verify(
            token,
            run_id="run-one",
            step_id="step-one",
            attempt=1,
            project_id="project-one",
            connection_id="conn-one",
            operation="chat",
        )
        assert claims.connection_id == "conn-one"
        assert claims.operations == ("chat",)


def test_verifier_rejects_bad_signature_claims_expiry_audience_and_kid(tmp_path) -> None:
    private, jwk = _keys()
    other, _ = _keys()
    verifier = WorkflowCapabilityVerifier.from_file(
        _write_keys(tmp_path / "keys.json", jwk)
    )
    good = _token(private)
    wrong_claims = [
        _token(private, claims={"jti": "cap_jti_two", "runId": "other"}),
        _token(private, claims={"jti": "cap_jti_three", "stepId": "other"}),
        _token(private, claims={"jti": "cap_jti_four", "attempt": 2}),
        _token(private, claims={"jti": "cap_jti_five", "projectId": "other"}),
        _token(private, claims={"jti": "cap_jti_six", "connectionId": "conn-two"}),
        _token(private, claims={"jti": "cap_jti_seven", "operations": ["generate"]}),
        _token(private, claims={"jti": "cap_jti_eight", "aud": "other"}),
        _token(
            private,
            claims={
                "jti": "cap_jti_nine",
                "iat": int(time.time()) - 120,
                "exp": int(time.time()) - 60,
            },
        ),
        _token(other, claims={"jti": "cap_jti_ten"}),
        _token(private, kid="unknown", claims={"jti": "cap_jti_eleven"}),
        good[:-2] + "AA",
    ]
    for token in wrong_claims:
        with pytest.raises(CapabilityError):
            verifier.verify(
                token,
                run_id="run-one",
                step_id="step-one",
                attempt=1,
                project_id="project-one",
                connection_id="conn-one",
                operation="chat",
            )

    verifier.verify(
        good,
        run_id="run-one",
        step_id="step-one",
        attempt=1,
        project_id="project-one",
        connection_id="conn-one",
        operation="chat",
    )
    with pytest.raises(CapabilityError, match="already been used"):
        verifier.verify(
            good,
            run_id="run-one",
            step_id="step-one",
            attempt=1,
            project_id="project-one",
            connection_id="conn-one",
            operation="chat",
        )


def test_invalid_or_missing_key_file_fails_startup(tmp_path) -> None:
    with pytest.raises(CapabilityKeyFileError):
        WorkflowCapabilityVerifier.from_file(tmp_path / "missing.json")
    (tmp_path / "bad.json").write_text("{}", encoding="utf-8")
    with pytest.raises(CapabilityKeyFileError):
        WorkflowCapabilityVerifier.from_file(tmp_path / "bad.json")

    settings = make_settings(
        artifact_root=str(tmp_path / "artifacts"),
        capability_public_key_file=str(tmp_path / "missing.json"),
    )
    with pytest.raises(CapabilityKeyFileError):
        asyncio.run(build_container(settings, []))


def test_step_uses_vault_secret_for_user_connection(tmp_path) -> None:
    private, jwk = _keys()
    verifier = WorkflowCapabilityVerifier.from_file(
        _write_keys(tmp_path / "keys.json", jwk)
    )
    store = _Store()
    service, inference = _service(tmp_path, store=store, verifier=verifier)
    result = asyncio.run(service.execute(_request(_token(private))))
    assert result.status == "succeeded", result.diagnostics
    assert inference.calls == ["vault-key"]
    assert store.reads == ["connection-conn-one"]


def test_step_default_connection_uses_installation_path_and_skips_vault(tmp_path) -> None:
    private, jwk = _keys()
    verifier = WorkflowCapabilityVerifier.from_file(
        _write_keys(tmp_path / "keys.json", jwk)
    )
    store = _Store(secret="must-not-be-used")
    service, inference = _service(tmp_path, store=store, verifier=verifier)
    token = _token(
        private,
        claims={"jti": "cap_default", "connectionId": "default-inference-openai"},
    )
    result = asyncio.run(
        service.execute(_request(token, connection_id="default-inference-openai"))
    )
    assert result.status == "succeeded", result.diagnostics
    assert inference.calls == [None]
    assert store.reads == []


def test_step_refuses_missing_secret_and_missing_verifier(tmp_path) -> None:
    private, jwk = _keys()
    verifier = WorkflowCapabilityVerifier.from_file(
        _write_keys(tmp_path / "keys.json", jwk)
    )
    service, inference = _service(
        tmp_path, store=_Store(secret=None), verifier=verifier
    )
    missing = asyncio.run(service.execute(_request(_token(private))))
    assert missing.status == "failed"
    assert "connection_secret_missing" in missing.diagnostics[0]
    assert inference.calls == []

    bare, bare_inference = _service(tmp_path)
    refused = asyncio.run(bare.execute(_request(_token(private))))
    assert refused.status == "failed"
    assert "not configured" in refused.diagnostics[0]
    assert bare_inference.calls == []


def test_step_refuses_replay_and_does_not_fall_back(tmp_path) -> None:
    private, jwk = _keys()
    verifier = WorkflowCapabilityVerifier.from_file(
        _write_keys(tmp_path / "keys.json", jwk)
    )
    service, inference = _service(tmp_path, store=_Store(), verifier=verifier)
    token = _token(private)
    first = asyncio.run(service.execute(_request(token)))
    second = asyncio.run(service.execute(_request(token)))
    assert first.status == "succeeded"
    assert second.status == "failed"
    assert "already been used" in second.diagnostics[0]
    assert inference.calls == ["vault-key"]


def test_hosted_provider_starts_for_user_connection_without_installation_key(
    tmp_path,
) -> None:
    settings = make_settings(
        providers={"openai": True},
        capability_public_key_file=str(tmp_path / "keys.json"),
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    configs = resolve_provider_configs(
        settings,
        catalog,
        environ={},
        secret_store=_Store(secret=None),
    )
    config = next(item for item in configs if item.definition_id == "openai")
    assert config.enabled is True
    assert config.api_key is None
    assert config.credential_provider is not None

    token = set_active_connection_credential(
        ActiveConnectionCredential(
            service_kind="inference:openai",
            connection_id="conn-one",
            operation="chat",
            api_key="user-vault-key",
        )
    )
    try:
        assert config.credential_provider() == "user-vault-key"
    finally:
        reset_active_connection_credential(token)

    wrong = set_active_connection_credential(
        ActiveConnectionCredential(
            service_kind="inference:other",
            connection_id="conn-two",
            operation="chat",
            api_key="wrong-key",
        )
    )
    try:
        with pytest.raises(ConnectionCredentialMismatchError):
            config.credential_provider()
    finally:
        reset_active_connection_credential(wrong)


def test_unavailable_vault_returns_stable_code_without_leaking_path(tmp_path) -> None:
    private, jwk = _keys()
    verifier = WorkflowCapabilityVerifier.from_file(
        _write_keys(tmp_path / "keys.json", jwk)
    )
    service, inference = _service(tmp_path, store=_BrokenStore(), verifier=verifier)
    result = asyncio.run(service.execute(_request(_token(private))))
    assert result.status == "failed"
    assert "connection_secret_unavailable" in result.diagnostics[0]
    assert "C:/private" not in result.model_dump_json()
    assert "vault-key" not in result.model_dump_json()
    assert inference.calls == []


def test_missing_vault_secret_returns_stable_code(tmp_path) -> None:
    private, jwk = _keys()
    verifier = WorkflowCapabilityVerifier.from_file(
        _write_keys(tmp_path / "keys.json", jwk)
    )
    service, inference = _service(
        tmp_path, store=_Store(secret=None), verifier=verifier
    )
    result = asyncio.run(service.execute(_request(_token(private))))
    assert result.status == "failed"
    assert "connection_secret_missing" in result.diagnostics[0]
    assert inference.calls == []


def test_step_result_never_contains_vault_secret(tmp_path) -> None:
    private, jwk = _keys()
    verifier = WorkflowCapabilityVerifier.from_file(
        _write_keys(tmp_path / "keys.json", jwk)
    )
    secret = "super-secret-vault-value"
    service, inference = _service(tmp_path, store=_Store(secret=secret), verifier=verifier)
    result = asyncio.run(service.execute(_request(_token(private))))
    assert result.status == "succeeded"
    assert inference.calls == [secret]
    assert secret not in result.model_dump_json()
    assert secret not in repr(result)


def test_service_step_without_capability_token_is_rejected() -> None:
    with pytest.raises(ValueError, match="requires a capability token"):
        WorkflowStepRequest(
            run_id="run-one",
            workflow_id="workflow-one",
            workflow_version="1.0.0",
            step_id="step-one",
            type_id="text.generate",
            type_version="1.0.0",
            configuration={"instruction": "Write", "template": "Hi", "format": "text"},
            inputs={"request": {"title": "T"}},
            output_name="text",
            service_kind="inference:openai",
            operation="chat",
        )
