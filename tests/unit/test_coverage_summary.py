"""Offline tests for coverage sanitizing, baseline comparison and summaries."""

from __future__ import annotations

import json
from pathlib import Path

from scripts import coverage_summary

ROOT = Path(__file__).resolve().parents[2]


def _baseline(tmp_path: Path, stacks: dict[str, float], tolerance: float = 2.0) -> Path:
    path = tmp_path / "baseline.json"
    path.write_text(
        json.dumps(
            {
                "schemaVersion": 1,
                "policy": {"tolerancePoints": tolerance},
                "stacks": {
                    name: {"linePercent": percent} for name, percent in stacks.items()
                },
            }
        ),
        encoding="utf-8",
    )
    return path


def _python_inputs(tmp_path: Path) -> Path:
    raw = tmp_path / "raw" / "python"
    raw.mkdir(parents=True)
    (raw / "coverage.json").write_text(
        json.dumps(
            {
                "files": {
                    str(tmp_path / "src" / "inference" / "mod.py"): {
                        "summary": {"num_statements": 10, "covered_lines": 8}
                    },
                    "src/inference/other.py": {
                        "summary": {"num_statements": 5, "covered_lines": 1}
                    },
                    "src/inference/media/fakes.py": {
                        "summary": {"num_statements": 20, "covered_lines": 20}
                    },
                    "tests/unit/test_mod.py": {
                        "summary": {"num_statements": 99, "covered_lines": 99}
                    },
                }
            }
        ),
        encoding="utf-8",
    )
    (raw / "junit.xml").write_text(
        '<testsuites><testsuite tests="10" failures="1" errors="0" skipped="2" /></testsuites>',
        encoding="utf-8",
    )
    return raw


def test_python_report_sanitizes_paths_and_records_counts(tmp_path: Path, capsys) -> None:
    raw = _python_inputs(tmp_path)
    baseline = _baseline(tmp_path, {"python": 50.0})
    output = tmp_path / "report"
    summary_file = tmp_path / "step-summary.md"

    code = coverage_summary.main(
        [
            "--stack",
            "python",
            "--input",
            str(raw),
            "--output",
            str(output),
            "--baseline",
            str(baseline),
            "--summary-file",
            str(summary_file),
            "--source-revision",
            "abc123",
        ]
    )

    assert code == 0
    report = json.loads((output / "coverage.json").read_text(encoding="utf-8"))
    assert report["sourceRevision"] == "abc123"
    assert report["lines"] == {"linesTotal": 15, "linesCovered": 9, "linePercent": 60.0}
    assert report["tests"] == {
        "total": 10,
        "passed": 7,
        "failures": 1,
        "errors": 0,
        "skipped": 2,
    }
    assert report["baseline"]["status"] == "ok"
    assert report["baseline"]["deltaPoints"] == 10.0
    assert [item["path"] for item in report["files"]] == [
        "src/inference/mod.py",
        "src/inference/other.py",
    ]
    for text in (
        (output / "coverage.json").read_text(encoding="utf-8"),
        (output / "summary.md").read_text(encoding="utf-8"),
        summary_file.read_text(encoding="utf-8"),
    ):
        assert str(tmp_path) not in text
        assert "C:" not in text
        assert "tests/unit/test_mod.py" not in text
    assert "Line coverage: **60.00%**" in (output / "summary.md").read_text(encoding="utf-8")
    assert "status **ok**" in summary_file.read_text(encoding="utf-8")


def test_regression_fails_only_beyond_tolerance(tmp_path: Path, capsys) -> None:
    raw = _python_inputs(tmp_path)
    output = tmp_path / "regressed"
    baseline = _baseline(tmp_path, {"python": 62.01})

    code = coverage_summary.main(
        [
            "--stack",
            "python",
            "--input",
            str(raw),
            "--output",
            str(output),
            "--baseline",
            str(baseline),
        ]
    )

    assert code == 1
    assert "dropped below the baseline" in capsys.readouterr().err
    report = json.loads((output / "coverage.json").read_text(encoding="utf-8"))
    assert report["baseline"]["status"] == "regressed"
    assert report["baseline"]["tolerancePoints"] == 2.0
    assert (output / "summary.md").is_file()


