"""Licence expression evaluation, policy loading and classification."""

from __future__ import annotations

import json
import re
from pathlib import Path
from typing import Any

DEFAULT_POLICY = Path("docs/supply-chain/licence-policy.json")
DEFAULT_EXCEPTIONS = Path("docs/supply-chain/licence-exceptions.json")

LICENSE_ALIASES = {
    "mit": "MIT",
    "apache-2.0": "Apache-2.0",
    "apache 2.0": "Apache-2.0",
    "bsd": "BSD-3-Clause",
    "bsd-2-clause": "BSD-2-Clause",
    "bsd-3-clause": "BSD-3-Clause",
    "mpl-2.0": "MPL-2.0",
    "psf": "PSF-2.0",
    "psfl": "PSF-2.0",
    "python-2.0": "Python-2.0",
    "isc": "ISC",
    "unlicense": "Unlicense",
    "cc0-1.0": "CC0-1.0",
    "zlib": "Zlib",
}

CLASSIFIER_LICENSES = {
    "License :: OSI Approved :: MIT License": "MIT",
    "License :: OSI Approved :: Apache Software License": "Apache-2.0",
    "License :: OSI Approved :: BSD License": "BSD-3-Clause",
    "License :: OSI Approved :: Mozilla Public License 2.0 (MPL 2.0)": "MPL-2.0",
    "License :: OSI Approved :: Python Software Foundation License": "PSF-2.0",
    "License :: OSI Approved :: ISC License (ISCL)": "ISC",
    "License :: OSI Approved :: The Unlicense (Unlicense)": "Unlicense",
    "License :: OSI Approved :: zlib/libpng License": "Zlib",
    "License :: OSI Approved :: GNU General Public License v3 (GPLv3)": "GPL-3.0-only",
    "License :: OSI Approved :: GNU Lesser General Public License v3 (LGPLv3)": "LGPL-3.0-only",
}

TOKEN = re.compile(r"\s*(\(|\)|\bAND\b|\bOR\b|[A-Za-z0-9][A-Za-z0-9.+\-]*)")


class LicencePolicyError(RuntimeError):
    """A component licence is blocked or cannot be determined."""

    def __init__(self, violations: list[str]) -> None:
        self.violations = violations
        super().__init__("supply-chain licence policy failed")


def canonical_name(name: str) -> str:
    return re.sub(r"[-_.]+", "-", name).lower()


def expression_tokens(expression: str) -> list[str]:
    tokens: list[str] = []
    position = 0
    while position < len(expression):
        match = TOKEN.match(expression, position)
        if match is None:
            raise ValueError(f"invalid licence expression token at {expression[position:]!r}")
        tokens.append(match.group(1))
        position = match.end()
    return tokens


def licence_expression_allowed(expression: str, allowed: set[str]) -> bool:
    """Evaluate SPDX AND/OR/parenthesis expression against an allowlist."""
    try:
        tokens = expression_tokens(expression)
    except ValueError:
        return False
    if not tokens:
        return False
    position = 0

    def parse_or() -> bool:
        nonlocal position
        value = parse_and()
        while position < len(tokens) and tokens[position] == "OR":
            position += 1
            value = parse_and() or value
        return value

    def parse_and() -> bool:
        nonlocal position
        value = parse_factor()
        while position < len(tokens) and tokens[position] == "AND":
            position += 1
            value = parse_factor() and value
        return value

    def parse_factor() -> bool:
        nonlocal position
        if position >= len(tokens):
            raise ValueError("unexpected end")
        token = tokens[position]
        if token == "(":
            position += 1
            value = parse_or()
            if position >= len(tokens) or tokens[position] != ")":
                raise ValueError("missing )")
            position += 1
            return value
        if token in (")", "AND", "OR"):
            raise ValueError("unexpected operator")
        position += 1
        return token in allowed

    try:
        result = parse_or()
        if position != len(tokens):
            return False
        return result
    except ValueError:
        return False


def valid_licence_expression(expression: str) -> bool:
    """Return true when the expression is a well-formed SPDX AND/OR expression."""
    try:
        tokens = expression_tokens(expression)
    except ValueError:
        return False
    identifiers = {token for token in tokens if token not in ("AND", "OR", "(", ")")}
    return bool(identifiers) and licence_expression_allowed(expression, identifiers)


