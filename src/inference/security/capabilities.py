"""Verification of host-issued workflow connection capability tokens.

The host signs an ES256 JWT per step attempt. The runtime loads the host's
public JWK set from ``INFERENCE_CAPABILITY_PUBLIC_KEY_FILE`` at startup, checks
the signature, audience, expiry and every binding claim against the request,
and remembers accepted ``jti`` values until expiry so a token cannot be replayed.
"""

from __future__ import annotations

import base64
import binascii
import json
import math
import re
import threading
import time
from collections.abc import Callable, Mapping
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import ec, utils

from ..contracts.exceptions import ConfigurationError

CAPABILITY_AUDIENCE = "storyforge-runtime"
CAPABILITY_ALGORITHM = "ES256"
_MAX_TOKEN_LENGTH = 8192
_MAX_JTI_LENGTH = 200
_BASE64URL = re.compile(r"^[A-Za-z0-9_-]+$")


class CapabilityError(Exception):
    """A capability token was rejected before the step handler ran."""


class CapabilityKeyFileError(ConfigurationError):
    """The configured host public-key file cannot be used."""

    code = "capability_key_file_invalid"
    http_status = 500
    public_message = "The capability public-key file is missing or invalid"


@dataclass(frozen=True, slots=True)
class CapabilityClaims:
    """The verified claims of one host capability token."""

    version: int
    jti: str
    run_id: str
    step_id: str
    attempt: int
    project_id: str
    connection_id: str
    operations: tuple[str, ...]
    issued_at: float
    expires_at: float


def _b64url_decode(value: str) -> bytes:
    if not isinstance(value, str) or not value or not _BASE64URL.fullmatch(value):
        raise CapabilityError("The capability token is malformed.")
    padding = "=" * (-len(value) % 4)
    try:
        return base64.urlsafe_b64decode(value + padding)
    except (binascii.Error, ValueError) as exc:
        raise CapabilityError("The capability token is malformed.") from exc


def _decode_json_object(raw: bytes, part: str) -> dict[str, Any]:
    try:
        value = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise CapabilityError(f"The capability token {part} is malformed.") from exc
    if not isinstance(value, dict):
        raise CapabilityError(f"The capability token {part} is malformed.")
    return value


def _number(value: Any) -> float | None:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    number = float(value)
    return number if math.isfinite(number) else None


def _validate_claims(claims: Mapping[str, Any], now: float) -> CapabilityClaims:
    """Validate audience, time, version and binding claim shapes."""
    audience = claims.get("aud")
    if isinstance(audience, str):
        audience_matches = audience == CAPABILITY_AUDIENCE
    elif isinstance(audience, list):
        audience_matches = (
            all(isinstance(item, str) for item in audience)
            and CAPABILITY_AUDIENCE in audience
        )
    else:
        audience_matches = False
    if not audience_matches:
        raise CapabilityError("The capability token audience is invalid.")

    issued_at = _number(claims.get("iat"))
    expires_at = _number(claims.get("exp"))
    if issued_at is None or expires_at is None or expires_at <= issued_at:
        raise CapabilityError("The capability token timestamps are invalid.")
    if expires_at <= now:
        raise CapabilityError("The capability token is expired.")

    version = claims.get("ver")
    if isinstance(version, bool) or version != 1:
        raise CapabilityError("The capability token version is unsupported.")
    jti = claims.get("jti")
    if not isinstance(jti, str) or not jti or len(jti) > _MAX_JTI_LENGTH:
        raise CapabilityError("The capability token is missing its id.")

    claim_run = claims.get("runId")
    claim_step = claims.get("stepId")
    claim_attempt = claims.get("attempt")
    claim_project = claims.get("projectId")
    claim_connection = claims.get("connectionId")
    operations = claims.get("operations")
    if (
        not isinstance(claim_run, str)
        or not claim_run
        or not isinstance(claim_step, str)
        or not claim_step
        or isinstance(claim_attempt, bool)
        or not isinstance(claim_attempt, int)
        or claim_attempt < 1
        or not isinstance(claim_project, str)
        or not claim_project
        or not isinstance(claim_connection, str)
        or not claim_connection
        or not isinstance(operations, list)
        or not operations
        or not all(isinstance(item, str) and item for item in operations)
    ):
        raise CapabilityError("The capability token claims are malformed.")

    return CapabilityClaims(
        version=version,
        jti=jti,
        run_id=claim_run,
        step_id=claim_step,
        attempt=claim_attempt,
        project_id=claim_project,
        connection_id=claim_connection,
        operations=tuple(operations),
        issued_at=issued_at,
        expires_at=expires_at,
    )