def test_dotnet_cobertura_merge_excludes_generated_and_counts_trx(tmp_path: Path) -> None:
    raw = tmp_path / "raw" / "dotnet"
    client = raw / "client"
    host = raw / "host"
    client.mkdir(parents=True)
    host.mkdir(parents=True)
    cobertura = """<coverage><packages><package><classes>
<class name="A" filename="C:\\repo\\dotnet\\src\\StoryForge.Core\\A.cs">
  <lines><line number="1" hits="1"/><line number="2" hits="0"/></lines>
</class>
<class name="Generated" filename="dotnet/src/InferencePlatform.Client.Generated/Foo.cs">
  <lines><line number="1" hits="1"/></lines>
</class>
<class name="Obj" filename="C:\\repo\\dotnet\\src\\StoryForge.Core\\obj\\Release\\Gen.cs">
  <lines><line number="1" hits="1"/></lines>
</class>
<class name="Bin" filename="C:\\repo\\dotnet\\src\\StoryForge.Core\\bin\\Release\\Gen.cs">
  <lines><line number="1" hits="1"/></lines>
</class>
<class name="GeneratedSource" filename="C:\\repo\\dotnet\\src\\StoryForge.Core\\Regex.g.cs">
  <lines><line number="1" hits="1"/></lines>
</class>
</classes></package></packages></coverage>"""
    (client / "coverage.cobertura.xml").write_text(cobertura, encoding="utf-8")
    duplicate = raw / "duplicate" / "coverage.cobertura.xml"
    duplicate.parent.mkdir(parents=True)
    duplicate.write_text(cobertura, encoding="utf-8")
    second = """<coverage><packages><package><classes>
<class name="B" filename="src/StoryForge.Core/A.cs">
  <lines><line number="2" hits="1"/><line number="3" hits="0"/></lines>
</class>
<class name="Test" filename="dotnet/tests/StoryForge.Tests/A.cs">
  <lines><line number="1" hits="1"/></lines>
</class>
</classes></package></packages></coverage>"""
    (host / "coverage.cobertura.xml").write_text(second, encoding="utf-8")
    trx = """<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
<ResultSummary><Counters total="5" executed="4" passed="3" failed="1" error="0"
timeout="0" aborted="0" notExecuted="1" /></ResultSummary></TestRun>"""
    (client / "client.trx").write_text(trx, encoding="utf-8")
    (host / "host.trx").write_text(trx, encoding="utf-8")

    report = coverage_summary._dotnet_inputs(raw)
    files, tests = report
    assert files == {"dotnet/src/StoryForge.Core/A.cs": (3, 2)}
    assert tests == {"total": 10, "passed": 6, "failures": 2, "errors": 0, "skipped": 2}


def test_ui_summary_filters_generated_and_tests(tmp_path: Path) -> None:
    raw = tmp_path / "raw" / "ui"
    raw.mkdir(parents=True)
    summary = {
        "total": {"lines": {"total": 999, "covered": 999}},
        r"C:\repo\ui\src\App.tsx": {"lines": {"total": 20, "covered": 15}},
        r"C:\repo\ui\src\api\generated\schema.ts": {"lines": {"total": 100, "covered": 0}},
        r"C:\repo\ui\src\App.test.tsx": {"lines": {"total": 50, "covered": 0}},
        r"C:\repo\ui\src\test\setup.ts": {"lines": {"total": 10, "covered": 0}},
        r"C:\repo\ui\src\components\X.tsx": {"lines": {"total": 5, "covered": 5}},
    }
    (raw / "coverage-summary.json").write_text(json.dumps(summary), encoding="utf-8")
    (raw / "vitest-results.json").write_text(
        json.dumps(
            {
                "numTotalTests": 4,
                "numPassedTests": 3,
                "numFailedTests": 1,
                "numPendingTests": 0,
                "numTodoTests": 0,
            }
        ),
        encoding="utf-8",
    )

    files, tests = coverage_summary._ui_inputs(raw)
    assert files == {"ui/src/App.tsx": (20, 15), "ui/src/components/X.tsx": (5, 5)}
    assert tests == {"total": 4, "passed": 3, "failures": 1, "errors": 0, "skipped": 0}


def test_baseline_tolerance_and_missing_stack(tmp_path: Path) -> None:
    raw = _python_inputs(tmp_path)
    baseline = _baseline(tmp_path, {"python": 62.0})
    report = coverage_summary.summarize(
        "python", raw, json.loads(baseline.read_text(encoding="utf-8")), None
    )
    assert report["baseline"]["status"] == "ok"

    missing = _baseline(tmp_path, {"ui": 50.0})
    try:
        coverage_summary.summarize(
            "python", raw, json.loads(missing.read_text(encoding="utf-8")), None
        )
    except coverage_summary.CoverageError as error:
        assert "python" in str(error)
    else:
        raise AssertionError("missing stack should fail")

    code = coverage_summary.main(
        [
            "--stack",
            "python",
            "--input",
            str(raw),
            "--output",
            str(tmp_path / "out"),
            "--baseline",
            str(tmp_path / "does-not-exist.json"),
        ]
    )
    assert code == 1


