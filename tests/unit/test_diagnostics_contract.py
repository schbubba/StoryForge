"""Shared diagnostic contract, fingerprint and redaction fixtures."""

from __future__ import annotations

import json
import re
from datetime import UTC, datetime
from pathlib import Path

import pytest
from pydantic import ValidationError

from inference.contracts.diagnostics import (
    DIAGNOSTIC_CODES,
    SAFE_DETAIL_KEYS,
    DiagnosticCategory,
    DiagnosticEvent,
    DiagnosticSeverity,
    DiagnosticSourceBoundary,
    ErrorOccurrence,
    FingerprintInputs,
    canonicalize_fingerprint,
    compute_fingerprint,
    create_event,
    new_occurrence_id,
    redact_data,
    sanitize_details,
    scrub_paths,
)
from inference.monitoring.logging import redact

ROOT = Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "schemas" / "fixtures" / "diagnostics"


def _fixture(name: str) -> dict:
    return json.loads((FIXTURES / name).read_text(encoding="utf-8"))


def _matches_type(instance: object, expected: str) -> bool:
    if expected == "object":
        return isinstance(instance, dict)
    if expected == "array":
        return isinstance(instance, list)
    if expected == "string":
        return isinstance(instance, str)
    if expected == "integer":
        return isinstance(instance, int) and not isinstance(instance, bool)
    if expected == "number":
        return isinstance(instance, (int, float)) and not isinstance(instance, bool)
    if expected == "boolean":
        return isinstance(instance, bool)
    if expected == "null":
        return instance is None
    raise AssertionError(f"unsupported schema type {expected}")


def _schema_errors(schema: dict, instance: object, node: dict) -> list[str]:
    if "$ref" in node:
        name = node["$ref"].rsplit("/", 1)[-1]
        return _schema_errors(schema, instance, schema["$defs"][name])
    errors: list[str] = []
    expected = node.get("type")
    if expected is not None:
        types = expected if isinstance(expected, list) else [expected]
        if not any(_matches_type(instance, item) for item in types):
            return [f"expected type {types}, got {type(instance).__name__}"]
    if "const" in node and instance != node["const"]:
        errors.append(f"expected const {node['const']!r}")
    if "enum" in node and instance not in node["enum"]:
        errors.append(f"value not in enum {node['enum']!r}")
    if isinstance(instance, str):
        if "minLength" in node and len(instance) < node["minLength"]:
            errors.append(f"shorter than {node['minLength']}")
        if "maxLength" in node and len(instance) > node["maxLength"]:
            errors.append(f"longer than {node['maxLength']}")
        if "pattern" in node and re.search(node["pattern"], instance) is None:
            errors.append(f"does not match {node['pattern']!r}")
    if (
        isinstance(instance, (int, float))
        and not isinstance(instance, bool)
        and "minimum" in node
        and instance < node["minimum"]
    ):
        errors.append(f"less than {node['minimum']}")
    if isinstance(instance, dict):
        for field in node.get("required", []):
            if field not in instance:
                errors.append(f"missing required property {field}")
        if "maxProperties" in node and len(instance) > node["maxProperties"]:
            errors.append(f"more than {node['maxProperties']} properties")
        property_names = node.get("propertyNames")
        if property_names is not None:
            for key in instance:
                errors.extend(_schema_errors(schema, key, property_names))
        properties = node.get("properties", {})
        for key, value in instance.items():
            if key in properties:
                errors.extend(_schema_errors(schema, value, properties[key]))
            elif "additionalProperties" in node:
                additional = node["additionalProperties"]
                if additional is False:
                    errors.append(f"unexpected property {key}")
                elif isinstance(additional, dict):
                    errors.extend(_schema_errors(schema, value, additional))
    for sub in node.get("allOf", []):
        errors.extend(_schema_errors(schema, instance, sub))
    if "if" in node and not _schema_errors(schema, instance, node["if"]):
        errors.extend(_schema_errors(schema, instance, node.get("then", {})))
    if "anyOf" in node and all(
        _schema_errors(schema, instance, sub) for sub in node["anyOf"]
    ):
        errors.append("no anyOf branch matched")
    return errors


