"""The legacy settings groups a shipped definition may name.

A definition says which group supplies its common values with
``legacySettings: colibri``. This module is the one registry of those names: the
loader checks a definition against it, and provider registration reads the model
and attribute from it. No lookup keys on a definition id.

The groups carry the ``INFERENCE_COLIBRI_*`` and ``INFERENCE_OPENAI_*``
compatibility prefixes, so an existing deployment keeps its values. The name is
both the attribute on ``ServiceSettings`` and the key of this table.
"""

from __future__ import annotations

from collections.abc import Mapping
from types import MappingProxyType

from pydantic import BaseModel

from ..configuration.settings import ColibriSettings, OpenAISettings

#: Settings-group name -> its settings model. A new shipped definition adds a
#: row here only when it reuses an existing group.
SETTINGS_GROUPS: Mapping[str, type[BaseModel]] = MappingProxyType(
    {
        "colibri": ColibriSettings,
        "openai": OpenAISettings,
    }
)
