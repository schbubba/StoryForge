"""Unit tests for the local engine operator script; no engines are started."""

from __future__ import annotations

import json
import os
import sys
import time
from collections.abc import Sequence
from pathlib import Path

import pytest

from scripts import engines


def options(tmp_path: Path, **overrides: object) -> engines.Options:
    values: dict[str, object] = {
        "project_root": tmp_path,
        "colibri_home": tmp_path / "colibri",
        "colibri_models": tmp_path / "models",
        "airllm_shards": tmp_path / "shards",
        "state_dir": tmp_path / "state",
    }
    values.update(overrides)
    return engines.Options(**values)  # type: ignore[arg-type]


def test_validated_pins_are_fixed() -> None:
    assert engines.COLIBRI_VERSION == "v2.3.0"
    assert engines.COLIBRI_RELEASE_SHA256 == (
        "541ea0a8f268ef6eabfb73a579123a9180ffdabe3b8a47c8c449c4d1883fec7b"
    )
    assert engines.COLIBRI_CATALOG_MODEL == "inkling2-mini-iq2"
    assert engines.COLIBRI_MODEL_ID == "inkling-2-mini-colibri"
    assert engines.PIP_VERSION == "26.3"
    assert engines.AIRLLM_VERSION == "4.0.1"
    assert engines.TORCH_VERSION == "2.5.1+cu121"
    assert engines.TRANSFORMERS_VERSION == "4.49.0"
    assert engines.ACCELERATE_VERSION == "1.2.1"
    assert engines.AIRLLM_MODEL_ID == "qwen25-15b-instruct"
    assert engines.AIRLLM_MODEL_REFERENCE == "Qwen/Qwen2.5-1.5B-Instruct"


