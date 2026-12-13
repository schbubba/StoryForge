"""The vocabulary tracker counts words and never keeps the text."""

from __future__ import annotations

import json
from pathlib import Path

import pytest

from inference.analysis.vocabulary import VocabularyTracker, tokenize
from scripts import vocabulary_report


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        ("a an the four", ["four"]),
        ("Data data DATA", ["data", "data", "data"]),
        ("state-of-the-art", ["state-of-the-art"]),
        ("don't stop", ["don't", "stop"]),
        ("well\u2014known", ["well", "known"]),
        ("2026 draft", ["2026", "draft"]),
        ("word, (other); end.", ["word", "other"]),
        ("", []),
    ],
)
def test_tokenization_rules(text: str, expected: list[str]) -> None:
    assert tokenize(text) == expected


def test_prompt_and_response_counts_are_separate() -> None:
    tracker = VocabularyTracker()
    tracker.record("story story", "story draft")

    report = tracker.report()
    by_word = {usage.word: usage for usage in report.words}

    assert by_word["story"].prompt == 2
    assert by_word["story"].response == 1
    assert by_word["story"].total == 3
    assert by_word["draft"].prompt == 0
    assert by_word["draft"].response == 1


def test_a_word_counts_once_per_request() -> None:
    tracker = VocabularyTracker()
    tracker.record("dialogue dialogue dialogue", "dialogue")
    tracker.record("dialogue", "silence")

    usage = tracker.report().words[0]

    assert usage.word == "dialogue"
    assert usage.total == 5
    assert usage.requests == 2


def test_words_are_ordered_by_total_then_name() -> None:
    tracker = VocabularyTracker()
    tracker.record("alpha beta beta gamma gamma gamma", "")

    assert [usage.word for usage in tracker.report().words] == ["gamma", "beta", "alpha"]


def test_a_limit_trims_rows_but_reports_the_distinct_total() -> None:
    tracker = VocabularyTracker()
    tracker.record("alpha alpha beta gamma", "")

    report = tracker.report(limit=2)

    assert report.distinct_words == 3
    assert [usage.word for usage in report.words] == ["alpha", "beta"]


def test_a_limit_below_one_is_refused() -> None:
    with pytest.raises(ValueError, match="at least 1"):
        VocabularyTracker().report(limit=0)


def test_the_report_is_aggregate_only() -> None:
    tracker = VocabularyTracker()
    tracker.record("the secret plan is ready", "the plan is ready")

    report = tracker.report()
    document = report.as_json()

    assert document["schema"] == "storyforge.vocabulary-report/1"
    assert document["request_count"] == 1
    assert document["minimum_word_length"] == 4
    expected_fields = {"word", "prompt", "response", "total", "requests"}
    assert all(set(row) == expected_fields for row in document["words"])
    # The report has no field that can carry the prompt or the response.
    assert "the secret plan is ready" not in json.dumps(document)


def test_the_script_writes_one_report(tmp_path: Path) -> None:
    records = tmp_path / "records.jsonl"
    records.write_text(
        "\n".join(
            json.dumps(record)
            for record in (
                {"prompt": "hello world", "response": "world answer"},
                {"prompt": "other world", "response": ""},
            )
        ),
        encoding="utf-8",
    )
    output = tmp_path / "report.json"

    assert vocabulary_report.main([str(records), "--top", "2", "--out", str(output)]) == 0

    document = json.loads(output.read_text(encoding="utf-8"))
    assert document["request_count"] == 2
    assert document["words"][0]["word"] == "world"
    assert document["words"][0]["requests"] == 2


def test_the_script_reports_a_bad_line(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    records = tmp_path / "records.jsonl"
    records.write_text('{"prompt": "hello"}\n', encoding="utf-8")

    assert vocabulary_report.main([str(records)]) == 1
    assert "string prompt and a string response" in capsys.readouterr().err
