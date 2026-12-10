"""Check that every definition README agrees with its YAML.

    python scripts/check_integration_docs.py

Design §3 in ``docs/design/declarative-integrations.md``: the YAML is the
machine record and the README is the human record, so CI reads both. This check
compares capability ids, setting names, secret flags and unsupported features.
``tests/unit/test_integration_docs.py`` runs it over the shipped tree, so the
``Python tests`` gate fails when the two disagree.

The README format is the one the shipped definitions use:

- a settings table whose header starts with ``Setting`` and has a ``Secret``
  column;
- a capability table whose header starts with ``Capability``, and a
  ``Capabilities:`` line that repeats the same ids;
- a section headed "What it does not support" that names each unsupported
  feature in backticks.

A table row and the ``Capabilities:`` line name their id in backticks, so the
match is exact and prose cannot satisfy it by accident.
"""

from __future__ import annotations

import re
import sys
from collections.abc import Iterator
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "src"))

from inference.integrations import (  # noqa: E402
    DEFINITION_FILE_NAME,
    KNOWN_ADAPTERS,
    IntegrationLoadError,
    LoadedIntegration,
    load_file,
)

README_FILE_NAME = "README.md"
BACKTICK = re.compile(r"`([^`]+)`")
SEPARATOR = re.compile(r":?-{3,}:?")


def _cells(line: str) -> list[str] | None:
    """Return one Markdown table row's cells, or None for a line that is not one."""
    stripped = line.strip()
    if not stripped.startswith("|"):
        return None
    inner = stripped[1:-1] if stripped.endswith("|") else stripped[1:]
    return [cell.strip() for cell in inner.split("|")]


def _tables(lines: list[str]) -> Iterator[tuple[list[str], list[list[str]]]]:
    """Yield each table's header and body rows."""
    index = 0
    while index + 1 < len(lines):
        header = _cells(lines[index])
        separator = _cells(lines[index + 1])
        if (
            header is None
            or separator is None
            or not all(SEPARATOR.fullmatch(cell) for cell in separator)
        ):
            index += 1
            continue
        rows: list[list[str]] = []
        index += 2
        while index < len(lines):
            row = _cells(lines[index])
            if row is None:
                break
            rows.append(row)
            index += 1
        yield header, rows


def _table(lines: list[str], first: str) -> tuple[list[str], list[list[str]]] | None:
    """Return the first table whose header starts with ``first``."""
    for header, rows in _tables(lines):
        if header[0].lower() == first.lower():
            return header, rows
    return None


def _section(lines: list[str], needle: str) -> list[str] | None:
    """Return the body of the first heading that contains ``needle``."""
    start = None
    for index, line in enumerate(lines):
        if line.startswith("#") and needle in line.lower():
            start = index + 1
            break
    if start is None:
        return None
    end = len(lines)
    for index in range(start, len(lines)):
        if lines[index].startswith("#"):
            end = index
            break
    return lines[start:end]


def _named(cell: str) -> str | None:
    """Return the one backticked id in a table's first cell."""
    tokens = BACKTICK.findall(cell)
    return tokens[0] if len(tokens) == 1 else None


def _marker(cell: str) -> bool | None:
    """Read a yes/no table cell. None means the cell is not a marker."""
    text = cell.strip().lower()
    if text == "yes":
        return True
    if text == "no":
        return False
    return None


