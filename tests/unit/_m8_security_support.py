from __future__ import annotations

import json
from pathlib import Path

from inference.configuration.runtime import runtime_document, with_config_version
from inference.configuration.settings import ServiceSettings
from inference.main import create_app
from inference.storage.config import RuntimeConfigStore, remove_runtime_secrets
from inference.storage.database import Database
from inference.storage.keys import ApiKeyStore, ApiScope
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings


def _database(tmp_path: Path) -> Database:
    database = Database(tmp_path / "inference.db")
    database.initialize()
    return database


def _secure_settings(tmp_path: Path, **overrides) -> ServiceSettings:
    return make_settings(
        database_path=str(tmp_path / "inference.db"),
        auth_enabled=True,
        **overrides,
    )


def _auth(token: str) -> dict[str, str]:
    return {"Authorization": f"Bearer {token}"}


def _store_raw_config(database: Database, document: dict) -> None:
    """Write a legacy row directly, bypassing the store's secret stripping."""
    with database.connect() as connection:
        connection.execute(
            """
            INSERT INTO runtime_config (id, document, updated_at)
            VALUES (1, ?, '2026-01-01T00:00:00+00:00')
            ON CONFLICT (id) DO UPDATE SET
                document = excluded.document,
                updated_at = excluded.updated_at
            """,
            (json.dumps(document, separators=(",", ":"), sort_keys=True),),
        )
        connection.commit()


def _admin_client(
    tmp_path: Path, *, scopes: tuple[ApiScope, ...] = (ApiScope.ADMIN,)
) -> tuple[TestClient, str, ApiKeyStore, RuntimeConfigStore]:
    database = _database(tmp_path)
    keys = ApiKeyStore(database)
    config = RuntimeConfigStore(database)
    _, token = keys.create(name="test", scopes=scopes)
    settings = _secure_settings(tmp_path)
    config.save(
        with_config_version(remove_runtime_secrets(runtime_document(settings)))
    )
    app = create_app(
        settings,
        [MockProvider()],
        config_store=config,
        api_keys=keys,
    )
    return TestClient(app), token, keys, config
