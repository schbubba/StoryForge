# Vault transfer, key rotation and recovery (issue #976)

This report records the runtime vault part of the full-instance backup and
restore work. It was verified on 2026-12-23 in the
`feat/974-976-977-978-979-quality-ops` branch.

## Implemented

- `SecretVault.export_protected(passphrase, destination)` writes an owner-only,
  atomic transfer file with format `storyforge-vault-transfer`, version 1. The
  entries are encrypted with AES-256-GCM under a key derived from the passphrase
  with PBKDF2-HMAC-SHA256 and a per-export random 16-byte salt. The header
  (format, version, KDF, iterations, salt, revision, timestamp and entry count)
  is authenticated as AES-GCM associated data.
- `SecretVault.import_protected(passphrase, source, replace=False)` validates
  the transfer file and its authenticated header, rejects wrong passphrases,
  tampered fields, unknown formats or versions, malformed entries, missing
  files and KDF iteration counts below 100,000 (the exporter uses 210,000)
  before writing. It refuses to overwrite a non-empty vault unless
  `replace=True`. A clean data directory gets a new key and vault written
  atomically with owner-only permissions.
- `SecretVault.rotate_key()` generates a fresh 32-byte master key, keeps the
  old key in an owner-only `secrets/vault.key.previous` recovery file, replaces
  the key and re-encrypts the vault under the new key. If vault replacement
  fails, the current key file is restored to its original contents (or the OS
  credential store is reset to the active key); the previous-key recovery copy
  already written for the rotation remains in place. The loader tries the current key
  and falls back to the previous key after an interrupted rotation, logs a safe
  warning without secret material, and fails closed when keys are lost or files
  are corrupt.
- `SecretVault.discard_previous_key()` removes the recovery key file after an
  operator confirms the rotated vault opens.
- `python -m inference.storage.vault_cli` provides `export`, `import` and
  `rotate`. The passphrase comes from `STORYFORGE_VAULT_PASSPHRASE` or a
  regular, non-symlink `--passphrase-file` that must be owner-only on POSIX
  (group and other permission bits are refused); it is never accepted as an
  argument and never printed. Exit code 0 means success; 3 is a safe failure;
  argparse returns 2 for bad usage.

## Verification

Run on Windows with the repository virtual environment (Python 3.11.15):

```text
python -m pytest -q tests/unit/test_vault_recovery.py
8 passed, 2 skipped (Windows; the POSIX permission and symlink cases run on Linux)

python -m pytest -q tests/unit/test_secret_vault.py
28 passed, 4 skipped

python -m ruff check src/inference/storage/vault.py \
  src/inference/storage/vault_cli.py tests/unit/test_vault_recovery.py
All checks passed
```

The focused tests cover export/import round trips with multiple entries,
owner-only transfer permissions on POSIX, existing-vault refusal and explicit
replace, wrong passphrase, ciphertext/tag/header tampering, malformed and
missing files, below-floor KDF iterations, key rotation, old-key rejection,
simulated interrupted rotation recovery through the previous key, rotation
failure rollback, lost-key and corrupt-vault fail-closed behavior, CLI
export/import/rotate, no passphrase or secret in stdout or stderr, rejection of
a `--passphrase` argument, rejecting a shared or symlinked passphrase file on
POSIX, and discarding the previous key. The CLI import test on Windows also
exercised the DPAPI-protected key path through the subprocess.

## Limits and operator notes

- The passphrase minimum is 12 characters. The code enforces length, not
  entropy; operators must use a strong secret stored outside the backup.
- `secrets/vault.key.previous` is kept for recovery after rotation. Remove it
  with `vault_cli rotate --discard-previous` or `discard_previous_key()` only
  after confirming the vault opens and restarting the runtime. Until then an
  owner who can read the host can use the previous key.
- For OS credential-store keys (Keychain or Secret Service), the recovery copy
  of the previous key is stored as an owner-only fallback key file. For DPAPI
  key files the previous key is wrapped with DPAPI. Both are tied to the
  original host user/profile and are not portable across machines.
- A host full-instance backup must protect the `secrets/` files with its own
  passphrase encryption. For a restore to a different machine or user, restore
  the vault by importing a protected transfer file instead of copying an
  OS-wrapped key file.
- Losing both the current and previous key, or corrupting the vault or key
  file, fails closed. There is no recovery path without a valid key or transfer
  export.

## Documentation snippets

For `docs/install-and-upgrade.md` and the operator guide:

```bash
# Run from the runtime Python (Linux path shown; use python.exe on Windows).
# The vault lives beside inference.db in <data>/secrets/.
<runtime python> -m inference.storage.vault_cli export \
  --database <data>/inference.db --to <vault-export-file> \
  --passphrase-file <owner-only-passphrase-file>

<runtime python> -m inference.storage.vault_cli import \
  --database <new-data>/inference.db --from <vault-export-file> \
  --passphrase-file <owner-only-passphrase-file>

<runtime python> -m inference.storage.vault_cli rotate \
  --database <data>/inference.db
```

Set `STORYFORGE_VAULT_PASSPHRASE` instead of `--passphrase-file` when the
operator supplies the secret through the environment. Never put the passphrase
on the command line, in logs or in the backup archive. Keep the transfer file
owner-only and store it with the full-instance backup.
