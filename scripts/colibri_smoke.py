"""Smoke-test a running Colibri ``coli serve`` instance.

The service under test is Colibri itself, not the Python inference service. The
script performs the checks an operator needs after installing or updating an
engine:

* ``GET /health``
* ``GET /v1/models`` and model selection
* ``POST /v1/chat/completions`` (non-streaming)
* ``POST /v1/chat/completions`` with ``stream: true`` (SSE)

Usage::

    .venv/Scripts/python scripts/colibri_smoke.py
    .venv/Scripts/python scripts/colibri_smoke.py --base-url http://127.0.0.1:8000
    .venv/Scripts/python scripts/colibri_smoke.py --model my-model-id

The base URL defaults to ``INFERENCE_COLIBRI_BASE_URL``, then to
``http://127.0.0.1:8000``. When ``--model`` is omitted, the first model returned
by ``/v1/models`` is used. Exit status is 0 only when every check passes.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
from typing import Any

import httpx

PROBE_TIMEOUT_SECONDS = 10.0
DEFAULT_BASE_URL = "http://127.0.0.1:8000"
UNHEALTHY_STATES = {"error", "failed", "unhealthy", "down"}


class SmokeFailure(Exception):
    """A check failed; the message is safe to print."""


def _brief(value: Any, limit: int = 200) -> str:
    text = str(value).strip().replace("\n", " ")
    return text[:limit] + ("..." if len(text) > limit else "")


def _base_url(value: str) -> str:
    root = value.strip().rstrip("/")
    if root.endswith("/v1"):
        root = root[: -len("/v1")]
    if not root.startswith(("http://", "https://")):
        raise SmokeFailure(f"base URL must start with http:// or https://: {value!r}")
    return root


def _get(client: httpx.Client, path: str, label: str) -> httpx.Response:
    try:
        return client.get(path, timeout=PROBE_TIMEOUT_SECONDS)
    except httpx.HTTPError as exc:
        raise SmokeFailure(f"{label} request failed: {exc}") from exc


def _post(
    client: httpx.Client, path: str, payload: dict[str, Any], label: str
) -> httpx.Response:
    try:
        return client.post(path, json=payload)
    except httpx.HTTPError as exc:
        raise SmokeFailure(f"{label} request failed: {exc}") from exc


def _require_success(response: httpx.Response, label: str) -> None:
    if response.status_code >= 400:
        raise SmokeFailure(
            f"{label} returned HTTP {response.status_code}: {_brief(response.text)}"
        )


def _json_object(response: httpx.Response, label: str) -> dict[str, Any]:
    try:
        parsed = response.json()
    except ValueError as exc:
        raise SmokeFailure(
            f"{label} returned HTTP {response.status_code} with non-JSON body: "
            f"{_brief(response.text)}"
        ) from exc
    if not isinstance(parsed, dict):
        raise SmokeFailure(f"{label} returned JSON that is not an object")
    return parsed


def check_health(client: httpx.Client) -> None:
    """HTTP 200 is healthy; the body is only inspected when it reports a state.

    Colibri's ``/health`` body is not a stable contract (observed versions omit
    ``status`` entirely), so requiring a particular status value would fail a
    working engine.
    """
    response = _get(client, "/health", "health")
    if response.status_code >= 400:
        hint = (
            " (the engine may still be loading; retry when it is ready)"
            if response.status_code == 503
            else ""
        )
        raise SmokeFailure(
            f"health returned HTTP {response.status_code}: "
            f"{_brief(response.text)}{hint}"
        )
    try:
        body = response.json()
    except ValueError:
        body = {}
    status = body.get("status") if isinstance(body, dict) else None
    if isinstance(status, str) and status.lower() in UNHEALTHY_STATES:
        raise SmokeFailure(f"health returned status={status!r}")
    suffix = f", status={status}" if status is not None else ""
    print(f"[ok] health: HTTP {response.status_code}{suffix}")


def check_models(client: httpx.Client, requested: str | None) -> str:
    response = _get(client, "/v1/models", "model discovery")
    _require_success(response, "model discovery")
    body = _json_object(response, "model discovery")
    data = body.get("data")
    if not isinstance(data, list) or not data:
        raise SmokeFailure("model discovery returned no models")

    models: dict[str, dict[str, Any]] = {}
    for item in data:
        if not isinstance(item, dict) or not isinstance(item.get("id"), str):
            raise SmokeFailure(f"model entry has no string id: {_brief(item)}")
        models[item["id"]] = item
    ids = list(models)

    selected = requested or ids[0]
    if selected not in models:
        raise SmokeFailure(
            f"requested model {selected!r} was not discovered; available: {', '.join(ids)}"
        )
    entry = models[selected]
    context = entry.get("context_length")
    if context is None:
        context = entry.get("max_model_len")
    suffix = f", context_length={context}" if context is not None else ""
    print(f"[ok] models: {len(ids)} discovered; using {selected}{suffix}")
    return selected


def check_inference(client: httpx.Client, model: str) -> None:
    payload = {
        "model": model,
        "messages": [{"role": "user", "content": "Reply with exactly: SMOKE_OK"}],
        "max_tokens": 64,
        "temperature": 0,
    }
    response = _post(client, "/v1/chat/completions", payload, "inference")
    _require_success(response, "inference")
    body = _json_object(response, "inference")
    choices = body.get("choices")
    if not isinstance(choices, list) or not choices or not isinstance(choices[0], dict):
        raise SmokeFailure("inference returned no choices")
    message = choices[0].get("message")
    content = message.get("content") if isinstance(message, dict) else None
    if not isinstance(content, str) or not content.strip():
        raise SmokeFailure("inference returned an empty message")
    usage = body.get("usage")
    tokens = usage.get("completion_tokens") if isinstance(usage, dict) else None
    print(f"[ok] inference: {_brief(content)} (completion_tokens={tokens})")


def check_streaming(client: httpx.Client, model: str) -> None:
    """Require delta content and a clean close.

    ``[DONE]`` is reported but not required: the Colibri provider ends the
    stream when the server closes it, so a missing terminator is not a failure.
    """
    payload = {
        "model": model,
        "messages": [{"role": "user", "content": "Reply with exactly: STREAM_OK"}],
        "max_tokens": 64,
        "temperature": 0,
        "stream": True,
    }
    content_parts: list[str] = []
    frames = 0
    done = False
    try:
        with client.stream("POST", "/v1/chat/completions", json=payload) as response:
            if response.status_code >= 400:
                response.read()
                raise SmokeFailure(
                    f"streaming returned HTTP {response.status_code}: "
                    f"{_brief(response.text)}"
                )
            for raw_line in response.iter_lines():
                line = raw_line.strip()
                if not line.startswith("data:"):
                    continue
                data = line[len("data:") :].strip()
                if data == "[DONE]":
                    done = True
                    break
                if not data:
                    continue
                frames += 1
                try:
                    frame = json.loads(data)
                except json.JSONDecodeError as exc:
                    raise SmokeFailure(
                        f"streaming returned malformed SSE: {_brief(data)}"
                    ) from exc
                if not isinstance(frame, dict):
                    continue
                if frame.get("error"):
                    raise SmokeFailure(
                        f"streaming reported an error frame: {_brief(frame['error'])}"
                    )
                choices = frame.get("choices")
                if not isinstance(choices, list) or not choices:
                    continue
                choice = choices[0] if isinstance(choices[0], dict) else {}
                delta = choice.get("delta")
                text = delta.get("content") if isinstance(delta, dict) else None
                if isinstance(text, str):
                    content_parts.append(text)
    except httpx.HTTPError as exc:
        raise SmokeFailure(f"streaming request failed: {exc}") from exc

    output = "".join(content_parts).strip()
    if not frames:
        raise SmokeFailure("streaming returned no SSE data frames")
    if not output:
        raise SmokeFailure("streaming returned no delta content")
    terminator = "with [DONE]" if done else "without [DONE]"
    print(f"[ok] streaming: {frames} frames {terminator}, output={_brief(output)}")


def run(args: argparse.Namespace) -> None:
    if args.timeout <= 0:
        raise SmokeFailure("--timeout must be positive")
    base_url = _base_url(args.base_url)
    headers = {"Accept": "application/json", "User-Agent": "python-inference/0.1"}
    api_key = args.api_key or os.environ.get("INFERENCE_COLIBRI_API_KEY")
    if api_key:
        headers["Authorization"] = f"Bearer {api_key}"

    with httpx.Client(
        base_url=base_url,
        headers=headers,
        timeout=httpx.Timeout(args.timeout, connect=5.0),
        follow_redirects=False,
    ) as client:
        print(f"Colibri smoke test: {base_url}")
        check_health(client)
        model = check_models(client, args.model)
        check_inference(client, model)
        check_streaming(client, model)
    print("Colibri smoke test passed")


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--base-url",
        default=os.environ.get("INFERENCE_COLIBRI_BASE_URL", DEFAULT_BASE_URL),
        help=(
            "Colibri root URL "
            f"(default: INFERENCE_COLIBRI_BASE_URL or {DEFAULT_BASE_URL})"
        ),
    )
    parser.add_argument(
        "--model",
        help="model id to test (default: first model returned by /v1/models)",
    )
    parser.add_argument(
        "--api-key",
        help="Bearer token (default: INFERENCE_COLIBRI_API_KEY)",
    )
    parser.add_argument(
        "--timeout",
        type=float,
        default=300.0,
        help="inference/stream timeout in seconds (default: 300)",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    try:
        run(args)
    except SmokeFailure as exc:
        print(f"Colibri smoke test failed: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
