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
)
from .hosted import DeepgramSpeechEngine, deepgram_available
from .music import (
    AceStepMusicEngine,
    acestep_available,
    parse_music_parameters,
    render_cue_wav,
)
from .registry import (
    default_media_engines,
    media_catalog_and_availability,
    media_engine_availability,
)
from .rest import RestMediaEngine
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
    "AceStepMusicEngine",
    "KOKORO_VOICES",
    "KokoroSpeechEngine",
    "MediaEngine",
    "MediaEngineCatalog",
    "MediaService",
    "RestMediaEngine",
    "acestep_available",
    "deepgram_available",
    "default_media_engines",
    "kokoro_available",
    "media_catalog_and_availability",
    "media_engine_availability",
    "normalize_rms",
    "parse_music_parameters",
    "pcm16_samples",
    "render_cue_wav",
    "rms_dbfs",
]
