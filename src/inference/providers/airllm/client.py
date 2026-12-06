"""AirLLM runtime wrapper.

This is the only module that touches the ``airllm`` / ``transformers`` /
``torch`` packages. It is imported lazily so the service runs (and the full test
suite passes) without them.

Observed library behaviour (airllm >= 3.0):
  * ``from airllm import AutoModel``;
    ``AutoModel.from_pretrained(repo_id_or_path, max_seq_len=..., device=...,
    compression='4bit'|'8bit', layer_shards_saving_path=..., hf_token=...)``
  * ``model.generate(...)`` delegates straight to ``transformers``, so ordinary
    ``GenerationConfig`` keyword arguments and ``TextIteratorStreamer`` apply.
  * ``model.tokenizer`` is a normal Hugging Face tokenizer.
  * AirLLM has no model registry and no HTTP API. Models are Hugging Face ids or
    local paths, so the model list is configuration, not discovery.
"""

from __future__ import annotations

import gc
import importlib.util
import os
import threading
from collections.abc import Iterator, Sequence
from dataclasses import dataclass
from importlib import metadata as importlib_metadata
from typing import Any, Protocol

from ...contracts.exceptions import (
    ContextLengthExceededError,
    ModelLoadError,
    ProviderExecutionError,
    ProviderUnavailableError,
)
from ...contracts.models import (
    AcceleratorInfo,
    ChatMessage,
    FinishReason,
    GenerationParameters,
    ResourceInfo,
)
from ...monitoring.logging import get_logger

logger = get_logger(__name__)

AIRLLM_PACKAGE = "airllm"
AIRLLM_INSTALL_HINT = "pip install 'python-inference[airllm]'"

_ROLE_ORDER = ("system", "user", "assistant")


@dataclass(frozen=True, slots=True)
class GenerationResult:
    text: str
    prompt_tokens: int
    completion_tokens: int
    finish_reason: FinishReason
    device: str | None = None


def _brief(exc: BaseException, limit: int = 300) -> str:
    text = str(exc).strip().replace("\n", " ")
    return text[:limit] + ("..." if len(text) > limit else "")


def _import_airllm() -> Any:
    if importlib.util.find_spec(AIRLLM_PACKAGE) is None:
        raise ProviderUnavailableError(
            "AirLLM is not installed in this environment",
            provider_id="airllm",
            details={"install": AIRLLM_INSTALL_HINT, "package": AIRLLM_PACKAGE},
        )
    try:
        import airllm  # noqa: PLC0415 - intentionally lazy

        return airllm
    except Exception as exc:  # noqa: BLE001 - import-time failures are config problems
        raise ProviderUnavailableError(
            f"AirLLM is installed but failed to import: {_brief(exc)}",
            provider_id="airllm",
            details={"error": type(exc).__name__, "install": AIRLLM_INSTALL_HINT},
            cause=exc,
        ) from exc


class AirLLMRuntime(Protocol):
    """The narrow AirLLM surface the adapter depends on.

    Tests substitute a fake implementation; nothing else in the service knows
    AirLLM exists.
    """

    def is_available(self) -> bool: ...

    def unavailable_reason(self) -> str | None: ...

    def library_version(self) -> str | None: ...

    def device_description(self) -> str | None: ...

    def loaded_reference(self) -> str | None: ...

    def is_loaded(self, reference: str) -> bool: ...

    def load(
        self,
        reference: str,
        *,
        max_sequence_length: int,
        device: str | None = None,
        compression: str | None = None,
    ) -> None: ...

    def unload(self) -> None: ...

    def generate(
        self,
        messages: Sequence[ChatMessage],
        parameters: GenerationParameters,
        max_new_tokens: int,
    ) -> GenerationResult: ...

    def generate_stream(
        self,
        messages: Sequence[ChatMessage],
        parameters: GenerationParameters,
        max_new_tokens: int,
    ) -> Iterator[str]: ...

    def resources(self) -> ResourceInfo | None: ...


