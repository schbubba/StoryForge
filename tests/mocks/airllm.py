"""Fake AirLLM runtime: exercises the adapter without torch or a GPU."""

from __future__ import annotations

import threading
import time
from collections.abc import Iterator, Sequence

from inference.contracts.models import (
    ChatMessage,
    FinishReason,
    GenerationParameters,
    ResourceInfo,
)
from inference.providers.airllm.client import GenerationResult


class FakeAirLLMRuntime:
    def __init__(
        self,
        *,
        available: bool = True,
        tokens: Sequence[str] = ("hello ", "from ", "airllm"),
        text: str = "hello from airllm",
    ) -> None:
        self.available = available
        self.tokens = list(tokens)
        self.text = text
        self.loaded: str | None = None
        self.load_kwargs: dict[str, object] = {}
        self.unloaded = 0

    def is_available(self) -> bool:
        return self.available

    def unavailable_reason(self) -> str | None:
        return None if self.available else "AirLLM is not installed in this environment"

    def library_version(self) -> str | None:
        return "3.0.0-fake" if self.available else None

    def device_description(self) -> str | None:
        return "cpu" if self.loaded else None

    def loaded_reference(self) -> str | None:
        return self.loaded

    def is_loaded(self, reference: str) -> bool:
        return self.loaded == reference

    def load(
        self,
        reference: str,
        *,
        max_sequence_length: int,
        device: str | None = None,
        compression: str | None = None,
    ) -> None:
        self.loaded = reference
        self.load_kwargs = {
            "max_sequence_length": max_sequence_length,
            "device": device,
            "compression": compression,
        }

    def unload(self) -> None:
        self.loaded = None
        self.unloaded += 1

    def generate(
        self,
        messages: Sequence[ChatMessage],
        parameters: GenerationParameters,
        max_new_tokens: int,
    ) -> GenerationResult:
        return GenerationResult(
            text=self.text,
            prompt_tokens=7,
            completion_tokens=len(self.tokens),
            finish_reason=FinishReason.STOP,
            device="cpu",
        )

    def generate_stream(
        self,
        messages: Sequence[ChatMessage],
        parameters: GenerationParameters,
        max_new_tokens: int,
    ) -> Iterator[str]:
        yield from self.tokens

    def resources(self) -> ResourceInfo | None:
        return ResourceInfo(cpu_count=4, notes=["fake runtime"])


class SlowAirLLMRuntime(FakeAirLLMRuntime):
    """Counts overlapping ``generate`` calls and sleeps so timeouts overlap."""

    def __init__(self, *, delay: float = 1.0, **kwargs) -> None:
        super().__init__(**kwargs)
        self.delay = delay
        self.active = 0
        self.max_concurrent = 0
        self._counting_lock = threading.Lock()

    def generate(
        self,
        messages: Sequence[ChatMessage],
        parameters: GenerationParameters,
        max_new_tokens: int,
    ) -> GenerationResult:
        with self._counting_lock:
            self.active += 1
            self.max_concurrent = max(self.max_concurrent, self.active)
        try:
            time.sleep(self.delay)
            return super().generate(messages, parameters, max_new_tokens)
        finally:
            with self._counting_lock:
                self.active -= 1