def test_airllm_install_takes_the_service_dependencies_from_the_hashed_lock(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    python = engines.venv_python(tmp_path)
    python.parent.mkdir(parents=True)
    python.write_bytes(b"")
    commands: list[list[str]] = []

    def run(
        self: engines.Options,
        command: Sequence[str | os.PathLike[str]],
        *,
        cwd: Path | None = None,
        env: dict[str, str] | None = None,
    ) -> None:
        commands.append([str(part) for part in command])

    monkeypatch.setattr(engines.Options, "run", run)
    engines.install_airllm(options(tmp_path))

    flat = [" ".join(command) for command in commands]
    assert any(
        "--require-hashes" in line and "requirements-runtime.txt" in line for line in flat
    ), flat
    assert any(line.endswith("-e . --no-deps") for line in flat), flat
    assert not any(line.endswith("install --upgrade pip") for line in flat), flat


@pytest.mark.skipif(os.name != "nt", reason="starts a Windows batch launcher")
@pytest.mark.parametrize("home_name", ["Colibri Home", "colibri&echo"])
def test_the_install_step_runs_a_home_with_spaces_and_an_ampersand(
    tmp_path: Path, home_name: str
) -> None:
    # `colibri&echo` has no space, so an unquoted path reaches cmd as
    # `...\colibri&echo\coli.cmd` and `echo` runs instead of the launcher.
    home = tmp_path / home_name
    home.mkdir()
    command = home / "coli.cmd"
    command.write_text(
        '@echo off\r\necho reached>marker.txt\r\nif "%~1"=="setup" echo ok>arg.txt\r\n',
        encoding="utf-8",
        newline="",
    )

    options(tmp_path).run([str(command), "setup"], cwd=home)

    assert (home / "marker.txt").is_file()
    assert (home / "arg.txt").is_file()
    assert not (tmp_path / "injected").exists()


@pytest.mark.skipif(os.name != "nt", reason="starts a Windows batch launcher")
def test_a_batch_launcher_is_started_by_one_quoted_command_line(tmp_path: Path) -> None:
    home = tmp_path / "colibri&echo"
    command = home / "coli.cmd"
    argv = [str(command), "serve", str(tmp_path / "models & co")]

    line = engines._start_argv(argv)

    # cmd /s strips exactly one outer pair; every argument keeps its own quotes,
    # so neither the home's `&` nor the model path's can end the command.
    assert isinstance(line, str), line
    assert line.startswith('cmd.exe /d /s /c ""')
    assert f'"{command}"' in line
    assert f'"{tmp_path / "models & co"}"' in line


def test_a_posix_launcher_is_started_as_one_argument(tmp_path: Path) -> None:
    command = tmp_path / "coli"
    argv = [str(command), "serve", str(tmp_path / "models & co")]

    assert engines._start_argv(argv) == argv


@pytest.mark.skipif(os.name != "nt", reason="starts a Windows batch launcher")
@pytest.mark.parametrize("home_name", ["Colibri Home", "colibri&echo"])
def test_starting_a_home_with_spaces_and_an_ampersand_runs_it(
    tmp_path: Path, home_name: str
) -> None:
    home = tmp_path / home_name
    home.mkdir()
    command = home / "coli.cmd"
    command.write_text(
        '@echo off\r\necho reached>marker.txt\r\nif "%~1"=="serve" echo ok>arg.txt\r\n',
        encoding="utf-8",
        newline="",
    )

    state = engines._spawn(
        options(tmp_path),
        "colibri",
        [str(command), "serve", str(tmp_path / "models & co")],
        cwd=home,
        env=dict(os.environ),
    )
    assert state.pid > 0

    marker = home / "marker.txt"
    for _ in range(100):
        if marker.is_file():
            break
        time.sleep(0.05)
    log = engines.log_path(options(tmp_path), "colibri")
    text = log.read_text(encoding="utf-8", errors="replace")
    assert marker.is_file(), text
    assert (home / "arg.txt").is_file(), text
    assert not (tmp_path / "injected").exists()
    assert "is not recognized" not in text, text


def test_parser_defaults_to_all_engines() -> None:
    args = engines.build_parser().parse_args(["status"])
    assert args.action == "status"
    assert args.engine == "all"
    assert args.timeout == 180
    assert args.download_models is False


def test_colibri_environment_forces_vulkan() -> None:
    env = engines.colibri_environment(Path("C:/tools/colibri"), base={})
    assert env["COLI_VULKAN"] == "1"
    assert env["COLI_VK_SHADERS"].endswith("/shaders")


def test_models_root_layout_and_overrides(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.delenv("INFERENCE_MODELS_ROOT", raising=False)
    monkeypatch.delenv("MODELS_ROOT", raising=False)
    monkeypatch.delenv("HF_HOME", raising=False)
    monkeypatch.delenv("INFERENCE_AIRLLM_LAYER_SHARDS_PATH", raising=False)
    monkeypatch.delenv("INFERENCE_COLIBRI_MODELS_DIR", raising=False)
    monkeypatch.delenv("COLIBRI_MODELS_DIR", raising=False)

    root = tmp_path / "models"
    assert engines.default_hf_home(root) == root / "hf"
    assert engines.default_airllm_shards(root) == root / "airllm"
    assert engines.default_colibri_models(root) == root / "colibri"

    monkeypatch.setenv("MODELS_ROOT", str(tmp_path / "configured"))
    assert engines.default_models_root() == tmp_path / "configured"
    assert engines.default_airllm_shards() == tmp_path / "configured" / "airllm"


def test_airllm_environment_can_enable_colibri(tmp_path: Path) -> None:
    env = engines.airllm_environment(
        tmp_path / "shards",
        base={},
        hf_home=tmp_path / "models" / "hf",
        models_root=tmp_path / "models",
        colibri_enabled=True,
        colibri_base_url="http://127.0.0.1:8123",
    )

    assert env["HF_HOME"].endswith("/models/hf")
    assert env["INFERENCE_MODELS_ROOT"].endswith("/models")
    assert env["INFERENCE_COLIBRI_ENABLED"] == "true"
    assert env["INFERENCE_COLIBRI_BASE_URL"] == "http://127.0.0.1:8123"


def test_start_all_starts_colibri_then_airllm_with_both_enabled(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    calls: list[tuple[str, object]] = []
    monkeypatch.setattr(
        engines, "start_colibri", lambda opts: calls.append(("colibri", opts))
    )
    monkeypatch.setattr(
        engines,
        "start_airllm",
        lambda opts, **kwargs: calls.append(("airllm", kwargs)),
    )

    code = engines.main(
        [
            "start",
            "all",
            "--dry-run",
            "--models-root",
            str(tmp_path / "models"),
            "--state-dir",
            str(tmp_path / "state"),
        ]
    )

    assert code == 0
    assert [name for name, _ in calls] == ["colibri", "airllm"]
    assert calls[1][1] == {"with_colibri": True}


def test_airllm_environment_uses_pinned_catalogue(tmp_path: Path) -> None:
    env = engines.airllm_environment(tmp_path / "shards", base={})
    catalogue = json.loads(env["INFERENCE_AIRLLM_MODELS"])
    assert catalogue == engines.AIRLLM_CATALOG
    assert catalogue[0]["model_id"] == "qwen25-15b-instruct"
    assert catalogue[0]["reference"] == "Qwen/Qwen2.5-1.5B-Instruct"
    assert catalogue[0]["max_output_tokens"] == 4096
    assert env["INFERENCE_AIRLLM_DEVICE"] == "cuda:0"
    assert env["INFERENCE_AIRLLM_LAYER_SHARDS_PATH"].endswith("/shards")
    assert env["INFERENCE_COLIBRI_ENABLED"] == "false"
    assert env["INFERENCE_DATABASE_PATH"] == ""
    assert env["HF_HOME"].endswith("/hf")
    assert env["INFERENCE_MODELS_ROOT"].endswith("/models")


def test_airllm_start_never_enables_runtime_downloads(tmp_path: Path) -> None:
    # The harness passes the operator's environment through untouched: opting in
    # to inference-time downloads is their decision, never the script's.
    env = engines.airllm_environment(tmp_path / "shards", base={})
    assert "INFERENCE_AUTO_LOAD_MODELS" not in env


@pytest.mark.parametrize("status", ["restarting", "unhealthy", "degraded"])
def test_health_rejects_explicit_unhealthy_state(status: str) -> None:
    probe = engines.HttpProbe(
        url="http://127.0.0.1:8000/health",
        ok=True,
        status_code=200,
        payload={"status": status},
    )
    assert engines.health_is_healthy(probe) is False


def test_models_are_read_from_openai_list() -> None:
    probe = engines.HttpProbe(
        url="http://127.0.0.1:8000/v1/models",
        ok=True,
        status_code=200,
        payload={"data": [{"id": "inkling-2-mini-colibri"}, {"id": "other"}]},
    )
    assert engines.model_ids(probe) == ["inkling-2-mini-colibri", "other"]


def test_runtime_pin_check_includes_cuda() -> None:
    good = {
        "torch": engines.TORCH_VERSION,
        "transformers": engines.TRANSFORMERS_VERSION,
        "accelerate": engines.ACCELERATE_VERSION,
        "airllm": engines.AIRLLM_VERSION,
        "cuda": True,
    }
    assert engines.runtime_matches_pins(good) is True
    assert engines.runtime_matches_pins({**good, "cuda": False}) is False
    assert engines.runtime_matches_pins({**good, "transformers": "5.26.0"}) is False


def test_install_without_download_flag_does_not_fetch_weights(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    model_home = tmp_path / "colibri"
    model_home.mkdir()
    (model_home / "coli.cmd").write_text("@echo off\n", encoding="utf-8")
    opts = options(tmp_path, colibri_home=model_home)

    engines.install_colibri(opts)

    output = capsys.readouterr().out
    assert "model weights were not downloaded" in output
    assert "--download-models" in output


def test_large_model_download_requires_interactive_confirmation(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    opts = options(tmp_path, download_models=True)
    monkeypatch.setattr(sys.stdin, "isatty", lambda: False)

    with pytest.raises(engines.EngineError, match="refusing to download"):
        engines._confirm_download(opts, "a model", "9 GB", "https://example.invalid")


def test_start_colibri_refuses_to_fetch_a_missing_model(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    home = tmp_path / "colibri"
    home.mkdir()
    (home / "coli.cmd").write_text("@echo off\n", encoding="utf-8")
    opts = options(tmp_path, colibri_home=home)
    started: list[object] = []
    monkeypatch.setattr(engines, "_spawn", lambda *args, **kwargs: started.append(args))

    with pytest.raises(engines.EngineError, match="model is missing"):
        engines.start_colibri(opts)

    assert started == []


def test_start_airllm_dry_run_does_not_create_shards(tmp_path: Path) -> None:
    python = engines.venv_python(tmp_path)
    python.parent.mkdir(parents=True)
    python.write_text("", encoding="utf-8")
    opts = options(tmp_path, dry_run=True)

    engines.start_airllm(opts)

    assert not opts.airllm_shards.exists()


def test_download_dry_run_does_not_touch_the_network(tmp_path: Path) -> None:
    destination = tmp_path / "downloads" / "engines.zip"
    opts = options(tmp_path, dry_run=True)

    engines._download("https://example.invalid/engines.zip", destination, "0" * 64, opts)

    assert not destination.exists()


def test_download_confirmation_is_skipped_in_dry_run(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    opts = options(tmp_path, dry_run=True, download_models=True)
    monkeypatch.setattr(sys.stdin, "isatty", lambda: False)

    engines._confirm_download(opts, "a model", "9 GB", "https://example.invalid")


def test_stop_without_state_is_a_noop(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    opts = options(tmp_path)

    engines.stop_engine(opts, "colibri")

    assert "not running" in capsys.readouterr().out
