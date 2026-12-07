"""Media engine contracts and the explicit engine catalog.

Media processing lives in this service. The C# orchestrator only stores the
returned bytes and records lineage.
"""

from .base import MediaEngine
from .catalog import MediaEngineCatalog
from .fakes import (
    FakeImageEngine,
    FakeMusicEngine,
    FakeSoundEffectEngine,
    FakeSpeechEngine,
    FakeVideoEngine,
    default_media_engines,
)
from .service import MediaService

__all__ = [
    "FakeImageEngine",
    "FakeMusicEngine",
    "FakeSoundEffectEngine",
    "FakeSpeechEngine",
    "FakeVideoEngine",
    "MediaEngine",
    "MediaEngineCatalog",
    "MediaService",
    "default_media_engines",
]