def test_schema_and_fixtures_are_checked_in() -> None:
    schema = json.loads(
        (ROOT / "schemas" / "diagnostics.schema.json").read_text(encoding="utf-8")
    )
    assert schema["$defs"]["DiagnosticEvent"]["properties"]["schema"]["const"] == (
        "storyforge.diagnostic/v1"
    )
    assert set(
        schema["$defs"]["DiagnosticEvent"]["properties"]["details"]["propertyNames"]["enum"]
    ) == set(SAFE_DETAIL_KEYS)
    assert schema["$defs"]["ErrorOccurrence"]["properties"]["severity"]["enum"] == [
        "error",
        "warning",
    ]
    assert len(schema["anyOf"]) == 2
    assert {entry["$ref"] for entry in schema["anyOf"]} == {
        "#/$defs/DiagnosticEvent",
        "#/$defs/ErrorOccurrence",
    }
    for definition in ("DiagnosticEvent", "ErrorOccurrence"):
        assert (
            schema["$defs"][definition]["properties"]["timestamp"]["pattern"]
            == "(?:[Zz]|[+-]00:00)$"
        )
    for name in ("events.json", "fingerprints.json", "redaction.json", "codes.json"):
        assert (FIXTURES / name).is_file()


def test_checked_in_schema_accepts_valid_and_rejects_invalid_fixtures() -> None:
    schema = json.loads(
        (ROOT / "schemas" / "diagnostics.schema.json").read_text(encoding="utf-8")
    )
    events = _fixture("events.json")
    sections = (
        ("valid_events", "event", "DiagnosticEvent", True),
        ("valid_occurrences", "occurrence", "ErrorOccurrence", True),
        ("invalid_events", "event", "DiagnosticEvent", False),
        ("invalid_occurrences", "occurrence", "ErrorOccurrence", False),
    )
    for section, key, definition, valid in sections:
        target = {"$ref": f"#/$defs/{definition}"}
        for case in events[section]:
            errors = _schema_errors(schema, case[key], target)
            if valid:
                assert not errors, (section, case["name"], errors)
                assert not _schema_errors(schema, case[key], schema), (
                    "root schema",
                    section,
                    case["name"],
                )
            else:
                assert errors, (section, case["name"], "schema accepted fixture")


def test_valid_event_fixtures_parse() -> None:
    for case in _fixture("events.json")["valid_events"]:
        event = DiagnosticEvent.model_validate(case["event"])
        assert event.severity in (
            DiagnosticSeverity.ERROR,
            DiagnosticSeverity.WARNING,
            DiagnosticSeverity.DEBUG,
        )


def test_invalid_event_fixtures_are_rejected() -> None:
    for case in _fixture("events.json")["invalid_events"]:
        with pytest.raises(ValidationError):
            DiagnosticEvent.model_validate(case["event"])


def test_valid_occurrence_fixtures_parse() -> None:
    for case in _fixture("events.json")["valid_occurrences"]:
        occurrence = ErrorOccurrence.model_validate(case["occurrence"])
        assert occurrence.severity is not DiagnosticSeverity.DEBUG


def test_invalid_occurrence_fixtures_are_rejected() -> None:
    for case in _fixture("events.json")["invalid_occurrences"]:
        with pytest.raises(ValidationError):
            ErrorOccurrence.model_validate(case["occurrence"])


def test_unregistered_codes_parse_but_known_codes_stay_registered() -> None:
    event = create_event(
        severity="warning",
        category="integration",
        source_boundary="integration.catalog",
        operation="integration.load",
        message="Skipped an optional entry",
        code="thirdparty.unknown-code",
    )
    assert event.code == "thirdparty.unknown-code"
    assert event.code not in DIAGNOSTIC_CODES
    for code, category in DIAGNOSTIC_CODES.items():
        assert code
        assert isinstance(category, DiagnosticCategory)


