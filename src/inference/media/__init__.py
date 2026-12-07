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
from .hosted import DeepgramSpeechEngine, deepgram_available
from .service import MediaService
from .speech import (
    KOKORO_VOICES,
    KokoroSpeechEngine,
    kokoro_available,
    normalize_rms,
    pcm16_samples,
    rms_dbfs,
)

__all__ = [
    "FakeImageEngine",
    "FakeMusicEngine",
    "FakeSoundEffectEngine",
    "FakeSpeechEngine",
    "DeepgramSpeechEngine",
    "FakeVideoEngine",
    "KOKORO_VOICES",
    "KokoroSpeechEngine",
    "MediaEngine",
    "MediaEngineCatalog",
    "MediaService",
    "deepgram_available",
    "default_media_engines",
    "kokoro_available",
    "normalize_rms",
    "pcm16_samples",
    "rms_dbfs",
]
