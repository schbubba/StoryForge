"""Secret configuration paths come from settings metadata, not a manual list."""

from __future__ import annotations

from typing import Annotated

import pytest
from pydantic import BaseModel, SecretStr

from inference.configuration.settings import ServiceSettings
from inference.storage.config import (
    REDACTED_SECRET,
    SECRET_PATHS,
    derive_secret_paths,
    redact_runtime_document,
)


def test_the_shipped_paths_are_derived_from_the_settings_model() -> None:
    assert SECRET_PATHS == derive_secret_paths()
    assert SECRET_PATHS


def test_every_derived_path_redacts_its_value() -> None:
    document: dict[str, dict[str, str]] = {}
    for section, key in SECRET_PATHS:
        document.setdefault(section, {})[key] = "probe-secret"

    redacted, fields = redact_runtime_document(document)

    assert fields == [f"{section}.{key}" for section, key in SECRET_PATHS]
    for section, key in SECRET_PATHS:
        assert redacted[section][key] == REDACTED_SECRET
    assert "probe-secret" not in str(redacted)


def test_a_new_secret_typed_field_needs_no_list_edit() -> None:
    class Group(BaseModel):
        token: SecretStr | None = None
        label: str | None = None

    class Settings(BaseModel):
        group: Group
        service_name: str = "probe"

    assert derive_secret_paths(Settings) == (("group", "token"),)


def test_a_plain_string_marked_secret_is_redacted() -> None:
    class Group(BaseModel):
        key: Annotated[str | None, "secret"] = None

    class Settings(BaseModel):
        group: Group

    assert derive_secret_paths(Settings) == (("group", "key"),)

    # Redaction uses the shipped paths, so probe it with the real groups.
    redacted, fields = redact_runtime_document({"openai": {"api_key": "s3cret"}})
    assert redacted["openai"]["api_key"] == REDACTED_SECRET
    assert fields == ["openai.api_key"]
    assert "s3cret" not in str(redacted)


def test_an_unset_optional_secret_is_left_alone() -> None:
    redacted, fields = redact_runtime_document({"openai": {"api_key": None}})

    assert redacted["openai"]["api_key"] is None
    assert fields == []


def test_a_secret_below_the_document_depth_stops_the_derivation() -> None:
    class Inner(BaseModel):
        token: SecretStr

    class Group(BaseModel):
        nested: Inner

    class Settings(BaseModel):
        group: Group

    with pytest.raises(RuntimeError, match="no runtime-document path"):
        derive_secret_paths(Settings)


def test_an_optional_nested_secret_stops_the_derivation() -> None:
    class Inner(BaseModel):
        token: SecretStr

    class Group(BaseModel):
        nested: Inner | None = None

    class Settings(BaseModel):
        group: Group

    with pytest.raises(RuntimeError, match="no runtime-document path"):
        derive_secret_paths(Settings)


def test_a_secret_list_stops_the_derivation() -> None:
    class Group(BaseModel):
        tokens: list[SecretStr] = []

    class Settings(BaseModel):
        group: Group

    with pytest.raises(RuntimeError, match="no runtime-document path"):
        derive_secret_paths(Settings)


def test_the_marker_ignores_case() -> None:
    class Group(BaseModel):
        key: Annotated[str | None, "Secret"] = None

    class Settings(BaseModel):
        group: Group

    assert derive_secret_paths(Settings) == (("group", "key"),)


def test_the_shipped_settings_still_see_their_own_secret() -> None:
    settings = ServiceSettings(_env_file=None, openai={"api_key": "sk-probe"})
    document = {"openai": settings.openai.model_dump(mode="json")}

    redacted, fields = redact_runtime_document(document)

    assert redacted["openai"]["api_key"] == REDACTED_SECRET
    assert fields == ["openai.api_key"]
    assert settings.openai.api_key == "sk-probe"