def check_readme(
    loaded: LoadedIntegration, readme: str, *, source: str
) -> list[str]:
    """Return one message per disagreement between ``readme`` and its YAML."""
    definition = loaded.definition
    lines = readme.splitlines()
    problems: list[str] = []
    declared = {capability.id for capability in definition.capabilities}

    capability_table = _table(lines, "Capability")
    if capability_table is None:
        problems.append(f"{source}: no Capability table")
    else:
        _, rows = capability_table
        documented: set[str] = set()
        for row in rows:
            name = _named(row[0])
            if name is None:
                problems.append(
                    f"{source}: the row '{row[0]}' must name one capability in backticks"
                )
                continue
            documented.add(name)
        problems.extend(
            _capability_problems(source, declared, documented, "Capability table")
        )

    line = next(
        (line for line in lines if line.lower().startswith("capabilities:")),
        None,
    )
    if line is None:
        problems.append(f"{source}: no 'Capabilities:' line")
    else:
        problems.extend(
            _capability_problems(
                source, declared, set(BACKTICK.findall(line)), "Capabilities line"
            )
        )

    settings_table = _table(lines, "Setting")
    if settings_table is None:
        problems.append(f"{source}: no Setting table")
    else:
        header, rows = settings_table
        lowered = [cell.lower() for cell in header]
        if "secret" not in lowered:
            problems.append(f"{source}: the Setting table has no Secret column")
        else:
            secret_column = lowered.index("secret")
            documented_names: set[str] = set()
            documented_secret: dict[str, str] = {}
            for row in rows:
                name = _named(row[0])
                if name is None:
                    problems.append(
                        f"{source}: the row '{row[0]}' must name one setting "
                        "in backticks"
                    )
                    continue
                documented_names.add(name)
                if len(row) <= secret_column:
                    problems.append(
                        f"{source}: the row for '{name}' has no Secret cell"
                    )
                    continue
                marker = _marker(row[secret_column])
                if marker is None:
                    problems.append(
                        f"{source}: the Secret cell for '{name}' must say "
                        "'yes' or 'no'"
                    )
                    continue
                documented_secret[name] = row[secret_column].strip().lower()
            declared_secret = {
                field.name: field.secret for field in definition.auth.fields
            }
            declared_secret.update(
                {field.name: False for field in definition.config}
            )
            for name in sorted(set(declared_secret) - documented_names):
                problems.append(
                    f"{source}: setting '{name}' is declared by the definition "
                    "but missing from the Setting table"
                )
            for name in sorted(documented_names - set(declared_secret)):
                problems.append(
                    f"{source}: setting '{name}' is in the Setting table "
                    "but the definition does not declare it"
                )
            for name in sorted(set(declared_secret) & set(documented_secret)):
                expected = "yes" if declared_secret[name] else "no"
                if documented_secret[name] != expected:
                    secrets = "secret" if declared_secret[name] else "not secret"
                    problems.append(
                        f"{source}: setting '{name}' is {secrets} in the "
                        f"definition but the Setting table says "
                        f"'{documented_secret[name]}'"
                    )

    unsupported = _section(lines, "does not support")
    if unsupported is None:
        problems.append(f"{source}: no 'What it does not support' section")
    else:
        named = set(BACKTICK.findall("\n".join(unsupported)))
        for feature in definition.unsupported:
            if feature.feature not in named:
                problems.append(
                    f"{source}: unsupported feature '{feature.feature}' is "
                    "declared by the definition but not named in the "
                    "'What it does not support' section"
                )

    return problems


def _capability_problems(
    source: str, declared: set[str], documented: set[str], where: str
) -> list[str]:
    """Return one message per id that one side names and the other does not."""
    problems: list[str] = []
    for name in sorted(declared - documented):
        problems.append(
            f"{source}: capability '{name}' is declared by the definition "
            f"but missing from the {where}"
        )
    for name in sorted(documented - declared):
        problems.append(
            f"{source}: capability '{name}' is in the {where} "
            "but the definition does not declare it"
        )
    return problems


def check_directory(root: Path, *, adapters=KNOWN_ADAPTERS) -> list[str]:
    """Check every definition below ``root``. Return all problems, in path order."""
    problems: list[str] = []
    for path in sorted(root.glob(f"*/*/{DEFINITION_FILE_NAME}")):
        readme = path.with_name(README_FILE_NAME)
        source = readme.relative_to(root.parent).as_posix()
        try:
            loaded = load_file(path, adapters=adapters)
        except IntegrationLoadError as exc:
            problems.append(str(exc))
            continue
        # A media definition describes an engine's identity, not an adapter's
        # routes and settings; the engine tests cover it.
        if loaded.definition.kind != "inference":
            continue
        if not readme.is_file():
            problems.append(f"{source}: missing")
            continue
        problems.extend(
            check_readme(loaded, readme.read_text(encoding="utf-8"), source=source)
        )
    return problems


def main() -> int:
    problems = check_directory(ROOT / "integrations")
    for problem in problems:
        print(problem, file=sys.stderr)
    if problems:
        return 1
    print("Integration README files agree with their definitions.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
