#!/usr/bin/env python3
"""Install, start, stop and inspect the validated local inference engines.

This is an operator script, not application code. It never imports the service
and it is safe to run with the project's virtual-environment Python.

The versions and paths below are the ones validated on this machine. They are
pins, not defaults to drift with upstream releases:

* Colibri v2.3.0 (Windows x86_64 release, Vulkan backend)
* Colibri model ``inkling2-mini-iq2`` / API id ``inkling-2-mini-colibri``
* AirLLM 4.0.1 with torch 2.5.1+cu121, transformers 4.49.0, accelerate 1.2.1
* AirLLM model ``qwen25-15b-instruct`` -> ``Qwen/Qwen2.5-1.5B-Instruct``

Large model weights are never downloaded by ``install`` unless
``--download-models`` is passed. Even then the script asks for interactive
confirmation unless ``--yes`` is also supplied. The service does not download
them on a request's behalf either: on-demand loading stays off unless the
operator sets ``INFERENCE_AUTO_LOAD_MODELS=true``, so an unprefetched model is
refused rather than fetched.

Examples::

    .venv/Scripts/python scripts/engines.py install colibri
    .venv/Scripts/python scripts/engines.py install colibri --download-models
    .venv/Scripts/python scripts/engines.py start colibri
    .venv/Scripts/python scripts/engines.py start all
    .venv/Scripts/python scripts/engines.py status
    .venv/Scripts/python scripts/engines.py stop colibri

The AirLLM engine is in-process: ``start airllm`` starts the Python service on
127.0.0.1:8098 with the pinned catalogue entry. Starting it does not load or
download weights, and the service refuses to load a model that was not
prefetched unless ``INFERENCE_AUTO_LOAD_MODELS=true`` is set in the environment.

Model storage is rooted at ``MODELS_ROOT`` (or ``INFERENCE_MODELS_ROOT``),
defaulting to ``<project>/models``::

    models/
        hf/        # Hugging Face cache, exported to AirLLM as HF_HOME
        airllm/    # AirLLM layer shards
        colibri/   # Colibri model directories

``--models-root`` moves the whole layout. ``--hf-home``, ``--colibri-models`` and
``--airllm-shards`` override one subdirectory, and the corresponding environment
variables still win. Nothing is moved or deleted automatically: point an override
at an existing cache to keep using it, then migrate deliberately. ``start all``
starts Colibri and then the AirLLM service with both providers enabled; each has
its own state file, so either can be stopped independently.
"""

from __future__ import annotations

import argparse
import ctypes
import hashlib
import json
import os
import shlex
import shutil
import signal
import subprocess
import sys
import time
import urllib.error
import urllib.request
import zipfile
from collections.abc import Sequence
from dataclasses import dataclass
from pathlib import Path
from typing import Any

PROJECT_ROOT = Path(__file__).resolve().parents[1]

COLIBRI_VERSION = "v2.3.0"
COLIBRI_RELEASE_URL = (
    "https://github.com/JustVugg/colibri/releases/download/v2.3.0/colibri-v2.3.0-windows-x86_64.zip"
)
COLIBRI_RELEASE_SHA256 = "541ea0a8f268ef6eabfb73a579123a9180ffdabe3b8a47c8c449c4d1883fec7b"
COLIBRI_CATALOG_MODEL = "inkling2-mini-iq2"
COLIBRI_MODEL_ID = "inkling-2-mini-colibri"
COLIBRI_MODEL_SIZE = "9.1 GB"

PIP_VERSION = "26.3"
AIRLLM_VERSION = "4.0.1"
TORCH_VERSION = "2.5.1+cu121"
TRANSFORMERS_VERSION = "4.49.0"
ACCELERATE_VERSION = "1.2.1"
AIRLLM_MODEL_ID = "qwen25-15b-instruct"
AIRLLM_MODEL_REFERENCE = "Qwen/Qwen2.5-1.5B-Instruct"
AIRLLM_MODEL_SIZE = "about 5.8 GB (2.9 GB weights + 2.9 GB shards/cache)"

TORCH_INDEX_URL = "https://download.pytorch.org/whl/cu121"
UNHEALTHY_STATES = {"degraded", "down", "error", "failed", "restarting", "unhealthy"}

AIRLLM_CATALOG = [
    {
        "model_id": AIRLLM_MODEL_ID,
        "reference": AIRLLM_MODEL_REFERENCE,
        "display_name": "Qwen2.5 1.5B Instruct (AirLLM)",
        "context_window": 8192,
        "max_output_tokens": 4096,
        "parameter_count": 1_540_000_000,
        "quantization": "none",
    }
]

AIRLLM_VERIFY = """
import airllm
import torch
import transformers
import accelerate
from importlib.metadata import version

airllm_version = version("airllm")
problems = []
if torch.__version__ != "2.5.1+cu121":
    problems.append(f"torch is {torch.__version__}, expected 2.5.1+cu121")
if transformers.__version__ != "4.49.0":
    problems.append(f"transformers is {transformers.__version__}, expected 4.49.0")
if accelerate.__version__ != "1.2.1":
    problems.append(f"accelerate is {accelerate.__version__}, expected 1.2.1")
if airllm_version != "4.0.1":
    problems.append(f"airllm is {airllm_version}, expected 4.0.1")
if not torch.cuda.is_available():
    problems.append("torch.cuda.is_available() is false; reinstall the cu121 wheel")
if problems:
    raise SystemExit("; ".join(problems))
print(
    f"airllm {airllm_version}, torch {torch.__version__} (CUDA available), "
    f"transformers {transformers.__version__}, accelerate {accelerate.__version__}"
)
"""