def test_default_serialization_emits_schema_alias() -> None:
    event = DiagnosticEvent.model_validate(_fixture("events.json")["valid_events"][0]["event"])
    payload = event.model_dump(mode="json", exclude_none=True)
    assert payload["schema"] == "storyforge.diagnostic/v1"
    assert "schema_" not in payload
    parsed = json.loads(event.model_dump_json(exclude_none=True))
    assert parsed["schema"] == "storyforge.diagnostic/v1"
    assert "schema_" not in parsed
    occurrence = ErrorOccurrence.model_validate(
        _fixture("events.json")["valid_occurrences"][0]["occurrence"]
    )
    occurrence_payload = occurrence.model_dump(mode="json", exclude_none=True)
    assert occurrence_payload["schema"] == "storyforge.diagnostic/v1"
    assert "schema_" not in occurrence_payload


def test_missing_required_fields_are_rejected() -> None:
    base = _fixture("events.json")["valid_events"][0]["event"]
    for field in (
        "schema",
        "timestamp",
        "severity",
        "category",
        "source_boundary",
        "operation",
        "message",
    ):
        candidate = {key: value for key, value in base.items() if key != field}
        with pytest.raises(ValidationError):
            DiagnosticEvent.model_validate(candidate)


def test_registry_matches_the_shared_codes_fixture() -> None:
    data = _fixture("codes.json")
    assert {code: category.value for code, category in DIAGNOSTIC_CODES.items()} == data["codes"]
    for code in data["unknown_examples"]:
        assert code not in DIAGNOSTIC_CODES


def test_fixture_codes_are_registered_or_declared_unknown() -> None:
    registry = _fixture("codes.json")
    unknown = set(registry["unknown_examples"])
    events = _fixture("events.json")
    seen: set[str] = set()
    for section in ("valid_events", "invalid_events"):
        for case in events[section]:
            if code := case["event"].get("code"):
                seen.add(code)
    for section in ("valid_occurrences", "invalid_occurrences"):
        for case in events[section]:
            if code := case["occurrence"].get("code"):
                seen.add(code)
    assert seen - set(DIAGNOSTIC_CODES) <= unknown
    assert "thirdparty.unknown-code" in seen & unknown


def test_factory_redacts_and_computes_fingerprint() -> None:
    event = create_event(
        severity="error",
        category="inference",
        source_boundary="provider.adapter",
        operation="inference.chat",
        message="Provider timed out sk-secret12345678 at /home/alice/artifacts/out.png",
        code="inference.provider-timeout",
        provider_id="openai",
        integration_id="openai",
        error_family="ProviderTimeoutError",
        http_status=504,
        details={
            "http_status": 504,
            "unknown": "drop me",
            "setting": "sk-secret12345678",
            "nested": {"bad": True},
        },
        paths={"<artifact>": "/home/alice/artifacts"},
    )
    assert "sk-secret" not in event.message
    assert "<artifact>/out.png" in event.message
    assert event.details == {"http_status": 504, "setting": "***"}
    assert event.occurrence_id is not None
    assert event.occurrence_id.startswith("occ_rt_")
    assert event.fingerprint == compute_fingerprint(
        FingerprintInputs(
            category="inference",
            code="inference.provider-timeout",
            error_family="ProviderTimeoutError",
            http_status=504,
            integration_id="openai",
            operation="inference.chat",
            provider_id="openai",
            source_boundary="provider.adapter",
        )
    )
    occurrence = event.to_occurrence()
    assert isinstance(occurrence, ErrorOccurrence)
    assert occurrence.fingerprint == event.fingerprint
    assert occurrence.exception_type is None


def test_debug_events_cannot_become_durable_occurrences() -> None:
    event = create_event(
        severity="debug",
        category="host",
        source_boundary="host.api",
        operation="run.execute",
        message="Debug detail",
    )
    assert event.occurrence_id is None
    assert event.fingerprint is None
    with pytest.raises(ValueError):
        event.to_occurrence()
    occurrence = {
        "schema": "storyforge.diagnostic/v1",
        "occurrence_id": new_occurrence_id("host"),
        "timestamp": "2026-12-18T14:00:00Z",
        "severity": "debug",
        "code": "host.unhandled-exception",
        "category": "host",
        "source_boundary": "host.api",
        "operation": "run.execute",
        "message": "Debug detail",
        "fingerprint": "v1:178b32db84f8e0cead5836f0fd377930",
        "fingerprint_version": "v1",
    }
    with pytest.raises(ValidationError):
        ErrorOccurrence.model_validate(occurrence)