def normalize_python_licence(metadata: dict[str, Any]) -> str:
    """Normalize PyPI/installed metadata to one SPDX expression or NOASSERTION."""
    expression = str(metadata.get("license_expression") or "").strip()
    if expression:
        return expression
    raw = str(metadata.get("license") or "").strip()
    if raw and len(raw) <= 64 and "\n" not in raw:
        alias = LICENSE_ALIASES.get(raw.lower())
        if alias:
            return alias
        try:
            tokens = expression_tokens(raw)
        except ValueError:
            tokens = []
        if any(token in ("AND", "OR", "(", ")") for token in tokens):
            return raw
        if re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9.+\-]*", raw):
            return raw
    mapped: set[str] = set()
    for item in metadata.get("classifiers") or []:
        if isinstance(item, str) and item in CLASSIFIER_LICENSES:
            mapped.add(CLASSIFIER_LICENSES[item])
    if mapped:
        return " AND ".join(sorted(mapped))
    return "NOASSERTION"


def load_policy(
    root: Path, policy_path: Path | None
) -> tuple[set[str], dict[tuple[str, str, str], dict[str, Any]]]:
    path = policy_path or (root / DEFAULT_POLICY)
    data = json.loads(path.read_text(encoding="utf-8"))
    allowed = {str(item) for item in data.get("allowed_expressions", [])}
    if not allowed:
        raise RuntimeError(f"{path} has no allowed_expressions")
    fallbacks: dict[tuple[str, str, str], dict[str, Any]] = {}
    for item in data.get("metadata_fallbacks", []):
        key = (
            str(item["ecosystem"]),
            canonical_name(str(item["name"])),
            str(item["version"]),
        )
        fallbacks[key] = item
    return allowed, fallbacks


def load_exceptions(
    root: Path, exceptions_path: Path | None
) -> dict[tuple[str, str, str, str], dict[str, Any]]:
    path = exceptions_path or (root / DEFAULT_EXCEPTIONS)
    if not path.is_file():
        return {}
    data = json.loads(path.read_text(encoding="utf-8"))
    result: dict[tuple[str, str, str, str], dict[str, Any]] = {}
    for item in data.get("exceptions", []):
        for field in ("ecosystem", "name", "version", "licence", "reason", "approved_by", "date"):
            if not str(item.get(field) or "").strip():
                raise RuntimeError(f"{path}: exception entry missing {field}: {item}")
        key = (
            str(item["ecosystem"]),
            canonical_name(str(item["name"])),
            str(item["version"]),
            str(item["licence"]),
        )
        result[key] = item
    return result


def classify_licences(
    components: dict[tuple[str, str, str], dict[str, Any]],
    allowed: set[str],
    fallbacks: dict[tuple[str, str, str], dict[str, Any]],
    exceptions: dict[tuple[str, str, str, str], dict[str, Any]],
) -> tuple[list[str], list[str]]:
    warnings: list[str] = []
    violations: list[str] = []
    for key, component in components.items():
        if component.get("firstParty"):
            component["licenceStatus"] = "first-party"
            component["notes"].add(
                "first-party local package under the root proprietary LICENSE; "
                "not a third-party dependency"
            )
            continue
        if component["licence"] == "NOASSERTION" and key in fallbacks:
            fallback = fallbacks[key]
            component["licence"] = str(fallback["expression"])
            component["notes"].add(
                f"metadata fallback: {fallback.get('source', 'policy')}"
            )
        expression = str(component["licence"])
        if not valid_licence_expression(expression):
            component["licenceStatus"] = "blocked"
            violations.append(
                f"{key[0]} {component['name']} {component['version']}: malformed licence "
                f"expression {expression!r}"
            )
            continue
        if licence_expression_allowed(expression, allowed):
            component["licenceStatus"] = "allowed"
            continue
        exception_key = (key[0], key[1], key[2], expression)
        exception = exceptions.get(exception_key)
        if exception:
            component["licenceStatus"] = "exception"
            component["notes"].add(
                f"reviewed exception: {exception['reason']} (approved by "
                f"{exception['approved_by']}, {exception['date']})"
            )
            warnings.append(
                f"{key[0]} {component['name']} {component['version']}: "
                f"{expression} allowed by exception"
            )
        else:
            component["licenceStatus"] = "blocked"
            violations.append(
                f"{key[0]} {component['name']} {component['version']}: {expression} (sources: "
                f"{', '.join(sorted(component['sources']))})"
            )
    return warnings, violations