AIRLLM_RUNTIME_PROBE = """
import json
import airllm
import torch
import transformers
import accelerate
from importlib.metadata import version

print("RUNTIME_JSON=" + json.dumps({
    "torch": torch.__version__,
    "cuda": bool(torch.cuda.is_available()),
    "transformers": transformers.__version__,
    "accelerate": accelerate.__version__,
    "airllm": version("airllm"),
}))
"""

AIRLLM_PREFETCH = """
from huggingface_hub import snapshot_download

path = snapshot_download("Qwen/Qwen2.5-1.5B-Instruct")
print(f"cached model weights at {path}")
"""


class EngineError(RuntimeError):
    """An operator-facing failure; the message is safe to print."""


@dataclass
class Options:
    project_root: Path
    colibri_home: Path
    colibri_models: Path
    airllm_shards: Path
    state_dir: Path
    colibri_port: int = 8000
    service_port: int = 8098
    timeout: int = 180
    dry_run: bool = False
    assume_yes: bool = False
    download_models: bool = False
    models_root: Path | None = None
    hf_home: Path | None = None

    @property
    def resolved_models_root(self) -> Path:
        return self.models_root or default_models_root()

    @property
    def resolved_hf_home(self) -> Path:
        return self.hf_home or default_hf_home(self.resolved_models_root)

    @property
    def venv_python(self) -> Path:
        return venv_python(self.project_root)

    def run(
        self,
        command: Sequence[str | os.PathLike[str]],
        *,
        cwd: Path | None = None,
        env: dict[str, str] | None = None,
    ) -> None:
        printable = [str(part) for part in command]
        print(f"+ {_display(printable)}", flush=True)
        if self.dry_run:
            return
        try:
            subprocess.run(
                _start_argv(printable),
                cwd=str(cwd) if cwd else None,
                env=env,
                check=True,
            )
        except FileNotFoundError as exc:
            raise EngineError(f"command not found: {printable[0]}") from exc
        except subprocess.CalledProcessError as exc:
            raise EngineError(
                f"command failed with exit {exc.returncode}: {shlex.join(printable)}"
            ) from exc


@dataclass
class HttpProbe:
    url: str
    ok: bool
    status_code: int | None
    payload: dict[str, Any] | None
    error: str | None = None


@dataclass
class ProcessState:
    pid: int
    command: list[str]
    started_at: str


def default_colibri_home() -> Path:
    configured = os.environ.get("COLIBRI_HOME")
    if configured:
        return Path(configured)
    if os.name == "nt":
        return Path("C:/tools/colibri")
    return Path.home() / ".local" / "share" / "colibri"


def default_models_root() -> Path:
    """One root for downloaded model artifacts.

    ``MODELS_ROOT`` is accepted alongside the service-prefixed name so an
    operator can set one variable for the whole toolchain. Nothing is moved or
    deleted: existing cache locations remain usable through the per-provider
    overrides below.
    """

    configured = os.environ.get("INFERENCE_MODELS_ROOT") or os.environ.get("MODELS_ROOT")
    if configured:
        return Path(configured)
    return PROJECT_ROOT / "models"


def default_hf_home(models_root: Path | None = None) -> Path:
    configured = os.environ.get("HF_HOME")
    if configured:
        return Path(configured)
    return (models_root or default_models_root()) / "hf"


def default_colibri_models(models_root: Path | None = None) -> Path:
    configured = os.environ.get("INFERENCE_COLIBRI_MODELS_DIR") or os.environ.get(
        "COLIBRI_MODELS_DIR"
    )
    if configured:
        return Path(configured)
    return (models_root or default_models_root()) / "colibri"


def default_airllm_shards(models_root: Path | None = None) -> Path:
    configured = os.environ.get("INFERENCE_AIRLLM_LAYER_SHARDS_PATH")
    if configured:
        return Path(configured)
    return (models_root or default_models_root()) / "airllm"


def venv_python(project_root: Path) -> Path:
    if os.name == "nt":
        return project_root / ".venv" / "Scripts" / "python.exe"
    return project_root / ".venv" / "bin" / "python"


def colibri_command(home: Path) -> Path | None:
    for name in ("coli.cmd", "coli", "coli.exe"):
        candidate = home / name
        if candidate.is_file():
            return candidate
    for candidate in home.glob("**/coli.cmd"):
        return candidate
    for candidate in home.glob("**/coli"):
        return candidate
    return None


def _native_path(path: Path) -> str:
    return path.as_posix() if os.name == "nt" else str(path)


def _cmd_line_quote(value: str) -> str:
    """Quote one argument for a command line ``cmd /c`` will parse."""
    return '"' + value + '"'


def _start_argv(argv: list[str]) -> list[str] | str:
    """Return what to start ``argv`` with, quoted for the platform.

    Windows starts a batch file through ``cmd.exe`` with a command line that cmd
    splits itself, so an unquoted ``C:/a&echo/coli.cmd`` reads as two commands:
    ``C:/a`` and ``echo/coli.cmd``. ``cmd /s /c`` drops the outer pair of quotes
    from the line it is handed and runs the rest unchanged, so every argument is
    quoted and the line is wrapped once more. ``subprocess`` passes a string as
    the command line verbatim on Windows, which is what keeps those quotes.

    cmd still expands ``%NAME%`` in the line, so a home or model directory that
    contains a percent sign is read as a variable; quotes cannot prevent that.
    """
    if os.name == "nt" and argv and argv[0].lower().endswith((".cmd", ".bat")):
        inner = " ".join(_cmd_line_quote(part) for part in argv)
        return f'cmd.exe /d /s /c "{inner}"'
    return argv


