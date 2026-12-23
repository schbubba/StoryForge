"""Vault transfer, key rotation and previous-key recovery."""

from __future__ import annotations

import json
import logging
import os
import stat
import subprocess
import sys
from pathlib import Path

import pytest
from cryptography.exceptions import InvalidTag
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

from inference.storage import key_protection
from inference.storage import vault as vault_module
from inference.storage.vault import SecretVault, SecretVaultError

ROOT = Path(__file__).resolve().parents[2]
PASSPHRASE = "correct horse battery staple"


def _force_file_fallback(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(key_protection, "available_backend", lambda: None)
    monkeypatch.setattr(vault_module, "_fallback_warned", set())
    monkeypatch.setattr(vault_module, "_previous_warned", set())


def _vault(root: Path) -> SecretVault:
    return SecretVault(root / "inference.db")


def _export_file(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> tuple[SecretVault, Path]:
    _force_file_fallback(monkeypatch)
    source = _vault(tmp_path / "source")
    source.set("openai", "first-secret")
    source.set("deepgram-aura-2", "second-secret")
    transfer = tmp_path / "vault.transfer"
    source.export_protected(PASSPHRASE, transfer)
    return source, transfer


def test_export_import_round_trip_creates_owner_only_transfer(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    source, transfer = _export_file(tmp_path, monkeypatch)
    raw = transfer.read_bytes()
    assert b"first-secret" not in raw
    assert b"second-secret" not in raw
    assert b"openai" not in raw
    assert b"\"entries\"" not in raw
    assert b"correct horse" not in raw
    if os.name != "nt":
        assert stat.S_IMODE(transfer.stat().st_mode) == 0o600
        assert stat.S_IMODE(source.key_path.stat().st_mode) == 0o600
    assert list(tmp_path.glob(".*.tmp")) == []

    target = _vault(tmp_path / "target")
    revision = target.import_protected(PASSPHRASE, transfer)
    assert revision == 1
    assert target.read("openai") == "first-secret"
    assert target.read("deepgram-aura-2") == "second-secret"
    reopened = _vault(tmp_path / "target")
    assert reopened.revision == 1
    assert reopened.read("openai") == "first-secret"
    assert source.key_path.read_bytes() != target.key_path.read_bytes()

    with pytest.raises(SecretVaultError):
        source.export_protected("short", tmp_path / "weak.transfer")
    assert not (tmp_path / "weak.transfer").exists()


def test_import_refuses_existing_secrets_unless_replace_is_set(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _source, transfer = _export_file(tmp_path, monkeypatch)
    target = _vault(tmp_path / "target")
    target.set("existing", "existing-secret")
    before = target.vault_path.read_bytes()

    with pytest.raises(SecretVaultError) as refused:
        target.import_protected(PASSPHRASE, transfer)
    assert "already contains secrets" in str(refused.value)
    assert "first-secret" not in str(refused.value)
    assert target.vault_path.read_bytes() == before
    assert target.read("existing") == "existing-secret"

    revision = target.import_protected(PASSPHRASE, transfer, replace=True)
    assert revision == 2
    assert target.read("existing") is None
    assert target.read("openai") == "first-secret"
    reopened = _vault(tmp_path / "target")
    assert reopened.revision == 2
    assert reopened.read("openai") == "first-secret"


def test_import_rejects_wrong_passphrase_tampering_and_malformed_files(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _source, transfer = _export_file(tmp_path, monkeypatch)
    original = json.loads(transfer.read_text(encoding="utf-8"))

    wrong_target = _vault(tmp_path / "wrong")
    with pytest.raises(SecretVaultError) as wrong:
        wrong_target.import_protected("not the right passphrase", transfer)
    assert "passphrase is wrong or the file is corrupt" in str(wrong.value)
    assert "first-secret" not in str(wrong.value)
    assert not (tmp_path / "wrong" / "secrets").exists()

    def flipped(value: str) -> str:
        return vault_module._b64encode(
            bytes([vault_module._b64decode(value, what="field")[0] ^ 0xFF])
            + vault_module._b64decode(value, what="field")[1:]
        )

    tampers: list[tuple[str, dict[str, object]]] = [
        ("ciphertext", {**original, "ciphertext": flipped(str(original["ciphertext"]))}),
        ("tag", {**original, "tag": flipped(str(original["tag"]))}),
        ("revision", {**original, "revision": int(original["revision"]) + 1}),
        (
            "timestamp",
            {**original, "exported_at": str(original["exported_at"]) + "x"},
        ),
        ("count", {**original, "entry_count": int(original["entry_count"]) + 1}),
        ("format", {**original, "format": "other"}),
        ("version", {**original, "version": 2}),
        ("kdf", {**original, "kdf": "other"}),
        ("iterations", {**original, "iterations": True}),
        ("iterations-zero", {**original, "iterations": 0}),
        ("iterations-one", {**original, "iterations": 1}),
        (
            "iterations-below-floor",
            {
                **original,
                "iterations": vault_module.TRANSFER_MIN_ITERATIONS - 1,
            },
        ),
        ("iterations-high", {**original, "iterations": 2_000_001}),
        ("salt", {**original, "salt": "not base64!"}),
        ("nonce", {**original, "nonce": vault_module._b64encode(b"short")}),
    ]
    target_dir = tmp_path / "tampered"

    for name, document in tampers:
        path = tmp_path / f"tampered-{name}.transfer"
        path.write_text(json.dumps(document), encoding="utf-8")
        with pytest.raises(SecretVaultError) as failure:
            _vault(target_dir).import_protected(PASSPHRASE, path)
        assert "first-secret" not in str(failure.value)
        assert PASSPHRASE not in str(failure.value)
        assert not (target_dir / "secrets").exists()

    malformed = tmp_path / "malformed.transfer"
    for content in ("{not-json", "[]", "null"):
        malformed.write_text(content, encoding="utf-8")
        with pytest.raises(SecretVaultError):
            _vault(target_dir).import_protected(PASSPHRASE, malformed)
    missing = tmp_path / "missing.transfer"
    with pytest.raises(SecretVaultError) as not_found:
        _vault(target_dir).import_protected(PASSPHRASE, missing)
    assert "not found" in str(not_found.value)
    assert not (target_dir / "secrets").exists()


def test_rotate_key_reencrypts_and_previous_key_recovers_interrupted_rotation(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    vault.set("openai", "rotate-secret")
    old_vault_bytes = vault.vault_path.read_bytes()
    old_key_document = json.loads(vault.key_path.read_text(encoding="utf-8"))
    old_key_text = str(old_key_document["key"])
    old_revision = vault.revision
    assert old_key_document["protection"] == "file_fallback"

    revision = vault.rotate_key()
    assert revision == old_revision + 1
    assert vault.revision == revision
    assert vault.read("openai") == "rotate-secret"
    assert vault.vault_path.read_bytes() != old_vault_bytes
    new_key_document = json.loads(vault.key_path.read_text(encoding="utf-8"))
    assert new_key_document["key"] != old_key_text
    assert vault.previous_key_path.exists()
    previous_document = json.loads(
        vault.previous_key_path.read_text(encoding="utf-8")
    )
    assert previous_document["key"] == old_key_text
    if os.name != "nt":
        assert stat.S_IMODE(vault.previous_key_path.stat().st_mode) == 0o600

    reopened = _vault(tmp_path)
    assert reopened.revision == revision
    assert reopened.read("openai") == "rotate-secret"

    # The old key no longer decrypts the rotated vault.
    current_document = json.loads(vault.vault_path.read_text(encoding="utf-8"))
    old_key = vault_module._b64decode(old_key_text, what="key")
    with pytest.raises(InvalidTag):
        AESGCM(old_key).decrypt(
            vault_module._b64decode(current_document["nonce"], what="nonce"),
            vault_module._b64decode(current_document["ciphertext"], what="ciphertext")
            + vault_module._b64decode(current_document["tag"], what="tag"),
            vault_module._aad(
                vault_module.VAULT_FORMAT,
                vault_module.VAULT_VERSION,
                int(current_document["revision"]),
                str(current_document["updated_at"]),
            ),
        )

    # Simulate a crash after replacing the key but before replacing the vault:
    # the vault still needs the old key while the current key is already new.
    vault.vault_path.write_bytes(old_vault_bytes)
    monkeypatch.setattr(vault_module, "_previous_warned", set())
    with caplog.at_level(logging.WARNING, logger="inference.storage.vault"):
        recovered = _vault(tmp_path)
    assert recovered.revision == old_revision
    assert recovered.read("openai") == "rotate-secret"
    messages = [record.getMessage() for record in caplog.records]
    assert any("previous key" in message for message in messages)
    assert all("rotate-secret" not in message for message in messages)
    assert recovered.discard_previous_key() is True
    assert recovered.discard_previous_key() is False
    with pytest.raises(SecretVaultError) as lost:
        _vault(tmp_path)
    assert "rotate-secret" not in str(lost.value)


def test_rotation_failure_restores_the_previous_key_and_vault(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    vault.set("openai", "rollback-secret")
    old_key_file = vault.key_path.read_bytes()
    old_vault_file = vault.vault_path.read_bytes()

    def fail_write_state(*_args: object, **_kwargs: object) -> None:
        raise SecretVaultError("simulated write failure")

    monkeypatch.setattr(vault, "_write_state", fail_write_state)
    with pytest.raises(SecretVaultError):
        vault.rotate_key()
    assert vault.key_path.read_bytes() == old_key_file
    assert vault.vault_path.read_bytes() == old_vault_file
    reopened = _vault(tmp_path)
    assert reopened.read("openai") == "rollback-secret"


def test_lost_key_and_corrupt_vault_fail_closed_without_leaking(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    vault = _vault(tmp_path)
    vault.set("openai", "lost-key-secret")
    vault.key_path.unlink()
    with pytest.raises(SecretVaultError) as missing_key:
        _vault(tmp_path)
    assert "lost-key-secret" not in str(missing_key.value)

    other_root = tmp_path / "other"
    other = _vault(other_root)
    other.set("openai", "corrupt-vault-secret")
    other.rotate_key()
    other.vault_path.write_text("{corrupt", encoding="utf-8")
    with pytest.raises(SecretVaultError) as corrupt:
        _vault(other_root)
    assert "corrupt-vault-secret" not in str(corrupt.value)
    assert "previous key" not in str(corrupt.value)


def _run_cli(
    args: list[str], passphrase: str | None = None
) -> subprocess.CompletedProcess[str]:
    env = os.environ.copy()
    env["PYTHONPATH"] = str(ROOT / "src") + os.pathsep + env.get("PYTHONPATH", "")
    env.pop("STORYFORGE_VAULT_PASSPHRASE", None)
    if passphrase is not None:
        env["STORYFORGE_VAULT_PASSPHRASE"] = passphrase
    return subprocess.run(
        [sys.executable, "-m", "inference.storage.vault_cli", *args],
        cwd=ROOT,
        env=env,
        capture_output=True,
        text=True,
        check=False,
    )


def test_cli_export_import_rotate_never_prints_secrets(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    source = _vault(tmp_path / "source")
    source.set("openai", "cli-first-secret")
    source.set("lmstudio", "cli-second-secret")
    transfer = tmp_path / "cli.transfer"
    passphrase_file = tmp_path / "passphrase.txt"
    passphrase_file.write_text(PASSPHRASE + "\n", encoding="utf-8")
    if os.name != "nt":
        passphrase_file.chmod(0o600)

    exported = _run_cli(
        [
            "export",
            "--database",
            str(tmp_path / "source" / "inference.db"),
            "--to",
            str(transfer),
            "--passphrase-file",
            str(passphrase_file),
        ]
    )
    assert exported.returncode == 0, exported.stderr
    assert transfer.exists()
    combined = exported.stdout + exported.stderr
    assert PASSPHRASE not in combined
    assert "cli-first-secret" not in combined
    assert "cli-second-secret" not in combined

    target_db = tmp_path / "target" / "inference.db"
    imported = _run_cli(
        [
            "import",
            "--database",
            str(target_db),
            "--from",
            str(transfer),
        ],
        passphrase=PASSPHRASE,
    )
    assert imported.returncode == 0, imported.stderr
    combined = imported.stdout + imported.stderr
    assert PASSPHRASE not in combined
    assert "cli-first-secret" not in combined
    assert "revision 1" in imported.stdout
    restored = SecretVault(target_db)
    assert restored.read("openai") == "cli-first-secret"
    assert restored.read("lmstudio") == "cli-second-secret"

    rotated = _run_cli(
        [
            "rotate",
            "--database",
            str(target_db),
            "--discard-previous",
        ]
    )
    assert rotated.returncode == 0, rotated.stderr
    assert "revision 2" in rotated.stdout
    assert "previous key removed" in rotated.stdout
    assert not (tmp_path / "target" / "secrets" / "vault.key.previous").exists()
    assert SecretVault(target_db).read("openai") == "cli-first-secret"

    refused = _run_cli(
        [
            "import",
            "--database",
            str(tmp_path / "wrong" / "inference.db"),
            "--from",
            str(transfer),
        ],
        passphrase="wrong passphrase value",
    )
    assert refused.returncode == 3
    combined = refused.stdout + refused.stderr
    assert "wrong passphrase value" not in combined
    assert "cli-first-secret" not in combined
    assert not (tmp_path / "wrong" / "secrets").exists()

    rejected_option = _run_cli(
        [
            "export",
            "--database",
            str(tmp_path / "source" / "inference.db"),
            "--to",
            str(tmp_path / "unused.transfer"),
            "--passphrase",
            PASSPHRASE,
        ]
    )
    assert rejected_option.returncode != 0
    assert PASSPHRASE not in rejected_option.stdout + rejected_option.stderr
    assert not (tmp_path / "unused.transfer").exists()


def test_import_rejects_below_floor_kdf_iterations(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _source, transfer = _export_file(tmp_path, monkeypatch)
    original = json.loads(transfer.read_text(encoding="utf-8"))
    for iterations in (1, vault_module.TRANSFER_MIN_ITERATIONS - 1):
        path = tmp_path / f"weak-{iterations}.transfer"
        path.write_text(
            json.dumps({**original, "iterations": iterations}), encoding="utf-8"
        )
        target_dir = tmp_path / f"weak-target-{iterations}"
        with pytest.raises(SecretVaultError) as failure:
            _vault(target_dir).import_protected(PASSPHRASE, path)
        assert "invalid KDF parameters" in str(failure.value)
        assert PASSPHRASE not in str(failure.value)
        assert not (target_dir / "secrets").exists()


@pytest.mark.skipif(
    os.name == "nt", reason="POSIX file modes are not enforced on Windows"
)
def test_cli_rejects_shared_passphrase_file(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    source = _vault(tmp_path / "source")
    source.set("openai", "mode-secret")
    transfer = tmp_path / "mode.transfer"
    passphrase_file = tmp_path / "shared-passphrase.txt"
    passphrase_file.write_text(PASSPHRASE + "\n", encoding="utf-8")
    passphrase_file.chmod(0o644)

    result = _run_cli(
        [
            "export",
            "--database",
            str(tmp_path / "source" / "inference.db"),
            "--to",
            str(transfer),
            "--passphrase-file",
            str(passphrase_file),
        ]
    )
    assert result.returncode == 3
    assert "owner-only" in result.stderr
    combined = result.stdout + result.stderr
    assert PASSPHRASE not in combined
    assert "mode-secret" not in combined
    assert not transfer.exists()


def test_cli_rejects_symlinked_passphrase_file(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _force_file_fallback(monkeypatch)
    source = _vault(tmp_path / "source")
    source.set("openai", "link-secret")
    passphrase_file = tmp_path / "real-passphrase.txt"
    passphrase_file.write_text(PASSPHRASE + "\n", encoding="utf-8")
    if os.name != "nt":
        passphrase_file.chmod(0o600)
    link = tmp_path / "link-passphrase.txt"
    try:
        link.symlink_to(passphrase_file)
    except (OSError, NotImplementedError):
        pytest.skip("symbolic links are not available in this environment")
    transfer = tmp_path / "link.transfer"

    result = _run_cli(
        [
            "export",
            "--database",
            str(tmp_path / "source" / "inference.db"),
            "--to",
            str(transfer),
            "--passphrase-file",
            str(link),
        ]
    )
    assert result.returncode == 3
    assert "symbolic link" in result.stderr
    combined = result.stdout + result.stderr
    assert PASSPHRASE not in combined
    assert "link-secret" not in combined
    assert not transfer.exists()
