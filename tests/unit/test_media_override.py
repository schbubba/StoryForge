"""Media registration reads the merged catalog, so an override is used."""

from __future__ import annotations

from pathlib import Path

import yaml

from inference.integrations import KNOWN_ADAPTERS, load_catalog, shipped_catalog
from inference.media import media_catalog_and_availability


def _override(tmp_path: Path, change) -> None:
    source = shipped_catalog() / "media" / "fake-image" / "integration.yaml"
    document = yaml.safe_load(source.read_text(encoding="utf-8"))
    change(document)
    target = tmp_path / "media" / "fake-image"
    target.mkdir(parents=True)
    (target / "integration.yaml").write_text(
        yaml.safe_dump(document), encoding="utf-8"
    )


def test_a_media_override_reaches_the_engine(tmp_path: Path) -> None:
    _override(tmp_path, lambda document: document.update(name="Overridden still"))

    catalog = load_catalog(shipped_catalog(), tmp_path, adapters=KNOWN_ADAPTERS)
    engines, availability = media_catalog_and_availability(catalog=catalog)
    engine = next(item for item in engines if item.engine_id == "fake-image")

    assert engine.display_name == "Overridden still"
    assert next(
        row for row in availability if row.engine_id == "fake-image"
    ).available


def test_a_media_override_cannot_add_a_capability(tmp_path: Path) -> None:
    _override(
        tmp_path,
        lambda document: document["media"].update(
            capabilities=["fake", "deterministic", "4k"]
        ),
    )

    catalog = load_catalog(shipped_catalog(), tmp_path, adapters=KNOWN_ADAPTERS)
    engines, availability = media_catalog_and_availability(catalog=catalog)

    assert "fake-image" not in {engine.engine_id for engine in engines}
    row = next(row for row in availability if row.engine_id == "fake-image")
    assert row.available is False
    assert "4k" in row.reason