def _public_key_from_jwk(kid: str, jwk: Any) -> ec.EllipticCurvePublicKey:
    if not isinstance(jwk, dict):
        raise CapabilityKeyFileError(
            f"The capability public-key entry '{kid}' is not a JWK object"
        )
    if jwk.get("kty") != "EC" or jwk.get("crv") != "P-256":
        raise CapabilityKeyFileError(
            f"The capability public-key entry '{kid}' is not an EC P-256 key"
        )
    alg = jwk.get("alg")
    if alg is not None and alg != CAPABILITY_ALGORITHM:
        raise CapabilityKeyFileError(
            f"The capability public-key entry '{kid}' does not use ES256"
        )
    use = jwk.get("use")
    if use is not None and use != "sig":
        raise CapabilityKeyFileError(
            f"The capability public-key entry '{kid}' is not a signing key"
        )
    x_raw = jwk.get("x")
    y_raw = jwk.get("y")
    if not isinstance(x_raw, str) or not isinstance(y_raw, str):
        raise CapabilityKeyFileError(
            f"The capability public-key entry '{kid}' is missing a coordinate"
        )
    try:
        x = _b64url_decode(x_raw)
        y = _b64url_decode(y_raw)
    except CapabilityError as exc:
        raise CapabilityKeyFileError(
            f"The capability public-key entry '{kid}' has an invalid coordinate"
        ) from exc
    if len(x) != 32 or len(y) != 32:
        raise CapabilityKeyFileError(
            f"The capability public-key entry '{kid}' has an invalid coordinate length"
        )
    try:
        numbers = ec.EllipticCurvePublicNumbers(
            int.from_bytes(x, "big"),
            int.from_bytes(y, "big"),
            ec.SECP256R1(),
        )
        return numbers.public_key()
    except ValueError as exc:
        raise CapabilityKeyFileError(
            f"The capability public-key entry '{kid}' is not a valid point"
        ) from exc