def _display(argv: Sequence[str]) -> str:
    """Return an argv as a line the operator can paste into a shell."""
    if os.name == "nt":
        return subprocess.list2cmdline([str(part) for part in argv])
    return shlex.join([str(part) for part in argv])


def colibri_environment(home: Path, base: dict[str, str] | None = None) -> dict[str, str]:
    env = dict(base if base is not None else os.environ)
    # These two variables are not optional on this machine. Without the first,
    # coli serve silently uses the CPU. Without the second, Vulkan shaders are
    # not found. The prebuilt CUDA DLL needs compute 8.0+; the validated RTX
    # 2080 SUPER is compute 7.5, so Vulkan is the supported backend here.
    env["COLI_VULKAN"] = "1"
    env["COLI_VK_SHADERS"] = _native_path(home / "shaders")
    return env


def airllm_environment(
    shards: Path,
    base: dict[str, str] | None = None,
    *,
    hf_home: Path | None = None,
    models_root: Path | None = None,
    colibri_enabled: bool = False,
    colibri_base_url: str | None = None,
) -> dict[str, str]:
    env = dict(base if base is not None else os.environ)
    env["HF_HOME"] = _native_path(hf_home or default_hf_home(models_root))
    env["INFERENCE_MODELS_ROOT"] = _native_path(models_root or default_models_root())
    env["INFERENCE_AIRLLM_ENABLED"] = "true"
    env["INFERENCE_AIRLLM_MODELS"] = json.dumps(AIRLLM_CATALOG, separators=(",", ":"))
    env["INFERENCE_AIRLLM_DEVICE"] = "cuda:0"
    env["INFERENCE_AIRLLM_LAYER_SHARDS_PATH"] = _native_path(shards)
    env["INFERENCE_AIRLLM_LOAD_TIMEOUT_SECONDS"] = "1800"
    env["INFERENCE_AIRLLM_GENERATION_TIMEOUT_SECONDS"] = "3600"
    env["INFERENCE_COLIBRI_ENABLED"] = "true" if colibri_enabled else "false"
    if colibri_enabled:
        env["INFERENCE_COLIBRI_BASE_URL"] = colibri_base_url or (
            "http://127.0.0.1:8000"
        )
    env["INFERENCE_LOG_LEVEL"] = "INFO"
    # This harness rewrites provider settings for each start, so it keeps the
    # environment as the source of truth instead of reusing a persisted document.
    env["INFERENCE_DATABASE_PATH"] = ""
    # With no database there is no API-key store, so authentication cannot work
    # in this harness: an inherited INFERENCE_AUTH_ENABLED=true would fail
    # startup. State the setting rather than inheriting it.
    env["INFERENCE_AUTH_ENABLED"] = "false"
    env["PYTHONPATH"] = str(PROJECT_ROOT / "src")
    return env


def state_path(options: Options, engine: str) -> Path:
    return options.state_dir / f"{engine}.json"


def log_path(options: Options, engine: str) -> Path:
    return options.state_dir / f"{engine}.log"


def read_state(path: Path) -> ProcessState | None:
    try:
        raw = json.loads(path.read_text(encoding="utf-8"))
        return ProcessState(
            pid=int(raw["pid"]),
            command=[str(part) for part in raw.get("command", [])],
            started_at=str(raw.get("started_at", "")),
        )
    except (OSError, KeyError, TypeError, ValueError, json.JSONDecodeError):
        return None


