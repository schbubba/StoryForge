"""Encrypted secret vault, credential precedence and startup behavior."""

from __future__ import annotations

import asyncio
import json
import logging
import os
import re
import stat
import subprocess
import tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from types import SimpleNamespace

import pytest

from inference.configuration.runtime import runtime_document, with_config_version
from inference.configuration.settings import OpenAISettings
from inference.integrations import KNOWN_ADAPTERS, load_catalog, shipped_catalog
from inference.main import create_app
from inference.media import media_catalog_and_availability
from inference.media.credentials import media_credential_status
from inference.media.facts import shipped_media_catalog
from inference.media.hosted import deepgram_available, deepgram_credential
from inference.media.rest import rest_credential
from inference.providers.registration import resolve_provider_configs
from inference.services.container import ServiceContainer, build_container
from inference.services.provider_verification import provider_api_key
from inference.storage import key_protection
from inference.storage import vault as vault_module
from inference.storage.config import RuntimeConfigStore, remove_runtime_secrets
from inference.storage.credentials import CredentialResolver
from inference.storage.database import Database
from inference.storage.keys import ApiKeyStore, ApiScope
from inference.storage.vault import (
    SecretStore,
    SecretVault,
    SecretVaultError,
    open_secret_vault,
)
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings

POSIX_ONLY = pytest.mark.skipif(
    os.name == "nt", reason="file modes are enforced by the OS on POSIX only"
)
WINDOWS_ONLY = pytest.mark.skipif(
    os.name != "nt", reason="Windows DACLs are enforced by the OS on Windows only"
)


def _vault(tmp_path: Path) -> SecretVault:
    return SecretVault(tmp_path / "inference.db")


