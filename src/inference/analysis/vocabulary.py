"""Count prompt and response vocabulary without keeping the text.

One record is one request: its prompt text and its response text. The tracker
keeps aggregate counts, not text, so a report cannot leak a prompt. It never
changes a prompt, a model call or the wire contract.

Tokenization policy:

- A word is a run of Unicode letters or digits. An internal apostrophe or
  hyphen stays inside the word, so ``don't`` and ``state-of-the-art`` are one
  word each. A leading or trailing punctuation mark is not part of the word.
- Counting is case-insensitive. The word is stored in its casefolded form.
- A word is kept only when its casefolded form has four or more characters.
  ``the``, ``and`` and ``of`` are excluded; ``2026`` and ``data`` are kept.
- Word counts are not token counts. The report never calls them tokens.

See ``docs/design/vocabulary-frequency.md`` for the rules and the limits.
"""

from __future__ import annotations

import re
from collections import Counter
from dataclasses import dataclass
from typing import Any

SCHEMA = "storyforge.vocabulary-report/1"
MINIMUM_WORD_LENGTH = 4

_WORD = re.compile(r"[^\W_]+(?:['\u2019-][^\W_]+)*", re.UNICODE)


def tokenize(text: str) -> list[str]:
    """Return the kept words in ``text`` in their normalized form."""
    words: list[str] = []
    for match in _WORD.finditer(text):
        word = match.group(0).casefold()
        if len(word) >= MINIMUM_WORD_LENGTH:
            words.append(word)
    return words


@dataclass(frozen=True)
class WordUsage:
    """One word's counts across the recorded requests."""

    word: str
    prompt: int
    response: int
    requests: int

    @property
    def total(self) -> int:
        return self.prompt + self.response

    def as_json(self) -> dict[str, Any]:
        return {
            "word": self.word,
            "prompt": self.prompt,
            "response": self.response,
            "total": self.total,
            "requests": self.requests,
        }


@dataclass(frozen=True)
class VocabularyReport:
    """A stable, aggregate-only view of the recorded requests."""

    request_count: int
    distinct_words: int
    words: tuple[WordUsage, ...]
    minimum_word_length: int = MINIMUM_WORD_LENGTH

    def as_json(self) -> dict[str, Any]:
        return {
            "schema": SCHEMA,
            "request_count": self.request_count,
            "minimum_word_length": self.minimum_word_length,
            "distinct_words": self.distinct_words,
            "words": [word.as_json() for word in self.words],
        }


class VocabularyTracker:
    """Aggregate prompt and response word counts, keeping no text."""

    def __init__(self) -> None:
        self._prompt: Counter[str] = Counter()
        self._response: Counter[str] = Counter()
        self._requests: Counter[str] = Counter()
        self._request_count = 0

    @property
    def request_count(self) -> int:
        return self._request_count

    def record(self, prompt: str, response: str) -> None:
        """Add one finished request. The text is not retained."""
        prompt_words = tokenize(prompt)
        response_words = tokenize(response)

        self._request_count += 1
        self._prompt.update(prompt_words)
        self._response.update(response_words)
        # A word counts once per request, however often it appears in it.
        self._requests.update(set(prompt_words) | set(response_words))

    def report(self, limit: int | None = None) -> VocabularyReport:
        """Return the counts, highest total first, then by word.

        ``limit`` keeps the top rows only. The report still states the full
        number of distinct words, so a reader can see that rows were hidden.
        """
        if limit is not None and limit < 1:
            raise ValueError("limit must be at least 1")

        words = sorted(
            (
                WordUsage(
                    word=word,
                    prompt=self._prompt[word],
                    response=self._response[word],
                    requests=self._requests[word],
                )
                for word in self._prompt.keys() | self._response.keys()
            ),
            key=lambda usage: (-usage.total, -usage.requests, usage.word),
        )
        return VocabularyReport(
            request_count=self._request_count,
            distinct_words=len(words),
            words=tuple(words if limit is None else words[:limit]),
        )


__all__ = [
    "MINIMUM_WORD_LENGTH",
    "SCHEMA",
    "VocabularyReport",
    "VocabularyTracker",
    "WordUsage",
    "tokenize",
]