def write_state(path: Path, pid: int, command: Sequence[str]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    state = {
        "pid": pid,
        "command": [str(part) for part in command],
        "started_at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
    }
    path.write_text(json.dumps(state, indent=2) + "\n", encoding="utf-8")


def pid_alive(pid: int) -> bool:
    if pid <= 0:
        return False
    if os.name != "nt":
        try:
            os.kill(pid, 0)
        except ProcessLookupError:
            return False
        except PermissionError:
            return True
        return True

    process_query_limited_information = 0x1000
    still_active = 259
    kernel32 = ctypes.windll.kernel32
    handle = kernel32.OpenProcess(process_query_limited_information, False, pid)
    if not handle:
        return False
    try:
        exit_code = ctypes.c_ulong()
        if not kernel32.GetExitCodeProcess(handle, ctypes.byref(exit_code)):
            return False
        return exit_code.value == still_active
    finally:
        kernel32.CloseHandle(handle)


def tail_log(path: Path, lines: int = 20) -> str:
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return "(no log)"
    return "\n".join(text.splitlines()[-lines:])


def probe_json(url: str, timeout: float = 8.0) -> HttpProbe:
    request = urllib.request.Request(url, headers={"Accept": "application/json"})
    status_code: int | None = None
    raw = b""
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            status_code = response.status
            raw = response.read()
    except urllib.error.HTTPError as exc:
        status_code = exc.code
        raw = exc.read()
    except (OSError, urllib.error.URLError) as exc:
        return HttpProbe(url=url, ok=False, status_code=None, payload=None, error=str(exc))

    payload: dict[str, Any] | None = None
    if raw:
        try:
            decoded = json.loads(raw.decode("utf-8"))
            if isinstance(decoded, dict):
                payload = decoded
        except (UnicodeDecodeError, json.JSONDecodeError):
            pass
    ok = status_code is not None and 200 <= status_code < 300
    return HttpProbe(url=url, ok=ok, status_code=status_code, payload=payload)


def probe_colibri(options: Options, timeout: float = 8.0) -> tuple[HttpProbe, HttpProbe]:
    base = f"http://127.0.0.1:{options.colibri_port}"
    return probe_json(f"{base}/health", timeout), probe_json(f"{base}/v1/models", timeout)


def probe_service(options: Options, timeout: float = 8.0) -> tuple[HttpProbe, HttpProbe]:
    base = f"http://127.0.0.1:{options.service_port}"
    return probe_json(f"{base}/v1/health", timeout), probe_json(f"{base}/v1/models", timeout)


def health_is_healthy(probe: HttpProbe) -> bool:
    if not probe.ok:
        return False
    status = str((probe.payload or {}).get("status", "")).strip().lower()
    return status not in UNHEALTHY_STATES


def model_ids(probe: HttpProbe) -> list[str]:
    payload = probe.payload or {}
    entries = payload.get("data")
    if not isinstance(entries, list):
        entries = payload.get("models")
    if not isinstance(entries, list):
        return []
    identifiers: list[str] = []
    for entry in entries:
        if isinstance(entry, dict):
            identifier = entry.get("id") or entry.get("model_id") or entry.get("name")
            if identifier:
                identifiers.append(str(identifier))
    return identifiers


def _confirm_download(options: Options, label: str, size: str, source: str) -> None:
    print(f"{label} is a large download ({size}).", flush=True)
    print(f"Source: {source}", flush=True)
    if options.dry_run:
        print("dry run: no download", flush=True)
        return
    if options.assume_yes:
        print("confirmed by --yes", flush=True)
        return
    if not sys.stdin.isatty():
        raise EngineError(
            "refusing to download a large model without confirmation; "
            "rerun with --yes after checking the source and size"
        )
    answer = input("Type 'download' to continue: ").strip().lower()
    if answer != "download":
        raise EngineError("download cancelled")


def _sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _download(url: str, destination: Path, sha256: str, options: Options) -> None:
    print(f"download {url}", flush=True)
    print(f"  -> {destination}", flush=True)
    print(f"  sha256 {sha256}", flush=True)
    if options.dry_run:
        return
    destination.parent.mkdir(parents=True, exist_ok=True)
    partial = destination.with_name(destination.name + ".part")
    digest = hashlib.sha256()
    try:
        with urllib.request.urlopen(url, timeout=60) as response, partial.open("wb") as handle:
            while True:
                chunk = response.read(1024 * 1024)
                if not chunk:
                    break
                digest.update(chunk)
                handle.write(chunk)
    except (OSError, urllib.error.URLError) as exc:
        partial.unlink(missing_ok=True)
        raise EngineError(f"download failed: {exc}") from exc

    actual = digest.hexdigest()
    if actual != sha256:
        partial.unlink(missing_ok=True)
        raise EngineError(
            f"sha256 mismatch for {destination.name}: got {actual}, expected {sha256}"
        )
    partial.replace(destination)


def _extract_colibri(archive: Path, home: Path) -> None:
    temporary = home.parent / f".{home.name}.extract"
    shutil.rmtree(temporary, ignore_errors=True)
    temporary.mkdir(parents=True)
    try:
        with zipfile.ZipFile(archive) as bundle:
            root = temporary.resolve()
            for member in bundle.infolist():
                target = (temporary / member.filename).resolve()
                if not target.is_relative_to(root):
                    raise EngineError(f"unsafe path in archive: {member.filename}")
            bundle.extractall(temporary)
        command = colibri_command(temporary)
        if command is None:
            raise EngineError("the release archive did not contain coli.cmd")
        home.mkdir(parents=True, exist_ok=True)
        shutil.copytree(command.parent, home, dirs_exist_ok=True)
    finally:
        shutil.rmtree(temporary, ignore_errors=True)


def install_colibri(options: Options) -> None:
    command = colibri_command(options.colibri_home)
    if command is None:
        if os.name != "nt":
            raise EngineError(
                "this script installs the validated Windows x86_64 Colibri release; "
                "unpack the platform release manually and set COLIBRI_HOME"
            )
        archive = options.state_dir / "downloads" / "colibri-v2.3.0-windows-x86_64.zip"
        if archive.is_file() and not options.dry_run:
            if _sha256_file(archive) != COLIBRI_RELEASE_SHA256:
                print(f"discarding archive with the wrong sha256: {archive}", flush=True)
                archive.unlink()
        if not archive.is_file():
            _download(COLIBRI_RELEASE_URL, archive, COLIBRI_RELEASE_SHA256, options)
        if options.dry_run:
            print(f"+ unpack {archive} -> {options.colibri_home}", flush=True)
            command = options.colibri_home / "coli.cmd"
        else:
            _extract_colibri(archive, options.colibri_home)
            command = colibri_command(options.colibri_home)
            if command is None:
                raise EngineError(
                    f"Colibri was unpacked but no launcher was found in {options.colibri_home}"
                )

    print(f"colibri {COLIBRI_VERSION} at {command}", flush=True)
    print("  backend: Vulkan (forced; the shipped CUDA DLL requires compute 8.0+)", flush=True)

    model_dir = options.colibri_models / COLIBRI_CATALOG_MODEL
    if options.download_models:
        if model_dir.is_dir() and any(model_dir.iterdir()):
            print(f"model already present: {model_dir}", flush=True)
        else:
            _confirm_download(
                options,
                f"Colibri model {COLIBRI_CATALOG_MODEL}",
                COLIBRI_MODEL_SIZE,
                COLIBRI_RELEASE_URL.rsplit("/", 1)[0],
            )
            options.run(
                [str(command)]
                + [
                    "setup",
                    "--yes",
                    "--model",
                    COLIBRI_CATALOG_MODEL,
                    "--backend",
                    "vulkan",
                    "--dir",
                    _native_path(options.colibri_models),
                    "--no-start",
                ],
                cwd=command.parent,
            )
            if not options.dry_run and not model_dir.is_dir():
                raise EngineError(f"model setup finished but {model_dir} does not exist")
    else:
        print(
            "model weights were not downloaded; pass --download-models to fetch "
            f"{COLIBRI_CATALOG_MODEL} ({COLIBRI_MODEL_SIZE})",
            flush=True,
        )


def _ensure_venv(options: Options) -> Path:
    python = options.venv_python
    if python.is_file():
        return python
    command = [sys.executable, "-m", "venv", str(options.project_root / ".venv")]
    options.run(command, cwd=options.project_root)
    if not options.dry_run and not python.is_file():
        raise EngineError(f"venv creation finished but {python} does not exist")
    return python


def install_airllm(options: Options) -> None:
    python = _ensure_venv(options)
    print(
        "AirLLM's own requirements are unpinned and replace CUDA torch with a CPU "
        "wheel and transformers 5.x; the pins below repair that after installation.",
        flush=True,
    )
    commands = [
        [python, "-m", "pip", "install", "--upgrade", f"pip=={PIP_VERSION}"],
        # The service's own dependencies come from the hashed lock; the editable
        # install adds only the package so it cannot re-resolve them from ranges.
        [
            python,
            "-m",
            "pip",
            "install",
            "--require-hashes",
            "-r",
            str(options.project_root / "requirements-runtime.txt"),
        ],
        [python, "-m", "pip", "install", "-e", ".", "--no-deps"],
        # airllm's own dependencies are still resolved by pip: its pin below is
        # exact, but the versions it pulls in are not.
        [python, "-m", "pip", "install", f"airllm=={AIRLLM_VERSION}"],
        [
            python,
            "-m",
            "pip",
            "install",
            f"torch=={TORCH_VERSION}",
            "--index-url",
            TORCH_INDEX_URL,
        ],
        [
            python,
            "-m",
            "pip",
            "install",
            f"transformers=={TRANSFORMERS_VERSION}",
            f"accelerate=={ACCELERATE_VERSION}",
        ],
    ]
    for command in commands:
        options.run(command, cwd=options.project_root)
    options.run([python, "-c", AIRLLM_VERIFY], cwd=options.project_root)
    print(f"airllm {AIRLLM_VERSION} pinned at {python}", flush=True)
    print(
        "  validated model: Qwen2.5-1.5B. 0.5B fails with a tensor-shape error; "
        "3B decodes at about 0.07 tokens/s here.",
        flush=True,
    )

    if options.download_models:
        _confirm_download(
            options,
            f"AirLLM model {AIRLLM_MODEL_REFERENCE}",
            AIRLLM_MODEL_SIZE,
            f"https://huggingface.co/{AIRLLM_MODEL_REFERENCE}",
        )
        options.run([python, "-c", AIRLLM_PREFETCH], cwd=options.project_root)
    else:
        print(
            "model weights were not downloaded; requests for "
            f"{AIRLLM_MODEL_REFERENCE} ({AIRLLM_MODEL_SIZE}) are refused until they "
            "are prefetched with --download-models (or INFERENCE_AUTO_LOAD_MODELS=true "
            "allows an on-demand load)",
            flush=True,
        )


def runtime_probe(options: Options) -> dict[str, Any]:
    python = options.venv_python
    if not python.is_file():
        return {"installed": False, "error": f"{python} does not exist"}
    try:
        completed = subprocess.run(
            [str(python), "-c", AIRLLM_RUNTIME_PROBE],
            cwd=str(options.project_root),
            capture_output=True,
            text=True,
            timeout=90,
            check=False,
        )
    except (OSError, subprocess.TimeoutExpired) as exc:
        return {"installed": True, "error": str(exc)}
    for line in completed.stdout.splitlines():
        if line.startswith("RUNTIME_JSON="):
            try:
                payload = json.loads(line.removeprefix("RUNTIME_JSON="))
            except json.JSONDecodeError:
                break
            if isinstance(payload, dict):
                payload["installed"] = True
                return payload
    detail = (completed.stderr or completed.stdout).strip().splitlines()
    return {
        "installed": True,
        "error": detail[-1] if detail else f"runtime probe exited {completed.returncode}",
    }


def runtime_matches_pins(runtime: dict[str, Any]) -> bool:
    return (
        runtime.get("torch") == TORCH_VERSION
        and runtime.get("transformers") == TRANSFORMERS_VERSION
        and runtime.get("accelerate") == ACCELERATE_VERSION
        and runtime.get("airllm") == AIRLLM_VERSION
        and runtime.get("cuda") is True
    )


def _spawn(
    options: Options,
    engine: str,
    command: Sequence[str],
    *,
    cwd: Path,
    env: dict[str, str],
) -> ProcessState:
    log = log_path(options, engine)
    log.parent.mkdir(parents=True, exist_ok=True)
    kwargs: dict[str, Any] = {}
    if os.name == "nt":
        kwargs["creationflags"] = subprocess.CREATE_NEW_PROCESS_GROUP
    else:
        kwargs["start_new_session"] = True
    try:
        with log.open("wb") as handle:
            process = subprocess.Popen(
                _start_argv([str(part) for part in command]),
                cwd=str(cwd),
                env=env,
                stdin=subprocess.DEVNULL,
                stdout=handle,
                stderr=subprocess.STDOUT,
                **kwargs,
            )
    except OSError as exc:
        raise EngineError(f"could not start {engine}: {exc}") from exc
    state = ProcessState(
        pid=process.pid,
        command=[str(part) for part in command],
        started_at=time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
    )
    write_state(state_path(options, engine), state.pid, state.command)
    print(f"{engine} started with pid {state.pid}; log: {log}", flush=True)
    return state


def _wait_for_health(
    options: Options,
    engine: str,
    probe: Any,
    pid: int,
) -> tuple[HttpProbe, HttpProbe]:
    deadline = time.monotonic() + options.timeout
    last_health: HttpProbe | None = None
    last_models: HttpProbe | None = None
    while time.monotonic() < deadline:
        last_health, last_models = probe(options, timeout=3.0)
        if health_is_healthy(last_health):
            return last_health, last_models
        if not pid_alive(pid):
            raise EngineError(
                f"{engine} exited before becoming healthy; log {log_path(options, engine)}:\n"
                f"{tail_log(log_path(options, engine))}"
            )
        time.sleep(2)
    health = last_health.url if last_health else "health endpoint"
    raise EngineError(
        f"timed out after {options.timeout}s waiting for {engine} at {health}; "
        f"log {log_path(options, engine)}:\n{tail_log(log_path(options, engine))}"
    )


def _vulkan_seen(options: Options) -> bool:
    try:
        text = log_path(options, "colibri").read_text(encoding="utf-8", errors="replace")
    except OSError:
        return False
    lowered = text.lower()
    return "vulkan" in lowered and "not set" not in lowered


def start_colibri(options: Options) -> None:
    command = colibri_command(options.colibri_home)
    if command is None:
        raise EngineError(
            f"Colibri is not installed at {options.colibri_home}; run "
            "scripts/engines.py install colibri"
        )
    model_dir = options.colibri_models / COLIBRI_CATALOG_MODEL
    if not model_dir.is_dir():
        raise EngineError(
            f"Colibri model is missing at {model_dir}; run install colibri --download-models first"
        )
    existing = read_state(state_path(options, "colibri"))
    if existing and pid_alive(existing.pid):
        health, _ = probe_colibri(options, timeout=3.0)
        if health_is_healthy(health):
            print(f"colibri is already running (pid {existing.pid})", flush=True)
            return
        raise EngineError(
            f"colibri pid {existing.pid} is running but unhealthy; see "
            f"{log_path(options, 'colibri')}"
        )
    health, _ = probe_colibri(options, timeout=3.0)
    if health_is_healthy(health):
        print(
            "colibri is already healthy but was not started by this script; "
            "refusing to launch a second engine (stop it manually)",
            flush=True,
        )
        return

    env = colibri_environment(options.colibri_home)
    invocation = [str(command)] + [
        "serve",
        "--model",
        _native_path(model_dir),
        "--host",
        "127.0.0.1",
        "--port",
        str(options.colibri_port),
    ]
    if options.dry_run:
        print(
            f"  COLI_VULKAN=1 COLI_VK_SHADERS={env['COLI_VK_SHADERS']}",
            flush=True,
        )
        print(f"+ {_display(invocation)}  (cwd {command.parent})", flush=True)
        return

    print(
        "starting Colibri with Vulkan; /health may report gpus=0 and "
        "vram_total_gb=0.0 even when Vulkan is active (known reporting bug)",
        flush=True,
    )
    state = _spawn(
        options,
        "colibri",
        invocation,
        cwd=command.parent,
        env=env,
    )
    _wait_for_health(options, "colibri", probe_colibri, state.pid)
    if _vulkan_seen(options):
        print("colibri is healthy; Vulkan backend found in the log", flush=True)
    else:
        print(
            "colibri is healthy, but no Vulkan backend line was found in the log; "
            "verify the backend before relying on GPU speed",
            flush=True,
        )


def start_airllm(options: Options, *, with_colibri: bool = False) -> None:
    python = options.venv_python
    if not python.is_file():
        raise EngineError(f"{python} does not exist; run scripts/engines.py install airllm")
    existing = read_state(state_path(options, "airllm"))
    if existing and pid_alive(existing.pid):
        health, _ = probe_service(options, timeout=3.0)
        if health_is_healthy(health):
            print(f"airllm service is already running (pid {existing.pid})", flush=True)
            return
        raise EngineError(
            f"airllm service pid {existing.pid} is running but unhealthy; see "
            f"{log_path(options, 'airllm')}"
        )
    health, _ = probe_service(options, timeout=3.0)
    if health_is_healthy(health):
        print(
            "airllm service is already healthy but was not started by this script; "
            "refusing to launch a second service (stop it manually)",
            flush=True,
        )
        return

    if not options.dry_run:
        options.airllm_shards.mkdir(parents=True, exist_ok=True)
        options.resolved_hf_home.mkdir(parents=True, exist_ok=True)
    env = airllm_environment(
        options.airllm_shards,
        hf_home=options.resolved_hf_home,
        models_root=options.resolved_models_root,
        colibri_enabled=with_colibri,
        colibri_base_url=f"http://127.0.0.1:{options.colibri_port}",
    )
    command = [
        python,
        "-m",
        "uvicorn",
        "inference.main:app",
        "--host",
        "127.0.0.1",
        "--port",
        str(options.service_port),
    ]
    if options.dry_run:
        print(f"  HF_HOME={env['HF_HOME']}", flush=True)
        print(
            f"  INFERENCE_AIRLLM_LAYER_SHARDS_PATH={env['INFERENCE_AIRLLM_LAYER_SHARDS_PATH']}",
            flush=True,
        )
        print(
            f"  INFERENCE_AIRLLM_MODELS={env['INFERENCE_AIRLLM_MODELS']}",
            flush=True,
        )
        print(
            f"  INFERENCE_COLIBRI_ENABLED={env['INFERENCE_COLIBRI_ENABLED']}",
            flush=True,
        )
        print(f"+ {shlex.join([str(part) for part in command])}", flush=True)
        return

    print(
        "starting the Python service with AirLLM; this does not load or download "
        "weights. Unprefetched models are refused unless "
        "INFERENCE_AUTO_LOAD_MODELS=true",
        flush=True,
    )
    state = _spawn(
        options,
        "airllm",
        command,
        cwd=options.project_root,
        env=env,
    )
    _wait_for_health(options, "airllm", probe_service, state.pid)
    print(
        f"airllm service is healthy at http://127.0.0.1:{options.service_port}/v1/health",
        flush=True,
    )


def _terminate(pid: int) -> None:
    if os.name == "nt":
        completed = subprocess.run(
            ["taskkill", "/PID", str(pid), "/T", "/F"],
            capture_output=True,
            text=True,
            check=False,
        )
        if completed.returncode != 0 and pid_alive(pid):
            detail = (completed.stderr or completed.stdout).strip()
            raise EngineError(f"could not stop pid {pid}: {detail}")
        return

    try:
        os.killpg(os.getpgid(pid), signal.SIGTERM)
    except ProcessLookupError:
        return
    deadline = time.monotonic() + 10
    while time.monotonic() < deadline:
        if not pid_alive(pid):
            return
        time.sleep(0.5)
    try:
        os.killpg(os.getpgid(pid), signal.SIGKILL)
    except ProcessLookupError:
        return


def stop_engine(options: Options, engine: str) -> None:
    path = state_path(options, engine)
    state = read_state(path)
    if state is None:
        print(f"{engine}: not running (no state file at {path})", flush=True)
        return
    if not pid_alive(state.pid):
        print(f"{engine}: stale state for pid {state.pid}; removing it", flush=True)
        path.unlink(missing_ok=True)
        return
    if options.dry_run:
        print(f"+ stop {engine} pid {state.pid} (process tree)", flush=True)
        return
    _terminate(state.pid)
    path.unlink(missing_ok=True)
    print(f"{engine}: stopped (pid {state.pid})", flush=True)


def _status_colibri(options: Options) -> dict[str, Any]:
    command = colibri_command(options.colibri_home)
    state = read_state(state_path(options, "colibri"))
    running = bool(state and pid_alive(state.pid))
    health, models = probe_colibri(options)
    warnings: list[str] = []
    if running and not health_is_healthy(health):
        warnings.append(f"health check failed: {health.error or health.status_code}")
    payload = health.payload or {}
    if payload.get("gpus") == 0 or payload.get("vram_total_gb") == 0:
        warnings.append(
            "Colibri /health reports gpus=0/vram_total_gb=0.0; this is a known "
            "reporting bug, verify Vulkan in the server log"
        )
    if running and not _vulkan_seen(options):
        warnings.append("no Vulkan backend line found in the log; engine may be using CPU")
    if command is None:
        warnings.append(f"not installed at {options.colibri_home}")
    model_dir = options.colibri_models / COLIBRI_CATALOG_MODEL
    if not model_dir.is_dir():
        warnings.append(f"model missing at {model_dir}")
    return {
        "engine": "colibri",
        "pinned": COLIBRI_VERSION,
        "installed": command is not None,
        "install_path": str(command) if command else str(options.colibri_home),
        "model_id": COLIBRI_MODEL_ID,
        "model_path": str(model_dir),
        "process": "running" if running else "stopped",
        "pid": state.pid if running and state else None,
        "healthy": health_is_healthy(health),
        "health_url": health.url,
        "health_status": health.status_code,
        "models": model_ids(models),
        "warnings": warnings,
    }


def _status_airllm(options: Options) -> dict[str, Any]:
    python = options.venv_python
    state = read_state(state_path(options, "airllm"))
    running = bool(state and pid_alive(state.pid))
    health, models = probe_service(options)
    runtime = runtime_probe(options)
    warnings: list[str] = []
    if running and not health_is_healthy(health):
        warnings.append(f"health check failed: {health.error or health.status_code}")
    if python.is_file() and not runtime_matches_pins(runtime):
        warnings.append(
            "runtime does not match the validated pins: "
            f"torch={runtime.get('torch')}, cuda={runtime.get('cuda')}, "
            f"transformers={runtime.get('transformers')}, "
            f"accelerate={runtime.get('accelerate')}, airllm={runtime.get('airllm')}"
        )
    if runtime.get("error"):
        warnings.append(str(runtime["error"]))
    if not python.is_file():
        warnings.append(f"not installed at {python}")
    return {
        "engine": "airllm",
        "pinned": AIRLLM_VERSION,
        "installed": python.is_file(),
        "install_path": str(python),
        "model_id": AIRLLM_MODEL_ID,
        "model_reference": AIRLLM_MODEL_REFERENCE,
        "shards_path": str(options.airllm_shards),
        "process": "running" if running else "stopped",
        "pid": state.pid if running and state else None,
        "healthy": health_is_healthy(health),
        "health_url": health.url,
        "health_status": health.status_code,
        "models": model_ids(models),
        "runtime": runtime,
        "warnings": warnings,
    }


def _print_engine_status(item: dict[str, Any]) -> None:
    print(f"{item['engine']} {item['pinned']}", flush=True)
    print(f"  install: {item['install_path']}", flush=True)
    if item["engine"] == "colibri":
        print(f"  model:   {item['model_id']} ({item['model_path']})", flush=True)
    else:
        print(
            f"  model:   {item['model_id']} -> {item['model_reference']} "
            f"(shards {item['shards_path']})",
            flush=True,
        )
    print(
        f"  process: {item['process']}" + (f" (pid {item['pid']})" if item.get("pid") else ""),
        flush=True,
    )
    state = "healthy" if item["healthy"] else "not healthy"
    print(f"  health:  {item['health_url']} -> {item['health_status']} ({state})", flush=True)
    print(
        f"  models:  {', '.join(item['models']) if item['models'] else '(none discovered)'}",
        flush=True,
    )
    runtime = item.get("runtime")
    if isinstance(runtime, dict) and runtime.get("installed"):
        if runtime.get("error"):
            print(f"  runtime: unavailable ({runtime['error']})", flush=True)
        else:
            print(
                "  runtime: "
                f"torch {runtime.get('torch')} cuda={runtime.get('cuda')}, "
                f"transformers {runtime.get('transformers')}, "
                f"accelerate {runtime.get('accelerate')}, "
                f"airllm {runtime.get('airllm')}",
                flush=True,
            )
    for warning in item["warnings"]:
        print(f"  warning: {warning}", flush=True)


def show_status(options: Options, engines: Sequence[str], as_json: bool) -> int:
    items = [
        _status_colibri(options) if engine == "colibri" else _status_airllm(options)
        for engine in engines
    ]
    if as_json:
        print(json.dumps(items, indent=2), flush=True)
    else:
        for index, item in enumerate(items):
            if index:
                print("", flush=True)
            _print_engine_status(item)
    return 0 if all(item["healthy"] for item in items) else 1


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Install, start, stop and inspect the validated local inference engines."
    )
    parser.add_argument("action", choices=["install", "start", "stop", "status"])
    parser.add_argument(
        "engine",
        nargs="?",
        choices=["colibri", "airllm", "all"],
        default="all",
        help="engine to act on (default: all)",
    )
    parser.add_argument("--colibri-home", type=Path, default=default_colibri_home())
    parser.add_argument(
        "--models-root",
        type=Path,
        default=None,
        help=(
            "single root for model artifacts; defaults to MODELS_ROOT, "
            "INFERENCE_MODELS_ROOT, or <project>/models"
        ),
    )
    parser.add_argument(
        "--hf-home",
        type=Path,
        default=None,
        help="Hugging Face cache root for the AirLLM service (default: <models-root>/hf)",
    )
    parser.add_argument(
        "--colibri-models",
        type=Path,
        default=None,
        help="Colibri model directory (default: <models-root>/colibri)",
    )
    parser.add_argument(
        "--airllm-shards",
        type=Path,
        default=None,
        help="AirLLM shard directory (default: <models-root>/airllm)",
    )
    parser.add_argument("--state-dir", type=Path, default=PROJECT_ROOT / ".engine-state")
    parser.add_argument("--colibri-port", type=int, default=8000)
    parser.add_argument("--service-port", type=int, default=8098)
    parser.add_argument(
        "--timeout",
        type=int,
        default=180,
        help="seconds to wait for a start health check (default: 180)",
    )
    parser.add_argument(
        "--download-models",
        action="store_true",
        help="also fetch model weights; install alone never downloads them",
    )
    parser.add_argument(
        "--yes",
        action="store_true",
        help="confirm large model downloads without the interactive prompt",
    )
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="print commands without downloading, installing or starting anything",
    )
    parser.add_argument(
        "--json",
        action="store_true",
        help="print status as JSON",
    )
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    if args.download_models and args.action != "install":
        parser.error("--download-models is only valid with install")
    if args.yes and args.action != "install":
        parser.error("--yes is only valid with install")

    models_root = args.models_root or default_models_root()
    options = Options(
        project_root=PROJECT_ROOT,
        colibri_home=args.colibri_home,
        colibri_models=args.colibri_models or default_colibri_models(models_root),
        airllm_shards=args.airllm_shards or default_airllm_shards(models_root),
        models_root=models_root,
        hf_home=args.hf_home or default_hf_home(models_root),
        state_dir=args.state_dir,
        colibri_port=args.colibri_port,
        service_port=args.service_port,
        timeout=args.timeout,
        dry_run=args.dry_run,
        assume_yes=args.yes,
        download_models=args.download_models,
    )
    engines = ["colibri", "airllm"] if args.engine == "all" else [args.engine]

    try:
        if args.action == "install":
            if "colibri" in engines:
                install_colibri(options)
            if "airllm" in engines:
                install_airllm(options)
            return 0
        if args.action == "start":
            if "colibri" in engines:
                start_colibri(options)
            if "airllm" in engines:
                start_airllm(options, with_colibri="colibri" in engines)
            return 0
        if args.action == "stop":
            for engine in engines:
                stop_engine(options, engine)
            return 0
        return show_status(options, engines, args.json)
    except EngineError as exc:
        print(f"error: {exc}", file=sys.stderr, flush=True)
        return 2
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    raise SystemExit(main())