def test_boundary_occurrence_id_prefixes() -> None:
    assert new_occurrence_id("host").startswith("occ_host_")
    assert new_occurrence_id(source_boundary="host.conductor").startswith("occ_host_")
    assert new_occurrence_id(source_boundary=DiagnosticSourceBoundary.PROVIDER_ADAPTER).startswith(
        "occ_rt_"
    )
    with pytest.raises(ValueError):
        new_occurrence_id("Host")

    with pytest.raises(ValidationError):
        create_event(
            severity="error",
            category="host",
            source_boundary="host.api",
            operation="run.execute",
            message="Failed",
            code="host.unhandled-exception",
            trace_id="invalid trace id",
        )


def test_fingerprint_fixture_vectors_match() -> None:
    data = _fixture("fingerprints.json")
    assert data["version"] == "v1"
    for case in data["cases"]:
        inputs = FingerprintInputs(**case["input"])
        assert canonicalize_fingerprint(inputs) == case["canonical"], case["name"]
        assert compute_fingerprint(inputs) == case["fingerprint"], case["name"]


def test_shared_redaction_fixtures_match() -> None:
    data = _fixture("redaction.json")
    for case in data["text_cases"]:
        assert redact(case["input"]) == case["output"], case["name"]
    for case in data["data_cases"]:
        assert redact_data(case["input"]) == case["output"], case["name"]
    for case in data["details_cases"]:
        assert sanitize_details(case["input"]) == case["output"], case["name"]
    for case in data["path_cases"]:
        assert scrub_paths(case["input"], paths=case["roots"]) == case["output"], case["name"]


def test_event_factory_truncates_and_redacts_exception_stack() -> None:
    event = create_event(
        severity="error",
        category="runtime",
        source_boundary="workflow.runtime",
        operation="workflow.step.execute",
        message="m" * 1200,
        code="runtime.unhandled-exception",
        exception_type="RuntimeError",
        exception_stack="Traceback /home/alice/secret.txt " + ("x" * 17000),
        timestamp=datetime(2026, 12, 18, 14, 0, tzinfo=UTC),
    )
    assert len(event.message) == 1000
    assert event.message.endswith("...")
    assert event.exception is not None
    assert event.exception.stack is not None
    assert len(event.exception.stack) <= 16000
    assert "/home/alice" not in event.exception.stack
    assert "<home>" in event.exception.stack


def test_factory_unicode_lengths_and_exception_type_truncation() -> None:
    event = create_event(
        severity="error",
        category="runtime",
        source_boundary="workflow.runtime",
        operation="workflow.step.execute",
        message=("😀" * 999) + "x",
        code="runtime.unhandled-exception",
        exception_type="E" * 130,
        details={"setting": "😀" * 256},
    )
    assert len(event.message) == 1000
    assert event.exception is not None
    assert event.exception.type == "E" * 128
    assert not event.exception.type.endswith("...")
    assert event.details is not None
    assert event.details["setting"] == "😀" * 256


def test_sanitize_details_utf8_byte_limit_is_shared() -> None:
    keys = [
        "attempt",
        "count",
        "error_family",
        "http_status",
        "limit",
        "limit_name",
        "retry_after_seconds",
        "setting",
        "status_code",
        "upstream_status",
    ]
    cleaned = sanitize_details({key: "😀" * 256 for key in keys})
    assert cleaned is not None
    assert list(cleaned) == ["attempt", "count", "error_family"]
    assert (
        len(json.dumps(cleaned, separators=(",", ":"), ensure_ascii=False).encode("utf-8"))
        == 3115
    )
