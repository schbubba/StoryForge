"""Unit tests for the local engine operator script; no engines are started."""

from __future__ import annotations

import json
import os
import stat
import subprocess
import sys
import time
from pathlib import Path

import pytest

from scripts import engines


def options(tmp_path: Path, **overrides: object) -> engines.Options:
    values: dict[str, object] = {
        "colibri_home": tmp_path / "colibri",
        "colibri_models": tmp_path / "models",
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


def test_colibri_environment_drops_unrelated_credentials() -> None:
    env = engines.colibri_environment(
        Path("C:/tools/colibri"),
        base={
            "PATH": "C:/Windows/System32",
            "TEMP": "C:/Temp",
            "INFERENCE_OPENAI_API_KEY": "secret",
            "INFERENCE_INTEGRATIONS_GROQ__API_KEY": "secret",
            "UNRELATED": "value",
        },
    )

    assert env["PATH"] == "C:/Windows/System32"
    assert env["TEMP"] == "C:/Temp"
    assert env["COLI_VULKAN"] == "1"
    assert env["COLI_VK_SHADERS"].endswith("/shaders")
    assert "INFERENCE_OPENAI_API_KEY" not in env
    assert "INFERENCE_INTEGRATIONS_GROQ__API_KEY" not in env
    assert "UNRELATED" not in env


def test_models_root_layout_comes_from_the_flags(tmp_path: Path) -> None:
    root = tmp_path / "models"
    assert engines.default_colibri_models(root) == root / "colibri"
    assert engines.default_models_root() == engines.PROJECT_ROOT / "models"


def test_start_all_starts_colibri(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    calls: list[tuple[str, object]] = []
    monkeypatch.setattr(
        engines, "start_colibri", lambda opts: calls.append(("colibri", opts))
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
    assert [name for name, _ in calls] == ["colibri"]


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


def test_download_dry_run_does_not_touch_the_network(tmp_path: Path) -> None:
    destination = tmp_path / "downloads" / "engines.zip"
    opts = options(tmp_path, dry_run=True)

    engines._download("https://example.invalid/engines.zip", destination, "0" * 64, opts)

    assert not destination.exists()


def test_options_run_uses_the_filtered_environment_by_default(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    opts = options(tmp_path)
    seen: list[dict[str, str] | None] = []

    def fake_run(command: object, **kwargs: object) -> None:
        seen.append(kwargs.get("env"))  # type: ignore[arg-type]

    monkeypatch.setattr(engines.subprocess, "run", fake_run)
    monkeypatch.setenv("INFERENCE_OPENAI_API_KEY", "secret")

    opts.run([sys.executable, "-c", "pass"])

    assert seen and seen[0] is not None
    assert "INFERENCE_OPENAI_API_KEY" not in seen[0]
    assert seen[0]["COLI_VULKAN"] == "1"


def test_install_setup_uses_the_filtered_environment(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    home = tmp_path / "colibri"
    home.mkdir()
    (home / "coli.cmd").write_text("@echo off\n", encoding="utf-8")
    opts = options(
        tmp_path, colibri_home=home, download_models=True, dry_run=True
    )
    captured: list[dict[str, str] | None] = []

    def fake_run(
        self: engines.Options,
        command: object,
        *,
        cwd: Path | None = None,
        env: dict[str, str] | None = None,
    ) -> None:
        captured.append(env)

    monkeypatch.setattr(engines.Options, "run", fake_run)
    monkeypatch.setenv("INFERENCE_OPENAI_API_KEY", "secret")

    engines.install_colibri(opts)

    assert captured and captured[0] is not None
    assert "INFERENCE_OPENAI_API_KEY" not in captured[0]
    assert captured[0]["COLI_VULKAN"] == "1"


def test_download_confirmation_is_skipped_in_dry_run(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    opts = options(tmp_path, dry_run=True, download_models=True)
    monkeypatch.setattr(sys.stdin, "isatty", lambda: False)

    engines._confirm_download(opts, "a model", "9 GB", "https://example.invalid")


def test_process_start_time_of_a_fresh_child_is_close() -> None:
    process = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"])
    try:
        started = engines._process_start_time(process.pid)

        assert started is not None
        assert abs(started - time.time()) < 10
    finally:
        process.terminate()
        process.wait(timeout=10)


def test_stop_without_state_is_a_noop(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    opts = options(tmp_path)

    engines.stop_engine(opts, "colibri")

    assert "not running" in capsys.readouterr().out


def test_stop_refuses_a_reused_pid(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    capsys: pytest.CaptureFixture[str],
) -> None:
    opts = options(tmp_path)
    path = engines.state_path(opts, "colibri")
    engines.write_state(path, 4242, ["/opt/coli", "serve"])
    monkeypatch.setattr(engines, "pid_alive", lambda pid: True)
    monkeypatch.setattr(engines, "_process_start_time", lambda pid: 0.0)
    terminated: list[int] = []
    monkeypatch.setattr(engines, "_terminate", lambda pid: terminated.append(pid))

    engines.stop_engine(opts, "colibri")

    assert terminated == []
    assert not path.exists()
    assert "does not match" in capsys.readouterr().out


def test_stop_does_not_kill_a_real_process_with_a_stale_pid(tmp_path: Path) -> None:
    kwargs = (
        {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP}
        if os.name == "nt"
        else {"start_new_session": True}
    )
    process = subprocess.Popen(
        [sys.executable, "-c", "import time; time.sleep(30)"], **kwargs
    )
    try:
        opts = options(tmp_path)
        path = engines.state_path(opts, "colibri")
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(
            json.dumps(
                {
                    "pid": process.pid,
                    "command": ["/opt/coli", "serve"],
                    "started_at": "2000-01-01T00:00:00Z",
                }
            ),
            encoding="utf-8",
        )

        engines.stop_engine(opts, "colibri")

        assert process.poll() is None
        assert not path.exists()
    finally:
        process.terminate()
        process.wait(timeout=10)


def test_stop_kills_a_real_matching_process(tmp_path: Path) -> None:
    kwargs = (
        {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP}
        if os.name == "nt"
        else {"start_new_session": True}
    )
    process = subprocess.Popen(
        [sys.executable, "-c", "import time; time.sleep(30)"], **kwargs
    )
    try:
        opts = options(tmp_path)
        path = engines.state_path(opts, "colibri")
        engines.write_state(path, process.pid, [sys.executable, "-c", "sleep"])

        engines.stop_engine(opts, "colibri")
        process.wait(timeout=10)

        assert process.poll() is not None
        assert not path.exists()
    finally:
        if process.poll() is None:
            process.kill()
            process.wait(timeout=10)


@pytest.mark.skipif(os.name == "nt", reason="POSIX file modes")
def test_spawn_creates_private_state_and_log(tmp_path: Path) -> None:
    opts = options(tmp_path)

    engines._spawn(
        opts,
        "colibri",
        [sys.executable, "-c", "pass"],
        cwd=tmp_path,
        env={"PATH": os.environ.get("PATH", "")},
    )

    assert stat.S_IMODE(opts.state_dir.stat().st_mode) == 0o700
    assert stat.S_IMODE(engines.state_path(opts, "colibri").stat().st_mode) == 0o600
    assert stat.S_IMODE(engines.log_path(opts, "colibri").stat().st_mode) == 0o600


@pytest.mark.skipif(os.name == "nt", reason="POSIX file modes")
def test_state_and_log_files_are_private(tmp_path: Path) -> None:
    opts = options(tmp_path)
    opts.state_dir.mkdir(mode=0o755)
    state = engines.state_path(opts, "colibri")
    engines.write_state(state, 4242, ["/opt/coli", "serve"])
    log = engines.log_path(opts, "colibri")
    with engines._open_log(log) as handle:
        handle.write(b"engine output\n")

    assert stat.S_IMODE(opts.state_dir.stat().st_mode) == 0o700
    assert stat.S_IMODE(state.stat().st_mode) == 0o600
    assert stat.S_IMODE(log.stat().st_mode) == 0o600