def _force_file_fallback(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(key_protection, "available_backend", lambda: None)
    monkeypatch.setattr(vault_module, "_fallback_warned", set())


def _mode(path: Path) -> int:
    return stat.S_IMODE(path.stat().st_mode)


def _dacl_aces(path: Path) -> list[list[str]]:
    with tempfile.NamedTemporaryFile(suffix=".acl", delete=False) as handle:
        dump = Path(handle.name)
    try:
        subprocess.run(
            ["icacls", str(path), "/save", str(dump)],
            capture_output=True,
            check=True,
        )
        raw = dump.read_bytes()
        for encoding in ("utf-16", "utf-8"):
            try:
                text = raw.decode(encoding)
            except UnicodeError:
                continue
            if "D:" in text:
                break
        else:
            raise AssertionError(f"no DACL in icacls output for {path}")
    finally:
        dump.unlink(missing_ok=True)
    dacl = text.rsplit("D:", 1)[1].split("S:", 1)[0]
    return [ace.split(";") for ace in re.findall(r"\(([^()]*)\)", dacl)]


def _current_windows_sid() -> str:
    completed = subprocess.run(
        ["whoami", "/user", "/fo", "csv", "/nh"],
        capture_output=True,
        text=True,
        check=True,
    )
    return completed.stdout.strip().rsplit(",", 1)[-1].strip().strip('"')


def _is_current_sid(sddl_sid: str, current_sid: str) -> bool:
    if sddl_sid == current_sid:
        return True
    return sddl_sid == "LA" and current_sid.endswith("-500")


def test_vault_round_trip_rotation_delete_and_revision(tmp_path: Path) -> None:
    vault = _vault(tmp_path)
    assert isinstance(vault, SecretStore)
    assert vault.revision == 0
    assert vault.read("openai") is None

    assert vault.set("openai", "managed-first-secret") == 1
    assert vault.revision == 1
    assert vault.read("openai") == "managed-first-secret"
    status = vault.status("openai")
    assert status.api_key_set is True
    assert status.api_key_source == "managed"
    assert status.revision == 1
    assert status.key_protection in {"os", "file_fallback"}
    assert b"managed-first-secret" not in vault.vault_path.read_bytes()
    assert vault.vault_path.exists()
    assert vault.secrets_dir.is_dir()

    reopened = _vault(tmp_path)
    assert reopened.revision == 1
    assert reopened.read("openai") == "managed-first-secret"
    assert reopened.status("openai").api_key_source == "managed"

    assert vault.set("openai", "managed-second-secret") == 2
    assert vault.read("openai") == "managed-second-secret"
    raw = vault.vault_path.read_bytes()
    assert b"managed-first-secret" not in raw
    assert b"managed-second-secret" not in raw

    assert vault.delete("openai") is True
    assert vault.revision == 3
    assert vault.read("openai") is None
    empty_status = vault.status("openai")
    assert empty_status.api_key_set is False
    assert empty_status.api_key_source == "unset"
    assert vault.delete("openai") is False
    assert vault.revision == 3

    reopened_empty = _vault(tmp_path)
    assert reopened_empty.revision == 3
    assert reopened_empty.read("openai") is None


def test_restart_detection_compares_loaded_and_stored_revision(
    tmp_path: Path,
) -> None:
    first = _vault(tmp_path)
    first.set("openai", "version-one")
    # The startup snapshot stays at 0, so an in-process write needs a restart.
    assert first.startup_revision == 0
    assert first.revision == 1
    assert first.restart_required is True

    second = _vault(tmp_path)
    assert second.startup_revision == 1
    assert second.restart_required is False
    second.set("openai", "version-two")
    assert second.restart_required is True
    assert second.status("openai").restart_required is True

    assert first.revision == 1
    assert first.stored_revision() == 2
    assert first.restart_required is True
    assert first.read("openai") == "version-one"

    restarted = _vault(tmp_path)
    assert restarted.startup_revision == 2
    assert restarted.revision == 2
    assert restarted.restart_required is False
    assert restarted.status("openai").restart_required is False
    assert restarted.read("openai") == "version-two"


def test_wrong_key_corrupt_and_tampered_vaults_fail_closed(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    vault.set("openai", "do-not-leak-this-secret")

    key_document = json.loads(vault.key_path.read_text(encoding="utf-8"))
    assert key_document["protection"] == "file_fallback"
    original_key = key_document["key"]

    # A different key must not open the vault.
    key_document["key"] = vault_module._b64encode(b"x" * 32)
    vault.key_path.write_text(json.dumps(key_document), encoding="utf-8")
    with pytest.raises(SecretVaultError) as wrong_key:
        _vault(tmp_path)
    assert "Secret vault" in str(wrong_key.value)
    assert "do-not-leak-this-secret" not in str(wrong_key.value)
    assert original_key not in str(wrong_key.value)

    # Restore the key, then tamper with the encrypted payload.
    key_document["key"] = original_key
    vault.key_path.write_text(json.dumps(key_document), encoding="utf-8")
    document = json.loads(vault.vault_path.read_text(encoding="utf-8"))
    ciphertext = vault_module._b64decode(document["ciphertext"], what="ciphertext")
    document["ciphertext"] = vault_module._b64encode(
        bytes([ciphertext[0] ^ 0xFF]) + ciphertext[1:]
    )
    vault.vault_path.write_text(json.dumps(document), encoding="utf-8")
    with pytest.raises(SecretVaultError) as tampered:
        _vault(tmp_path)
    assert "do-not-leak-this-secret" not in str(tampered.value)

    # A tampered header is covered by the AAD.
    other = SecretVault(tmp_path / "other" / "inference.db")
    other.set("openai", "another-secret")
    other_document = json.loads(other.vault_path.read_text(encoding="utf-8"))
    other_document["revision"] += 1
    other.vault_path.write_text(json.dumps(other_document), encoding="utf-8")
    with pytest.raises(SecretVaultError):
        _vault(tmp_path / "other")

    # Corrupt JSON and missing key material also fail closed.
    other.vault_path.write_text("{not-json", encoding="utf-8")
    with pytest.raises(SecretVaultError):
        _vault(tmp_path / "other")
    vault.vault_path.write_text("not-json", encoding="utf-8")
    with pytest.raises(SecretVaultError):
        _vault(tmp_path)
    fresh = SecretVault(tmp_path / "missing-key" / "inference.db")
    fresh.set("openai", "missing-key-secret")
    fresh.key_path.unlink()
    with pytest.raises(SecretVaultError):
        _vault(tmp_path / "missing-key")


def test_fallback_warning_is_once_per_vault_without_the_key(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    caplog: pytest.LogCaptureFixture,
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    with caplog.at_level(logging.WARNING, logger="inference.storage.vault"):
        vault.set("openai", "fallback-secret")
        # A second write and a fresh open must not warn again for this store.
        vault.set("lmstudio", "fallback-secret-two")
        reopened = _vault(tmp_path)
        assert reopened.read("openai") == "fallback-secret"

    warnings = [
        record.getMessage()
        for record in caplog.records
        if "fallback" in record.getMessage().lower()
    ]
    assert len(warnings) == 1
    assert str(vault.key_path) in warnings[0]
    assert all("fallback-secret" not in record.getMessage() for record in caplog.records)
    assert vault.key_protection == "file_fallback"
    assert reopened.key_protection == "file_fallback"


@WINDOWS_ONLY
def test_windows_dpapi_protects_the_key_file(tmp_path: Path) -> None:
    vault = _vault(tmp_path)
    vault.set("openai", "dpapi-secret")
    assert vault.key_protection == "os"
    key_document = json.loads(vault.key_path.read_text(encoding="utf-8"))
    assert key_document["protection"] == "dpapi"
    assert _vault(tmp_path).read("openai") == "dpapi-secret"


@POSIX_ONLY
def test_posix_vault_directory_and_files_are_owner_only(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    previous = os.umask(0o022)
    try:
        vault = _vault(tmp_path)
        vault.set("openai", "posix-secret")
    finally:
        os.umask(previous)
    assert _mode(vault.secrets_dir) == 0o700
    assert _mode(vault.vault_path) == 0o600
    assert _mode(vault.key_path) == 0o600
    assert _mode(vault.lock_path) == 0o600


@POSIX_ONLY
def test_posix_reopen_tightens_permissive_vault_files(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    vault.set("openai", "posix-secret")
    vault.secrets_dir.chmod(0o755)
    vault.vault_path.chmod(0o644)
    vault.key_path.chmod(0o644)
    vault.lock_path.chmod(0o644)

    reopened = _vault(tmp_path)
    assert reopened.read("openai") == "posix-secret"
    assert _mode(vault.secrets_dir) == 0o700
    assert _mode(vault.vault_path) == 0o600
    assert _mode(vault.key_path) == 0o600
    assert _mode(vault.lock_path) == 0o600


@POSIX_ONLY
def test_posix_orphan_key_is_validated_restricted_and_reused(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    vault.set("openai", "orphan-secret")
    vault.vault_path.unlink()
    vault.key_path.chmod(0o644)
    vault.secrets_dir.chmod(0o755)

    reopened = _vault(tmp_path)
    assert reopened.read("openai") is None
    assert reopened.key_protection == "file_fallback"
    assert _mode(vault.key_path) == 0o600
    assert _mode(vault.secrets_dir) == 0o700
    reopened.set("openai", "new-secret")
    assert _vault(tmp_path).read("openai") == "new-secret"


@WINDOWS_ONLY
def test_windows_dacl_is_owner_only_for_the_vault_directory_and_files(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    vault.set("openai", "windows-secret")
    current_sid = _current_windows_sid()
    for path in (
        vault.secrets_dir,
        vault.vault_path,
        vault.key_path,
        vault.lock_path,
    ):
        aces = _dacl_aces(path)
        assert len(aces) == 1, (path, aces)
        ace_type, flags, _rights, _object, _inherit_object, sid = aces[0]
        assert ace_type == "A", (path, aces)
        assert "ID" not in flags, (path, aces)
        assert _is_current_sid(sid, current_sid), (path, aces, current_sid)


@WINDOWS_ONLY
def test_windows_reopen_tightens_permissive_dacl(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    vault.set("openai", "windows-secret")
    for path in (vault.vault_path, vault.key_path):
        subprocess.run(
            ["icacls", str(path), "/grant", "*S-1-1-0:(R)"],
            capture_output=True,
            check=True,
        )
        assert len(_dacl_aces(path)) > 1

    reopened = _vault(tmp_path)
    assert reopened.read("openai") == "windows-secret"
    current_sid = _current_windows_sid()
    for path in (
        vault.secrets_dir,
        vault.vault_path,
        vault.key_path,
        vault.lock_path,
    ):
        aces = _dacl_aces(path)
        assert len(aces) == 1, (path, aces)
        assert _is_current_sid(aces[0][5], current_sid), (path, aces, current_sid)


@WINDOWS_ONLY
def test_windows_orphan_key_dacl_is_tightened(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    vault.set("openai", "windows-secret")
    vault.vault_path.unlink()
    subprocess.run(
        ["icacls", str(vault.key_path), "/grant", "*S-1-1-0:(R)"],
        capture_output=True,
        check=True,
    )
    assert len(_dacl_aces(vault.key_path)) > 1

    reopened = _vault(tmp_path)
    assert reopened.read("openai") is None
    assert reopened.key_protection == "file_fallback"
    assert len(_dacl_aces(vault.key_path)) == 1
    assert _is_current_sid(_dacl_aces(vault.key_path)[0][5], _current_windows_sid())


def test_orphan_corrupt_key_fails_closed(tmp_path: Path) -> None:
    secrets = tmp_path / "secrets"
    secrets.mkdir()
    (secrets / "vault.key").write_text("{corrupt", encoding="utf-8")
    with pytest.raises(SecretVaultError) as excinfo:
        _vault(tmp_path)
    assert "key file" in str(excinfo.value)


def test_delete_on_missing_vault_creates_no_files(tmp_path: Path) -> None:
    vault = _vault(tmp_path)
    assert vault.delete("openai") is False
    assert vault.revision == 0
    assert not (tmp_path / "secrets").exists()


def test_oversized_secret_is_rejected_before_replacing_the_vault(
    tmp_path: Path,
) -> None:
    vault = _vault(tmp_path)
    vault.set("openai", "kept-secret")
    before = vault.vault_path.read_bytes()

    with pytest.raises(SecretVaultError) as excinfo:
        vault.set("huge", "x" * (13 * 1024 * 1024))

    assert "size limit" in str(excinfo.value)
    assert vault.vault_path.read_bytes() == before
    reopened = _vault(tmp_path)
    assert reopened.read("openai") == "kept-secret"
    assert reopened.read("huge") is None
    assert list(vault.secrets_dir.glob("*.tmp")) == []


def test_rejected_oversized_first_write_creates_no_files(tmp_path: Path) -> None:
    vault = _vault(tmp_path)
    with pytest.raises(SecretVaultError) as excinfo:
        vault.set("huge", "x" * (13 * 1024 * 1024))
    assert "size limit" in str(excinfo.value)
    assert not (tmp_path / "secrets").exists()


def test_overlong_definition_id_is_rejected(tmp_path: Path) -> None:
    vault = _vault(tmp_path)
    with pytest.raises(ValueError):
        vault.set("a" * 129, "secret")
    with pytest.raises(ValueError):
        vault.read("a" * 129)
    assert not (tmp_path / "secrets").exists()


def test_invalid_secrets_layout_fails_closed(tmp_path: Path) -> None:
    (tmp_path / "secrets").write_text("not a directory", encoding="utf-8")
    with pytest.raises(SecretVaultError) as excinfo:
        _vault(tmp_path)
    assert "secrets path" in str(excinfo.value)


def test_dangling_vault_symlink_fails_closed(tmp_path: Path) -> None:
    secrets = tmp_path / "secrets"
    secrets.mkdir()
    target = tmp_path / "missing-target.json"
    try:
        (secrets / "vault.json").symlink_to(target)
    except OSError as exc:
        pytest.skip(f"symbolic links are unavailable on this host: {exc}")
    with pytest.raises(SecretVaultError) as excinfo:
        _vault(tmp_path)
    assert "symbolic link" in str(excinfo.value)


def test_concurrent_writes_do_not_lose_updates_or_leave_temp_files(
    tmp_path: Path,
) -> None:
    vault = _vault(tmp_path)
    vault.set("seed", "seed-secret")
    instances = [_vault(tmp_path) for _ in range(8)]

    def write(index: int) -> int:
        return instances[index].set(f"provider-{index}", f"secret-{index}")

    with ThreadPoolExecutor(max_workers=8) as pool:
        revisions = list(pool.map(write, range(8)))

    assert sorted(revisions) == list(range(2, 10))
    final = _vault(tmp_path)
    assert final.revision == 9
    for index in range(8):
        assert final.read(f"provider-{index}") == f"secret-{index}"
    assert final.read("seed") == "seed-secret"
    assert list(vault.secrets_dir.glob("*.tmp")) == []


def test_keychain_and_secret_service_keep_key_out_of_process_arguments(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    key = b"k" * 32
    encoded = key_protection.b64encode(key)
    calls: list[tuple[list[str], dict[str, object]]] = []

    def fake_run(args: list[str], **kwargs: object) -> SimpleNamespace:
        calls.append((args, kwargs))
        return SimpleNamespace(returncode=0, stdout=encoded + "\n")

    monkeypatch.setattr(key_protection.subprocess, "run", fake_run)

    keychain = key_protection.external_store("keychain")
    assert keychain.put("account", key) is True
    args, kwargs = calls[0]
    assert args == ["security", "-i"]
    assert encoded not in " ".join(args)
    assert encoded in str(kwargs["input"])
    args, _kwargs = calls[1]
    assert "find-generic-password" in args
    assert encoded not in " ".join(args)

    calls.clear()
    assert keychain.get("account") == key
    args, _kwargs = calls[-1]
    assert "find-generic-password" in args
    assert encoded not in " ".join(args)

    calls.clear()
    secret_service = key_protection.external_store("secret_service")
    assert secret_service.put("account", key) is True
    args, kwargs = calls[0]
    assert args[0:2] == ["secret-tool", "store"]
    assert encoded not in " ".join(args)
    assert encoded in str(kwargs["input"])
    args, _kwargs = calls[1]
    assert args[0:2] == ["secret-tool", "lookup"]
    assert encoded not in " ".join(args)

    calls.clear()
    assert secret_service.get("account") == key
    args, _kwargs = calls[-1]
    assert args[0:2] == ["secret-tool", "lookup"]
    assert encoded not in " ".join(args)


def test_failed_atomic_replace_keeps_the_previous_vault(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    vault = _vault(tmp_path)
    vault.set("openai", "kept-secret")
    original = vault.vault_path.read_bytes()

    def fail_replace(source: object, destination: object) -> None:
        raise OSError("replace failed")

    monkeypatch.setattr(vault_module.os, "replace", fail_replace)
    with pytest.raises(SecretVaultError):
        vault.set("openai", "lost-secret")

    assert vault.vault_path.read_bytes() == original
    assert _vault(tmp_path).read("openai") == "kept-secret"
    assert list(vault.secrets_dir.glob("*.tmp")) == []


def test_credential_precedence_managed_wins_and_removal_exposes_environment(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    caplog: pytest.LogCaptureFixture,
) -> None:
    vault = _vault(tmp_path)
    vault.set("openai", "managed-secret")
    resolver = CredentialResolver(vault)
    with caplog.at_level(logging.WARNING, logger="inference.storage.credentials"):
        managed = resolver.resolve("openai", "environment-secret")
        # A repeated resolve must not warn again for the same definition.
        resolver.resolve("openai", "environment-secret")

    assert managed.api_key == "managed-secret"
    assert managed.source == "managed"
    assert managed.ignored_environment is True
    assert resolver.status("openai", "environment-secret").api_key_source == "managed"
    warnings = [
        record.getMessage()
        for record in caplog.records
        if "environment value is ignored" in record.getMessage()
    ]
    assert len(warnings) == 1
    assert "openai" in warnings[0]
    assert "managed-secret" not in warnings[0]
    assert "environment-secret" not in warnings[0]

    vault.delete("openai")
    fallback = resolver.resolve("openai", "environment-secret")
    assert fallback.api_key == "environment-secret"
    assert fallback.source == "environment"
    assert resolver.resolve("openai", None).source == "unset"


def test_provider_resolution_prefers_vault_over_environment(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    vault = _vault(tmp_path)
    vault.set("openai", "managed-provider-secret")
    settings = make_settings(
        providers={"openai": True},
        openai=OpenAISettings(_env_file=None, base_url="https://api.openai.com/v1"),
    )
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    environ = {"INFERENCE_INTEGRATIONS_OPENAI__API_KEY": "environment-provider-secret"}

    with caplog.at_level(logging.WARNING, logger="inference.storage.credentials"):
        (config,) = [
            item
            for item in resolve_provider_configs(
                settings, catalog, environ=environ, secret_store=vault
            )
            if item.definition_id == "openai"
        ]

    assert config.api_key is not None
    assert config.api_key.get_secret_value() == "managed-provider-secret"
    assert (
        provider_api_key(
            catalog.get("inference", "openai").definition,
            settings,
            environ,
            secret_store=vault,
        )
        == "managed-provider-secret"
    )
    assert any("openai" in record.getMessage() for record in caplog.records)
    assert all("managed-provider-secret" not in record.getMessage() for record in caplog.records)


def test_media_catalog_uses_supplied_environ_for_deepgram(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    monkeypatch.delenv("DEEPGRAM_API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN", raising=False)

    engines, availability = media_catalog_and_availability(
        include_kokoro=False,
        include_ace_step=False,
        environ={"INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY": "env-deepgram"},
    )
    rows = {row.engine_id: row for row in availability}
    assert rows["deepgram-aura-2"].available is True
    assert any(engine.engine_id == "deepgram-aura-2" for engine in engines)
    assert "env-deepgram" not in str(availability)

    _engines, missing = media_catalog_and_availability(
        include_kokoro=False,
        include_ace_step=False,
        environ={},
    )
    missing_rows = {row.engine_id: row for row in missing}
    assert missing_rows["deepgram-aura-2"].available is False
    assert (
        missing_rows["deepgram-aura-2"].reason
        == "INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY is not set"
    )


def test_media_resolution_uses_the_vault_for_deepgram_and_rest(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    vault = _vault(tmp_path)
    vault.set("deepgram-aura-2", "managed-deepgram-secret")
    vault.set("openai-images", "managed-image-secret")
    monkeypatch.delenv("DEEPGRAM_API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN", raising=False)

    loaded_deepgram = shipped_media_catalog().get("media", "deepgram-aura-2")
    assert loaded_deepgram is not None
    assert deepgram_available(secret_store=vault) is True
    credential = deepgram_credential(secret_store=vault)
    assert credential.api_key == "managed-deepgram-secret"
    assert credential.source == "managed"
    status = media_credential_status(loaded_deepgram.definition, secret_store=vault)
    assert status.api_key_set is True
    assert status.api_key_source == "managed"

    loaded_rest = shipped_media_catalog().get("media", "openai-images")
    assert loaded_rest is not None
    rest = rest_credential(loaded_rest.definition, secret_store=vault)
    assert rest.api_key == "managed-image-secret"
    assert rest.source == "managed"
    assert (
        media_credential_status(loaded_rest.definition, secret_store=vault).api_key_source
        == "managed"
    )

    engines, availability = media_catalog_and_availability(
        include_kokoro=False,
        include_ace_step=False,
        secret_store=vault,
    )
    rows = {row.engine_id: row for row in availability}
    assert rows["deepgram-aura-2"].available is True
    assert any(engine.engine_id == "openai-images" for engine in engines)
    assert "managed-deepgram-secret" not in str(availability)


def test_environment_credential_warns_once_per_definition_without_value(
    caplog: pytest.LogCaptureFixture,
) -> None:
    resolver = CredentialResolver()
    with caplog.at_level(logging.WARNING, logger="inference.storage.credentials"):
        first = resolver.resolve("openai", "env-secret")
        second = resolver.resolve("openai", "env-secret")
        other = resolver.resolve("anthropic", "other-secret")
        resolver.resolve("openai", None)

    assert first.source == "environment"
    assert second.source == "environment"
    assert other.source == "environment"
    warnings = [
        record.getMessage()
        for record in caplog.records
        if "is deprecated" in record.getMessage()
    ]
    assert len(warnings) == 2
    assert any("openai" in message for message in warnings)
    assert any("anthropic" in message for message in warnings)
    assert all("env-secret" not in message for message in warnings)
    assert all("other-secret" not in message for message in warnings)


def test_deepgram_vault_wins_and_old_legacy_name_is_ignored(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    vault = _vault(tmp_path)
    vault.set("deepgram-aura-2", "managed-deepgram")
    environ = {
        "INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY": "environment-deepgram",
        "DEEPGRAM_API_KEY": "legacy-deepgram",
    }
    monkeypatch.delenv("DEEPGRAM_API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN", raising=False)
    with caplog.at_level(logging.WARNING, logger="inference.storage.credentials"):
        managed = deepgram_credential(environ=environ, secret_store=vault)
        assert managed.api_key == "managed-deepgram"
        assert managed.source == "managed"
        assert managed.ignored_environment is True

        vault.delete("deepgram-aura-2")
        fallback = deepgram_credential(
            environ=environ, secret_store=vault
        )
        assert fallback.api_key == "environment-deepgram"
        assert fallback.source == "environment"
        assert not deepgram_available(
            environ={"DEEPGRAM_API_KEY": "legacy-deepgram"}, secret_store=vault
        )
        assert (
            deepgram_credential(
                environ={"DEEPGRAM_API_KEY": "legacy-deepgram"}, secret_store=vault
            ).api_key
            is None
        )
    assert all("managed-deepgram" not in record.getMessage() for record in caplog.records)
    assert all("legacy-deepgram" not in record.getMessage() for record in caplog.records)


def test_manual_container_uses_one_credential_resolver_channel(
    tmp_path: Path,
) -> None:
    vault = _vault(tmp_path)
    vault.set("openai", "managed-container-secret")
    resolver = CredentialResolver(vault)
    container = ServiceContainer(
        settings=None,  # type: ignore[arg-type]
        providers=None,  # type: ignore[arg-type]
        discovery=None,  # type: ignore[arg-type]
        models=None,  # type: ignore[arg-type]
        capabilities=None,  # type: ignore[arg-type]
        selection=None,  # type: ignore[arg-type]
        inference=None,  # type: ignore[arg-type]
        media=None,  # type: ignore[arg-type]
        workflow=None,  # type: ignore[arg-type]
        metrics=None,  # type: ignore[arg-type]
        credential_resolver=resolver,
    )
    assert container.credential_resolver is resolver
    resolved = container.credential_resolver.resolve("openai", "environment-secret")
    assert resolved.api_key == "managed-container-secret"
    assert resolved.source == "managed"
    empty = ServiceContainer(
        settings=None,  # type: ignore[arg-type]
        providers=None,  # type: ignore[arg-type]
        discovery=None,  # type: ignore[arg-type]
        models=None,  # type: ignore[arg-type]
        capabilities=None,  # type: ignore[arg-type]
        selection=None,  # type: ignore[arg-type]
        inference=None,  # type: ignore[arg-type]
        media=None,  # type: ignore[arg-type]
        workflow=None,  # type: ignore[arg-type]
        metrics=None,  # type: ignore[arg-type]
    )
    assert empty.credential_resolver is not None
    assert empty.credential_resolver.resolve("openai", None).source == "unset"


def test_build_container_uses_the_resolver_store_over_a_separate_secret_store(
    tmp_path: Path,
) -> None:
    resolver_store = _vault(tmp_path)
    resolver_store.set("openai", "managed-resolver-secret")
    other_store = SecretVault(tmp_path / "other.db")
    resolver = CredentialResolver(resolver_store)
    container = asyncio.run(
        build_container(
            make_settings(),
            [],
            media_engines=[],
            secret_store=other_store,
            credential_resolver=resolver,
        )
    )
    assert container.credential_resolver is resolver
    assert container.secret_store is resolver_store
    assert container.secret_store is not other_store

    empty_resolver = CredentialResolver()
    empty_container = asyncio.run(
        build_container(
            make_settings(),
            [],
            media_engines=[],
            secret_store=other_store,
            credential_resolver=empty_resolver,
        )
    )
    assert empty_container.credential_resolver is empty_resolver
    assert empty_container.secret_store is None


def test_startup_fails_closed_on_corrupt_vault_without_environment_fallback(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    secrets = tmp_path / "secrets"
    secrets.mkdir()
    (secrets / "vault.json").write_text("{corrupt", encoding="utf-8")
    monkeypatch.setenv(
        "INFERENCE_INTEGRATIONS_OPENAI__API_KEY", "environment-should-not-be-used"
    )
    database_path = tmp_path / "inference.db"
    settings = make_settings(database_path=str(database_path))
    app = create_app(settings, [MockProvider()], enable_database=True)

    with pytest.raises(SecretVaultError) as excinfo:
        with TestClient(app):
            pass

    assert "Secret vault" in str(excinfo.value)
    assert "environment-should-not-be-used" not in str(excinfo.value)
    # The vault is validated before the database is opened or seeded.
    assert not database_path.exists()


def test_headless_startup_without_a_vault_creates_no_vault_files(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setenv(
        "INFERENCE_INTEGRATIONS_OPENAI__API_KEY", "headless-environment-secret"
    )
    settings = make_settings(database_path=str(tmp_path / "inference.db"))
    app = create_app(settings, [MockProvider()], enable_database=True)

    with TestClient(app) as client:
        assert client.get("/v1/health").status_code == 200

    assert not (tmp_path / "secrets").exists()
    assert open_secret_vault("") is None
    assert open_secret_vault(str(tmp_path / "inference.db")) is not None


def test_admin_media_status_reports_managed_vault_source_without_the_key(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.delenv("DEEPGRAM_API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN", raising=False)
    database = Database(tmp_path / "inference.db")
    database.initialize()
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="test", scopes=(ApiScope.ADMIN,))
    settings = make_settings(
        database_path=str(tmp_path / "inference.db"),
        auth_enabled=True,
    )
    config.save(
        with_config_version(remove_runtime_secrets(runtime_document(settings)))
    )
    vault = _vault(tmp_path)
    vault.set("deepgram-aura-2", "managed-admin-secret")
    app = create_app(
        settings,
        [MockProvider()],
        config_store=config,
        api_keys=keys,
        secret_store=vault,
    )
    headers = {"Authorization": f"Bearer {token}"}

    with TestClient(app) as client:
        body = client.get("/v1/admin/config", headers=headers).json()

    media = {entry["definition_id"]: entry for entry in body["media_integrations"]}
    assert media["deepgram-aura-2"]["api_key_set"] is True
    assert media["deepgram-aura-2"]["api_key_source"] == "managed"
    assert "managed-admin-secret" not in str(body)
    # Environment-only status helpers must not receive the managed key either.
    assert media_credential_status(
        shipped_media_catalog().get("media", "deepgram-aura-2").definition,
        environ={},
        secret_store=vault,
    ).api_key_source == "managed"

