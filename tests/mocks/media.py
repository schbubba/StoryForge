"""Media engine doubles used by more than one test module."""

from __future__ import annotations

import asyncio

from inference.contracts.media import MediaArtifact, MediaModality, MediaRequest
from inference.media import FakeImageEngine


class BlockingImageEngine(FakeImageEngine):
    """A still-image engine that holds each generation until the test releases it.

    ``max_concurrency`` is set per instance so the same double can advertise the
    local default of one slot or a wider capacity. ``active`` and ``peak`` let a
    test see how many generations really ran at once.
    """

    engine_id = "blocking-image"
    display_name = "Blocking fake still"
    version = "1.0.0"
    model_id = "blocking-v1"
    licence = "none"
    modality = MediaModality.IMAGE

    def __init__(self, *, max_concurrency: int = 1) -> None:
        self.max_concurrency = max_concurrency
        super().__init__()
        self.active = 0
        self.peak = 0
        self.entered = asyncio.Event()
        #: Set when the advertised number of generations run at the same time.
        self.full = asyncio.Event()
        self.released = asyncio.Event()

    async def generate(self, request: MediaRequest) -> list[MediaArtifact]:
        self.active += 1
        self.peak = max(self.peak, self.active)
        self.entered.set()
        if self.active >= self.max_concurrency:
            self.full.set()
        try:
            await self.released.wait()
        finally:
            self.active -= 1
        return list(await super().generate(request))
