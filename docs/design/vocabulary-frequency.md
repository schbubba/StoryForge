# Prompt and response vocabulary frequency

Status: prototype. This document records the counting rules and the limits of
`src/inference/analysis/vocabulary.py` and `scripts/vocabulary_report.py`.
Nothing in the request path calls the tracker. It does not change a prompt, a
model call or the wire contract.

## 1. What it counts

The unit is one finished request: the prompt text and the response text. The
tracker records both sides of the same request so a caller can compare them, and
it keeps counts only.

| Field | Meaning |
|---|---|
| `word` | The word in its casefolded form. |
| `prompt` | Occurrences in prompt text. |
| `response` | Occurrences in response text. |
| `total` | `prompt + response`. |
| `requests` | Requests that contain the word on either side, counted once per request. |

`request_count` is the number of recorded requests. `distinct_words` is the full
number of kept words, even when `--top` hides rows. Word counts are never
presented as token counts.

## 2. Tokenization

A word is a run of Unicode letters or digits. The rules are:

- An internal apostrophe or hyphen stays inside the word. `don't` is one word;
  `state-of-the-art` is one word.
- Leading and trailing punctuation is not part of a word. `word,` is `word`.
- A dash or space splits a compound. `well—known` is `well` and `known`.
- Counting is case-insensitive. `Data` and `data` are the same word.
- A word is kept only when its casefolded form has four or more characters.
  `the`, `and` and `of` are dropped. `2026` and `data` are kept.
- Underscores separate words, because `[^\W_]` excludes them.

The rules are in `tokenize`. A change to the rules changes every count, so it
needs a new report schema, not a silent edit.

## 3. Input and output

The script reads JSON Lines. One line is one request:

```json
{"prompt": "Write one scene about a radio operator.", "response": "The radio hissed."}
```

```bash
.venv/Scripts/python scripts/vocabulary_report.py records.jsonl --top 50 --out report.json
```

The report shape is:

```json
{
  "schema": "storyforge.vocabulary-report/1",
  "request_count": 1,
  "minimum_word_length": 4,
  "distinct_words": 6,
  "words": [
    {"word": "radio", "prompt": 1, "response": 1, "total": 2, "requests": 1}
  ]
}
```

Rows are ordered by total, then by request count, then by word. The ordering is
stable, so two runs on the same input produce identical JSON.

## 4. Privacy and storage

- The tracker keeps `Counter` values, not text. It cannot export a prompt.
- The report holds words and counts. A rare word can still identify content, so
  a report is data with the same handling as a run record, not a public file.
- The script reads the input file and writes only the report. It does not copy
  or move the input.
- Nothing is written to `data/inference.db` and no log line carries prompt or
  response text.
- A caller that records a request decides whether that request may be counted.
  The helper has no automatic hook.

## 5. Limits

- Word frequency is not a cost measurement. The same word may be one token or
  several, and a provider tokenizer may split a hyphenated word.
- An abbreviation does not save tokens by itself. Its definition costs tokens,
  and prompt caching changes the effect. The report does not model either.
- Sentence and phrase frequency is out of scope. This counts single words.
- The tracker holds one counter set per word, so memory grows with vocabulary,
  not with request count. A very large corpus still needs a cap or a database.
- A caller that records text from several users mixes them. Keep one tracker
  per scope, and do not merge scopes without a privacy decision.

## 6. Not included

- No route, middleware or provider hook. Adding one would change runtime
  behaviour and the OpenAPI contract, and this item does not call for that.
- No tokenizer dependency. A measured token count needs the provider tokenizer
  and must be labelled with its provider and model.
- No report UI and no batch job.

## 7. Next steps, only if the experiment is useful

1. Measure one real corpus and decide whether the counts answer a question.
2. If they do, add an opt-in switch and a bounded store in the runtime.
3. Record a tokenizer name and version next to any token estimate.

## Open questions

- Which corpus may be analysed, and for how long may its report be kept?
- Is a per-project scope needed before any automatic recording is allowed?
- Does a report need to distinguish several prompts inside one request?