class AirLLMClient:
    """Holds at most one resident AirLLM model (the engine is not multi-model)."""

    def __init__(
        self,
        *,
        device: str | None = None,
        compression: str | None = None,
        layer_shards_path: str | None = None,
        hf_token: str | None = None,
    ) -> None:
        self._device = device
        self._compression = compression
        self._layer_shards_path = layer_shards_path
        self._hf_token = hf_token
        self._model: Any | None = None
        self._reference: str | None = None
        self._max_sequence_length: int = 512
        self._lock = threading.Lock()

    # -- environment -------------------------------------------------------
    def is_available(self) -> bool:
        return importlib.util.find_spec(AIRLLM_PACKAGE) is not None

    def unavailable_reason(self) -> str | None:
        if self.is_available():
            return None
        return "AirLLM is not installed in this environment"

    def library_version(self) -> str | None:
        try:
            return importlib_metadata.version(AIRLLM_PACKAGE)
        except importlib_metadata.PackageNotFoundError:
            return None
        except Exception:  # noqa: BLE001 - version metadata is diagnostic only
            return None

    def device_description(self) -> str | None:
        model = self._model
        if model is None:
            return None
        device = getattr(model, "device", None)
        return None if device is None else str(device)

    # -- lifecycle ---------------------------------------------------------
    def loaded_reference(self) -> str | None:
        return self._reference

    def is_loaded(self, reference: str) -> bool:
        return self._model is not None and self._reference == reference

    def load(
        self,
        reference: str,
        *,
        max_sequence_length: int,
        device: str | None = None,
        compression: str | None = None,
    ) -> None:
        module = _import_airllm()
        auto_model = getattr(module, "AutoModel", None)
        if auto_model is None:
            raise ProviderUnavailableError(
                "Installed airllm package does not expose 'AutoModel'",
                provider_id="airllm",
                details={"install": AIRLLM_INSTALL_HINT},
            )

        kwargs: dict[str, Any] = {"max_seq_len": int(max_sequence_length)}
        resolved_device = device or self._device
        if resolved_device:
            kwargs["device"] = resolved_device
        resolved_compression = compression or self._compression
        if resolved_compression:
            kwargs["compression"] = resolved_compression
        if self._layer_shards_path:
            kwargs["layer_shards_saving_path"] = self._layer_shards_path
        if self._hf_token:
            kwargs["hf_token"] = self._hf_token

        logger.info(
            "Loading AirLLM model", extra={"reference": reference, "options": sorted(kwargs)}
        )
        try:
            model = auto_model.from_pretrained(reference, **kwargs)
        except Exception as exc:  # noqa: BLE001 - surfaced as a normalized load error
            raise ModelLoadError(
                f"AirLLM failed to load '{reference}': {_brief(exc)}",
                provider_id="airllm",
                details={"reference": reference, "error": type(exc).__name__},
                cause=exc,
            ) from exc

        with self._lock:
            self._unload_locked()
            self._model = model
            self._reference = reference
            self._max_sequence_length = int(max_sequence_length)
        logger.info("AirLLM model loaded", extra={"reference": reference})

    def unload(self) -> None:
        with self._lock:
            self._unload_locked()

    def _unload_locked(self) -> None:
        if self._model is None:
            return
        reference = self._reference
        self._model = None
        self._reference = None
        gc.collect()
        try:
            import torch  # noqa: PLC0415 - optional engine dependency

            if torch.cuda.is_available():
                torch.cuda.empty_cache()
        except Exception:  # noqa: BLE001 - cache clearing is best effort
            logger.debug("Could not clear CUDA cache after unload", exc_info=True)
        logger.info("AirLLM model unloaded", extra={"reference": reference})

    # -- inference ---------------------------------------------------------
    def _require_model(self) -> Any:
        if self._model is None:
            raise ProviderExecutionError(
                "No AirLLM model is loaded", provider_id="airllm"
            )
        return self._model

    @staticmethod
    def _render_prompt(tokenizer: Any, messages: Sequence[ChatMessage]) -> str:
        payload = [
            {"role": message.role.value, "content": message.content or ""}
            for message in messages
            if message.role.value in _ROLE_ORDER
        ]
        apply_template = getattr(tokenizer, "apply_chat_template", None)
        if callable(apply_template) and getattr(tokenizer, "chat_template", None):
            try:
                return apply_template(payload, tokenize=False, add_generation_prompt=True)
            except Exception:  # noqa: BLE001 - fall back to a plain transcript
                logger.warning(
                    "Tokenizer chat template failed; using a plain role transcript",
                    exc_info=True,
                )
        transcript = "\n\n".join(f"{item['role']}: {item['content']}" for item in payload)
        return f"{transcript}\n\nassistant:"

    def _encode(self, model: Any, text: str, max_new_tokens: int) -> Any:
        prompt_budget = max(1, self._max_sequence_length - max_new_tokens)
        encoded = model.tokenizer(
            [text],
            return_tensors="pt",
            return_attention_mask=False,
            truncation=False,
            padding=False,
        )
        input_ids = encoded["input_ids"]
        prompt_tokens = int(input_ids.shape[-1])
        if prompt_tokens > prompt_budget:
            raise ContextLengthExceededError(
                (
                    f"AirLLM prompt uses {prompt_tokens} tokens, but only "
                    f"{prompt_budget} fit after reserving {max_new_tokens} for output"
                ),
                provider_id="airllm",
                details={
                    "prompt_tokens": prompt_tokens,
                    "context_window": self._max_sequence_length,
                    "max_new_tokens": max_new_tokens,
                },
            )
        device = getattr(model, "device", None)
        if device is not None and hasattr(input_ids, "to"):
            input_ids = input_ids.to(device)
        return input_ids

    @staticmethod
    def _generation_kwargs(parameters: GenerationParameters, max_new_tokens: int) -> dict[str, Any]:
        kwargs: dict[str, Any] = {"max_new_tokens": max_new_tokens, "use_cache": True}
        temperature = parameters.temperature
        if temperature is not None and temperature > 0:
            kwargs["do_sample"] = True
            kwargs["temperature"] = temperature
            if parameters.top_p is not None:
                kwargs["top_p"] = parameters.top_p
            if parameters.top_k is not None:
                kwargs["top_k"] = parameters.top_k
        else:
            kwargs["do_sample"] = False
        return kwargs

    @staticmethod
    def _seed(seed: int | None) -> None:
        if seed is None:
            return
        try:
            import torch  # noqa: PLC0415

            torch.manual_seed(seed)
        except Exception:  # noqa: BLE001 - seeding is best effort
            logger.warning("Could not seed torch for AirLLM generation", exc_info=True)

    def generate(
        self,
        messages: Sequence[ChatMessage],
        parameters: GenerationParameters,
        max_new_tokens: int,
    ) -> GenerationResult:
        model = self._require_model()
        prompt = self._render_prompt(model.tokenizer, messages)
        tokenizer = model.tokenizer
        input_ids = self._encode(model, prompt, max_new_tokens)
        prompt_tokens = int(input_ids.shape[-1])
        self._seed(parameters.seed)

        try:
            output = model.generate(
                input_ids, **self._generation_kwargs(parameters, max_new_tokens)
            )
        except Exception as exc:  # noqa: BLE001 - normalized to a provider error
            raise ProviderExecutionError(
                f"AirLLM generation failed: {_brief(exc)}",
                provider_id="airllm",
                details={"error": type(exc).__name__},
                cause=exc,
            ) from exc

        sequences = getattr(output, "sequences", output)
        generated = sequences[0][prompt_tokens:]
        text = tokenizer.decode(generated, skip_special_tokens=True)
        completion_tokens = int(len(generated))
        finish = (
            FinishReason.LENGTH
            if completion_tokens >= max_new_tokens
            else FinishReason.STOP
        )
        return GenerationResult(
            text=text,
            prompt_tokens=prompt_tokens,
            completion_tokens=completion_tokens,
            finish_reason=finish,
            device=self.device_description(),
        )

    def generate_stream(
        self,
        messages: Sequence[ChatMessage],
        parameters: GenerationParameters,
        max_new_tokens: int,
    ) -> Iterator[str]:
        model = self._require_model()
        tokenizer = model.tokenizer
        prompt = self._render_prompt(tokenizer, messages)
        input_ids = self._encode(model, prompt, max_new_tokens)
        self._seed(parameters.seed)

        try:
            from transformers import TextIteratorStreamer  # noqa: PLC0415
        except Exception as exc:  # noqa: BLE001
            raise ProviderUnavailableError(
                "AirLLM streaming requires transformers TextIteratorStreamer",
                provider_id="airllm",
                details={"error": type(exc).__name__},
                cause=exc,
            ) from exc

        streamer = TextIteratorStreamer(
            tokenizer, skip_prompt=True, skip_special_tokens=True
        )
        kwargs = self._generation_kwargs(parameters, max_new_tokens)
        kwargs["streamer"] = streamer
        errors: list[BaseException] = []

        def _run() -> None:
            try:
                model.generate(input_ids, **kwargs)
            except BaseException as exc:  # noqa: BLE001 - re-raised on the consumer side
                errors.append(exc)
                _end_streamer(streamer)

        thread = threading.Thread(target=_run, name="airllm-generate", daemon=True)
        thread.start()
        try:
            yield from streamer
        finally:
            thread.join(timeout=5.0)

        if errors:
            exc = errors[0]
            raise ProviderExecutionError(
                f"AirLLM streaming generation failed: {_brief(exc)}",
                provider_id="airllm",
                details={"error": type(exc).__name__},
                cause=exc,
            ) from exc

    # -- hardware ----------------------------------------------------------
    def resources(self) -> ResourceInfo | None:
        accelerators: list[AcceleratorInfo] = []
        notes: list[str] = []
        system_total = system_available = None

        try:
            import torch  # noqa: PLC0415

            if torch.cuda.is_available():
                for index in range(torch.cuda.device_count()):
                    try:
                        free, total = torch.cuda.mem_get_info(index)
                    except Exception:  # noqa: BLE001 - driver-dependent
                        free = total = None
                    accelerators.append(
                        AcceleratorInfo(
                            kind="cuda",
                            name=torch.cuda.get_device_name(index),
                            device_index=index,
                            memory_total_bytes=total,
                            memory_available_bytes=free,
                        )
                    )
            elif (
                getattr(torch.backends, "mps", None) is not None
                and torch.backends.mps.is_available()
            ):
                accelerators.append(AcceleratorInfo(kind="mps", name="Apple Metal"))
            else:
                accelerators.append(AcceleratorInfo(kind="cpu", name="CPU"))
        except Exception:  # noqa: BLE001 - torch absent or broken
            notes.append("torch is not importable; hardware details are unavailable")
            accelerators.append(AcceleratorInfo(kind="cpu", name="CPU"))

        try:  # optional, no new dependency
            import psutil  # noqa: PLC0415

            memory = psutil.virtual_memory()
            system_total = int(memory.total)
            system_available = int(memory.available)
        except Exception:  # noqa: BLE001
            notes.append("psutil is not installed; system memory is unreported")

        return ResourceInfo(
            cpu_count=os.cpu_count(),
            system_memory_total_bytes=system_total,
            system_memory_available_bytes=system_available,
            accelerators=accelerators,
            notes=notes,
        )


def _end_streamer(streamer: Any) -> None:
    """Best-effort termination so a failing generation cannot hang the consumer."""
    end = getattr(streamer, "end", None)
    if callable(end):
        try:
            end()
            return
        except Exception:  # noqa: BLE001
            pass
    queue = getattr(streamer, "text_queue", None)
    stop_signal = getattr(streamer, "stop_signal", None)
    if queue is not None and stop_signal is not None:
        try:
            queue.put(stop_signal)
        except Exception:  # noqa: BLE001
            logger.debug("Could not terminate AirLLM streamer", exc_info=True)