def test_malformed_raw_report_shapes_fail_cleanly(tmp_path: Path) -> None:
    raw = _python_inputs(tmp_path)
    baseline = _baseline(tmp_path, {"python": 50.0, "ui": 50.0})
    (raw / "coverage.json").write_text('{"files": []}', encoding="utf-8")
    code = coverage_summary.main(
        [
            "--stack",
            "python",
            "--input",
            str(raw),
            "--output",
            str(tmp_path / "out-python"),
            "--baseline",
            str(baseline),
        ]
    )
    assert code == 1

    ui_raw = tmp_path / "raw" / "ui"
    ui_raw.mkdir(parents=True)
    (ui_raw / "coverage-summary.json").write_text(
        json.dumps({"ui/src/App.tsx": {"lines": {"total": 2, "covered": 1}}}),
        encoding="utf-8",
    )
    (ui_raw / "vitest-results.json").write_text("[]", encoding="utf-8")
    code = coverage_summary.main(
        [
            "--stack",
            "ui",
            "--input",
            str(ui_raw),
            "--output",
            str(tmp_path / "out-ui"),
            "--baseline",
            str(baseline),
        ]
    )
    assert code == 1


def test_malformed_baseline_entries_fail(tmp_path: Path) -> None:
    raw = _python_inputs(tmp_path)
    cases = [
        {"schemaVersion": 1, "policy": {"tolerancePoints": 2.0}, "stacks": {"python": {}}},
        {"schemaVersion": 1, "policy": {}, "stacks": {"python": {"linePercent": 50.0}}},
        {"schemaVersion": 2, "policy": {"tolerancePoints": 2.0}, "stacks": {}},
        [],
    ]
    for index, payload in enumerate(cases):
        baseline = tmp_path / f"bad-{index}.json"
        baseline.write_text(json.dumps(payload), encoding="utf-8")
        code = coverage_summary.main(
            [
                "--stack",
                "python",
                "--input",
                str(raw),
                "--output",
                str(tmp_path / f"out-{index}"),
                "--baseline",
                str(baseline),
            ]
        )
        assert code == 1


def test_committed_baseline_records_all_stacks_and_test_counts() -> None:
    baseline = json.loads(
        (ROOT / "docs" / "quality" / "coverage-baseline.json").read_text(
            encoding="utf-8"
        )
    )

    assert baseline["schemaVersion"] == 1
    assert baseline["policy"]["tolerancePoints"] == 2.0
    assert set(baseline["stacks"]) == {"python", "dotnet", "ui"}
    for name, stack in baseline["stacks"].items():
        assert stack["linePercent"] > 0, name
        assert stack["linesTotal"] > 0, name
        assert stack["linesCovered"] > 0, name
        assert stack["tools"] == coverage_summary.STACK_TOOLS[name]
        assert stack["tests"] > 0, name
        assert stack["passed"] > 0, name
        assert stack["skipped"] >= 0, name
        assert stack["measuredDate"]
    serialized = json.dumps(baseline)
    assert "C:\\\\" not in serialized
    assert "Users/" not in serialized


def test_pinned_tool_versions_match_repository_files() -> None:
    requirements = (ROOT / "requirements-ci.txt").read_text(encoding="utf-8")
    assert "pytest-cov==7.1.0" in requirements
    assert "coverage==7.18.0" in requirements
    ui = json.loads((ROOT / "ui" / "package.json").read_text(encoding="utf-8"))
    assert ui["devDependencies"]["@vitest/coverage-v8"] == "4.1.12"
    assert ui["scripts"]["test:coverage"] == (
        "vitest run --coverage --testTimeout=15000 --reporter=default --reporter=json "
        "--outputFile.json=../coverage/raw/ui/vitest-results.json"
    )
    dotnet = (ROOT / "dotnet" / "tests" / "StoryForge.Tests" / "StoryForge.Tests.csproj")
    assert 'Include="coverlet.collector" Version="6.0.4"' in dotnet.read_text(encoding="utf-8")
    assert coverage_summary.STACK_TOOLS["python"] == "pytest-cov 7.1.0 + coverage 7.18.0"
    assert coverage_summary.STACK_TOOLS["dotnet"] == "coverlet.collector 6.0.4"
    assert coverage_summary.STACK_TOOLS["ui"] == "@vitest/coverage-v8 4.1.12"