class WorkflowCapabilityVerifier:
    """Verify capability JWT signatures and bindings, with replay protection."""

    def __init__(
        self,
        keys: Mapping[str, ec.EllipticCurvePublicKey],
        *,
        clock: Callable[[], float] | None = None,
    ) -> None:
        self._keys = dict(keys)
        self._clock = clock or time.time
        self._seen: dict[str, float] = {}
        self._lock = threading.Lock()

    @property
    def configured(self) -> bool:
        return bool(self._keys)

    @property
    def key_ids(self) -> tuple[str, ...]:
        return tuple(sorted(self._keys))

    @classmethod
    def from_file(
        cls,
        path: str | Path,
        *,
        clock: Callable[[], float] | None = None,
    ) -> WorkflowCapabilityVerifier:
        file_path = Path(path).expanduser()
        try:
            raw = file_path.read_text(encoding="utf-8")
        except OSError as exc:
            raise CapabilityKeyFileError(
                "The capability public-key file could not be read",
                details={"setting": "capability_public_key_file"},
            ) from exc
        try:
            document = json.loads(raw)
        except json.JSONDecodeError as exc:
            raise CapabilityKeyFileError(
                "The capability public-key file is not valid JSON",
                details={"setting": "capability_public_key_file"},
            ) from exc

        entries: list[tuple[str, Any]] = []
        if isinstance(document, dict) and "keys" in document:
            rows = document.get("keys")
            if not isinstance(rows, list):
                raise CapabilityKeyFileError(
                    "The capability public-key file has no valid keys list",
                    details={"setting": "capability_public_key_file"},
                )
            for row in rows:
                if not isinstance(row, dict):
                    raise CapabilityKeyFileError(
                        "The capability public-key file contains an invalid key entry",
                        details={"setting": "capability_public_key_file"},
                    )
                kid = row.get("kid")
                if not isinstance(kid, str) or not kid.strip():
                    raise CapabilityKeyFileError(
                        "The capability public-key file contains a key without a kid",
                        details={"setting": "capability_public_key_file"},
                    )
                entries.append((kid.strip(), row))
        elif isinstance(document, dict) and document:
            for kid, row in document.items():
                if not isinstance(kid, str) or not kid.strip():
                    raise CapabilityKeyFileError(
                        "The capability public-key file contains an invalid key id",
                        details={"setting": "capability_public_key_file"},
                    )
                entries.append((kid.strip(), row))
        else:
            raise CapabilityKeyFileError(
                "The capability public-key file has no keys",
                details={"setting": "capability_public_key_file"},
            )

        keys: dict[str, ec.EllipticCurvePublicKey] = {}
        for kid, row in entries:
            if kid in keys:
                raise CapabilityKeyFileError(
                    f"The capability public-key file repeats key id '{kid}'",
                    details={"setting": "capability_public_key_file"},
                )
            keys[kid] = _public_key_from_jwk(kid, row)
        if not keys:
            raise CapabilityKeyFileError(
                "The capability public-key file has no keys",
                details={"setting": "capability_public_key_file"},
            )
        return cls(keys, clock=clock)

    def verify(
        self,
        token: str,
        *,
        run_id: str,
        step_id: str,
        attempt: int | None,
        project_id: str | None,
        connection_id: str | None,
        operation: str | None,
    ) -> CapabilityClaims:
        """Verify one capability token against the step request."""
        if not self.configured:
            raise CapabilityError("Capability token verification is not configured.")
        if not isinstance(token, str) or not token or len(token) > _MAX_TOKEN_LENGTH:
            raise CapabilityError("The capability token is malformed.")
        parts = token.split(".")
        if len(parts) != 3 or any(not part for part in parts):
            raise CapabilityError("The capability token is malformed.")

        self._verify_signature(parts)

        claims = _decode_json_object(_b64url_decode(parts[1]), "payload")
        now = float(self._clock())
        validated = _validate_claims(claims, now)

        if (
            validated.run_id != run_id
            or validated.step_id != step_id
            or validated.attempt != attempt
            or validated.project_id != project_id
            or validated.connection_id != connection_id
            or operation is None
            or operation not in validated.operations
        ):
            raise CapabilityError("The capability token does not match this step.")

        with self._lock:
            self._purge(now)
            if validated.jti in self._seen:
                raise CapabilityError("The capability token has already been used.")
            self._seen[validated.jti] = validated.expires_at

        return validated

    def _verify_signature(self, parts: list[str]) -> None:
        header = _decode_json_object(_b64url_decode(parts[0]), "header")
        if header.get("alg") != CAPABILITY_ALGORITHM:
            raise CapabilityError("The capability token algorithm must be ES256.")
        kid = header.get("kid")
        if not isinstance(kid, str) or not kid:
            raise CapabilityError("The capability token is missing its key id.")
        key = self._keys.get(kid)
        if key is None:
            raise CapabilityError("The capability token key id is unknown.")

        signature = _b64url_decode(parts[2])
        if len(signature) != 64:
            raise CapabilityError("The capability token signature is invalid.")
        der_signature = utils.encode_dss_signature(
            int.from_bytes(signature[:32], "big"),
            int.from_bytes(signature[32:], "big"),
        )
        signing_input = f"{parts[0]}.{parts[1]}".encode("ascii")
        try:
            key.verify(der_signature, signing_input, ec.ECDSA(hashes.SHA256()))
        except InvalidSignature as exc:
            raise CapabilityError("The capability token signature is invalid.") from exc

    def _purge(self, now: float) -> None:
        for jti, expires_at in list(self._seen.items()):
            if expires_at <= now:
                del self._seen[jti]


__all__ = [
    "CAPABILITY_ALGORITHM",
    "CAPABILITY_AUDIENCE",
    "CapabilityClaims",
    "CapabilityError",
    "CapabilityKeyFileError",
    "WorkflowCapabilityVerifier",
]
