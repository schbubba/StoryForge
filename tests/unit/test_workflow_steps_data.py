# ruff: noqa: F405
"""Workflow step runtime data and control-flow tests."""

from __future__ import annotations

from tests.unit._workflow_step_support import *  # noqa: F401,F403


def test_foreach_apply_select_returns_one_result_per_item(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "foreach.apply",
            configuration={"operation": "select", "fields": "id,title"},
            inputs={
                "items": {
                    "items": [
                        {"id": "a", "title": "Alpha", "hidden": 1},
                        {"id": "b", "title": "Beta", "hidden": 2},
                    ]
                }
            },
        ),
    )

    assert result.status == "succeeded", result.diagnostics
    assert result.outputs == {
        "result": {
            "items": [
                {"id": "a", "index": 0, "result": {"id": "a", "title": "Alpha"}},
                {"id": "b", "index": 1, "result": {"id": "b", "title": "Beta"}},
            ]
        }
    }


def test_foreach_apply_template_renders_item_and_context(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "foreach.apply",
            configuration={
                "operation": "template",
                "template": "{{operation}}: {{context.style}}: {{item.title}}",
            },
            inputs={
                "context": {"style": "short"},
                "items": [{"name": "one", "title": "First"}, {"name": "two", "title": "Second"}],
            },
        ),
    )

    assert result.status == "succeeded", result.diagnostics
    assert result.outputs["result"]["items"] == [
        {"id": "one", "index": 0, "result": "template: short: First"},
        {"id": "two", "index": 1, "result": "template: short: Second"},
    ]


def test_foreach_apply_rejects_unknown_template_placeholder(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "foreach.apply",
            configuration={"operation": "template", "template": "{{items}}"},
            inputs={"items": [{"id": "a", "title": "Alpha"}]},
        ),
    )

    assert result.status == "failed"
    assert "{{items}}" in result.diagnostics[0]
    assert "names no configuration value, item, index or context" in result.diagnostics[0]


def test_foreach_apply_reports_the_failing_item(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "foreach.apply",
            configuration={"operation": "select", "fields": "title"},
            inputs={"items": [{"id": "ok", "title": "Good"}, {"id": "bad"}]},
        ),
    )

    assert result.status == "failed"
    assert "Item 1 ('bad')" in result.diagnostics[0]
    assert "title" in result.diagnostics[0]


def test_foreach_apply_rejects_empty_items(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "foreach.apply",
            configuration={"operation": "template", "template": "{{item}}"},
            inputs={"items": []},
        ),
    )

    assert result.status == "failed"
    assert "non-empty items array" in result.diagnostics[0]


def test_text_validate_checks_each_file_and_pattern(tmp_path):
    short = _run(
        _service(tmp_path),
        _request(
            "text.validate",
            configuration={"minWords": "2"},
            inputs={
                "documents": {
                    "files": [
                        {"name": "a.md", "text": "one two"},
                        {"name": "b.md", "text": "one"},
                    ]
                }
            },
        ),
    )
    external = _run(
        _service(tmp_path),
        _request(
            "text.validate",
            configuration={"forbiddenPatterns": "@import"},
            inputs={"text": "body { @import url(font); }"},
        ),
    )
    passed = _run(
        _service(tmp_path),
        _request(
            "text.validate",
            configuration={"minWords": "2", "maxWords": "3"},
            inputs={"text": "one two"},
        ),
    )

    assert short.status == "failed"
    assert "b.md: 1 words, minimum 2." in short.diagnostics
    assert external.status == "failed"
    assert "forbidden pattern" in external.diagnostics[1]
    assert passed.status == "succeeded"
    assert passed.outputs["result"]["passed"] is True
    assert passed.outputs["result"]["files"] == [{"name": "text", "words": 2}]


def test_review_accepts_a_document_set(tmp_path):
    inference = FakeInference(_response('{"score": 4}'))
    result = _run(
        _service(tmp_path, inference=inference),
        _request(
            "text.review",
            configuration={"template": "Review:\n{{documents}}", "format": "json"},
            inputs={"documents": {"files": [{"name": "a.md", "text": "A"}]}},
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs["result"] == {"score": 4}
    assert "a.md" in inference.requests[0].messages[-1].content


def test_template_render_rejects_a_missing_path(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "template.render",
            configuration={"template": "X {{data.nope}}"},
            inputs={"data": {"title": "T"}},
        ),
    )

    assert result.status == "failed"
    assert "names no value" in result.diagnostics[0]


def test_template_render_fills_nested_paths(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "template.render",
            configuration={"template": "Title: {{data.title}} / {{data.items.0}}"},
            inputs={"data": {"title": "Kit", "items": ["First"]}},
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs["result"] == "Title: Kit / First"


def test_foreach_generate_calls_the_model_once_per_item(tmp_path):
    inference = FakeInference(_response("Item text."))
    result = _run(
        _service(tmp_path, inference=inference),
        _request(
            "foreach.generate",
            type_version="1.1.0",
            configuration={"template": "Write {{item.name}} at {{index}}"},
            inputs={"items": [{"name": "A"}, {"id": "two", "name": "B"}]},
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs["result"] == {
        "items": [
            {"id": "A", "text": "Item text."},
            {"id": "two", "text": "Item text."},
        ]
    }
    assert len(inference.requests) == 2
    assert "Write A at 0" in inference.requests[0].messages[-1].content


def test_data_collect_turns_items_into_a_file_set(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "data.collect",
            configuration={"nameField": "id"},
            inputs={
                "source": {
                    "items": [
                        {"id": "01-a.md", "text": "# A"},
                        {"id": "02-b.md", "text": "# B"},
                    ]
                }
            },
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs["result"] == {
        "files": [
            {"name": "01-a.md", "mediaType": "text/markdown", "text": "# A"},
            {"name": "02-b.md", "mediaType": "text/markdown", "text": "# B"},
        ]
    }


def test_data_collect_rejects_unsafe_and_reserved_names(tmp_path):
    service = _service(tmp_path)
    unsafe = _run(
        service,
        _request(
            "data.collect",
            inputs={"source": {"items": [{"id": "../x.md", "text": "# X"}]}},
        ),
    )
    reserved = _run(
        service,
        _request(
            "data.collect",
            inputs={"source": {"items": [{"id": "manifest.json", "text": "# X"}]}},
        ),
    )
    duplicate = _run(
        service,
        _request(
            "data.collect",
            inputs={
                "source": {
                    "items": [
                        {"id": "a.md", "text": "# A"},
                        {"id": "A.md", "text": "# B"},
                    ]
                }
            },
        ),
    )

    assert unsafe.status == "failed"
    assert reserved.status == "failed"
    assert duplicate.status == "failed"


def test_data_select_and_merge_shape_objects(tmp_path):
    selected = _run(
        _service(tmp_path),
        _request(
            "data.select",
            configuration={"fields": "plan.title,score"},
            inputs={"source": {"plan": {"title": "Kit"}, "score": 4}},
        ),
    )
    merged = _run(
        _service(tmp_path),
        _request(
            "data.merge",
            inputs={"base": {"a": 1, "nested": {"x": 1}}, "overlay": {"nested": {"y": 2}}},
        ),
    )

    assert selected.status == "succeeded"
    assert selected.outputs["result"] == {"title": "Kit", "score": 4}
    assert merged.status == "succeeded"
    assert merged.outputs["result"] == {"a": 1, "nested": {"x": 1, "y": 2}}


