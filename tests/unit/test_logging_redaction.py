"""Credentials in ``extra`` fields must not reach a JSON log.

``JsonFormatter`` copies every non-reserved record attribute. The message and
exception were redacted, but an ``extra`` field such as ``{"api_key": ...}`` was
written verbatim, so a provider key could land in a log collector unchanged.
"""

from __future__ import annotations

import json
import logging

import pytest

from inference.monitoring.logging import (
    JsonFormatter,
    PlainFormatter,
    bind_log_context,
    clear_log_context,
)


def _record(message: str = "provider failed", **extra: object) -> logging.LogRecord:
    record = logging.LogRecord(
        "inference.test", logging.INFO, __file__, 1, message, None, None
    )
    for key, value in extra.items():
        setattr(record, key, value)
    return record


def test_json_extra_credential_fields_are_redacted() -> None:
    payload = json.loads(
        JsonFormatter().format(
            _record(api_key="sk-proj-ABC123", provider="openai", attempts=2)
        )
    )

    assert payload["api_key"] == "***"
    assert payload["provider"] == "openai"
    assert payload["attempts"] == 2


@pytest.mark.parametrize(
    "name",
    [
        "api_key",
        "access-token",
        "client_secret",
        "provider.key",
        "key",
        "password",
        "authToken",
        "accessKey",
        "clientSecret",
    ],
)
def test_json_credential_name_families_are_redacted(name: str) -> None:
    payload = json.loads(JsonFormatter().format(_record(**{name: "opaque-value"})))

    assert payload[name] == "***"


@pytest.mark.parametrize(
    "name",
    ["tokens", "prompt_tokens", "completion_tokens", "max_tokens", "token_count"],
)
def test_json_token_metrics_are_preserved(name: str) -> None:
    payload = json.loads(JsonFormatter().format(_record(**{name: 42})))

    assert payload[name] == 42


@pytest.mark.parametrize(
    "name", ["keyboard", "monkey", "max_tokens", "token_count"]
)
def test_json_harmless_names_are_preserved(name: str) -> None:
    payload = json.loads(JsonFormatter().format(_record(**{name: "value"})))

    assert payload[name] == "value"


def test_json_nested_containers_are_redacted() -> None:
    payload = json.loads(
        JsonFormatter().format(
            _record(
                request={
                    "headers": [
                        {"authorization": "Bearer abc123"},
                        {"accept": "application/json"},
                    ]
                }
            )
        )
    )

    assert payload["request"]["headers"][0]["authorization"] == "***"
    assert payload["request"]["headers"][1]["accept"] == "application/json"


def test_json_string_values_use_the_text_patterns() -> None:
    payload = json.loads(
        JsonFormatter().format(_record(detail="provider said api_key=abc123"))
    )

    assert payload["detail"] == "provider said api_key=***"


@pytest.mark.parametrize(
    "key",
    [
        "sk-proj-ABC123",
        "AIzaSyA1234567890abcdefghijklmnopqrstuv",
        "gsk_abcdefghijklmnopqrstuvwx",
        "xai-abcdefghijklmnopqrstuvwx",
    ],
)
def test_json_redacts_a_bare_provider_key(key: str) -> None:
    payload = json.loads(
        JsonFormatter().format(_record(detail=f"failed with {key}"))
    )

    assert payload["detail"] == "failed with ***"


def test_plain_formatter_still_redacts_the_message() -> None:
    line = PlainFormatter("%(message)s").format(
        _record("provider said token=abc123")
    )

    assert "abc123" not in line
    assert "token=***" in line


def test_plain_formatter_redacts_context_fields() -> None:
    context = bind_log_context(provider_key="opaque-value", tokens=42)
    try:
        line = PlainFormatter("%(message)s").format(_record("started"))
    finally:
        clear_log_context(context)

    assert "provider_key=***" in line
    assert "tokens=42" in line
