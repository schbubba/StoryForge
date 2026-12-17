"""Workflow step runtime: handlers, artifacts and the execute route."""

from __future__ import annotations

import asyncio
import base64
import json
import shutil
import subprocess
import wave
import zipfile
from datetime import UTC, datetime

import pytest

from inference.contracts.exceptions import (
    CapabilityNotSupportedError,
    ModelNotFoundError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from inference.contracts.media import (
    MediaArtifact,
    MediaExecution,
    MediaModality,
    MediaProvenance,
    MediaResponse,
)
from inference.contracts.models import FinishReason, Usage
from inference.contracts.responses import InferenceOutput, InferenceResponse
from inference.workflow import (
    ArtifactError,
    WorkflowArtifactStore,
    WorkflowStepRequest,
    WorkflowStepService,
)
from inference.workflow.contracts import MAX_CONFIGURATION_VALUE, MAX_INPUT_ITEMS
from inference.workflow.handlers import HANDLERS
from tests.support import LoopbackTestClient, make_app

PNG = base64.b64decode(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQ"
    "DwAEhQGAhKmMIQAAAABJRU5ErkJggg=="
)


def _response(text: str = "hello", *, finish=FinishReason.STOP, structured=None):
    return InferenceResponse(
        request_id="req_test",
        provider_id="fake",
        model_id="fake-1",
        output=InferenceOutput(text=text, structured=structured),
        finish_reason=finish,
        usage=Usage(),
    )


class FakeInference:
    def __init__(self, response: InferenceResponse) -> None:
        self.response = response
        self.requests = []

    async def infer(self, request):
        self.requests.append(request)
        return self.response


class FakeMedia:
    def __init__(self) -> None:
        self.requests = []

    async def generate(self, request):
        self.requests.append(request)
        artifact = MediaArtifact(
            artifact_type=request.modality.artifact_type,
            media_type="image/png"
            if request.modality is MediaModality.IMAGE
            else "audio/wav",
            file_name="asset.png"
            if request.modality is MediaModality.IMAGE
            else "asset.wav",
            content_base64=base64.b64encode(PNG).decode("ascii"),
            byte_length=len(PNG),
            width=1 if request.modality is MediaModality.IMAGE else None,
            height=1 if request.modality is MediaModality.IMAGE else None,
            duration_seconds=request.duration_seconds,
        )
        now = datetime.now(UTC)
        return MediaResponse(
            request_id=request.request_id,
            modality=request.modality,
            artifacts=[artifact],
            provenance=MediaProvenance(
                engine_id="fake-image",
                engine_version="1.0.0",
                model_id="fake-v1",
                licence="none",
                execution=MediaExecution.LOCAL,
                seed=request.seed,
                parameters=request.parameter_map(),
                inputs=request.inputs,
                started_at=now,
                completed_at=now,
            ),
        )


def _request(type_id: str, **overrides) -> WorkflowStepRequest:
    values = {
        "run_id": "run_1",
        "workflow_id": "test",
        "workflow_version": "1.0.0",
        "step_id": "step",
        "type_id": type_id,
        "type_version": "1.0.0",
        "output_name": "result",
    }
    values.update(overrides)
    return WorkflowStepRequest(**values)


def _execute_body(**overrides) -> dict:
    body = {
        "run_id": "run_1",
        "workflow_id": "test",
        "workflow_version": "1.0.0",
        "step_id": "template",
        "type_id": "template.render",
        "type_version": "1.0.0",
        "configuration": {"template": "Shot {{data.id}}"},
        "inputs": {"data": {"id": "shot-01"}},
        "output_name": "text",
    }
    body.update(overrides)
    return body


def _service(tmp_path, *, inference=None, media=None) -> WorkflowStepService:
    return WorkflowStepService(
        inference=inference or FakeInference(_response()),
        media=media or FakeMedia(),
        artifacts=WorkflowArtifactStore(tmp_path),
    )


def _run(service, request):
    return asyncio.run(service.execute(request))


def test_every_declared_step_type_has_a_handler():
    assert set(HANDLERS) == {
        "text.generate@1.0.0",
        "plan.generate@1.0.0",
        "text.review@1.0.0",
        "text.review@1.1.0",
        "text.validate@1.0.0",
        "template.render@1.0.0",
        "svg.sanitize@1.0.0",
        "foreach.generate@1.1.0",
        "foreach.apply@1.0.0",
        "data.select@1.0.0",
        "data.collect@1.0.0",
        "data.merge@1.0.0",
        "evaluate@1.0.0",
        "media.generate@1.0.0",
        "timeline.build@1.0.0",
        "timeline.render@1.0.0",
        "export.package@1.0.0",
        "bundle.package@1.0.0",
        "human.approval@1.0.0",
    }


def test_text_returns_prose_and_renders_inputs(tmp_path):
    inference = FakeInference(_response("The draft."))
    service = _service(tmp_path, inference=inference)
    result = _run(
        service,
        _request(
            "text.generate",
            configuration={"template": "Write {{request}}", "format": "text"},
            inputs={"request": {"brief": "a"}},
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs == {"result": "The draft."}
    assert "a" in inference.requests[0].messages[-1].content


def test_a_text_step_forwards_and_checks_the_output_budget(tmp_path):
    inference = FakeInference(_response("The draft."))
    service = _service(tmp_path, inference=inference)
    forwarded = _run(
        service,
        _request(
            "text.generate",
            configuration={"template": "Write", "format": "text", "maxTokens": "4096"},
            inputs={"request": {"brief": "a"}},
        ),
    )
    rejected = _run(
        _service(tmp_path),
        _request(
            "text.generate",
            configuration={"template": "Write", "format": "text", "maxTokens": "10"},
            inputs={"request": {"brief": "a"}},
        ),
    )

    assert forwarded.status == "succeeded"
    assert inference.requests[0].parameters.max_tokens == 4096
    assert rejected.status == "failed"
    assert "between 256 and 65536" in rejected.diagnostics[0]


def test_direct_execute_uses_the_provider_default_without_max_tokens(tmp_path):
    inference = FakeInference(_response("The draft."))
    result = _run(
        _service(tmp_path, inference=inference),
        _request(
            "text.generate",
            configuration={"template": "Write", "format": "text"},
        ),
    )

    assert result.status == "succeeded"
    assert inference.requests[0].parameters.max_tokens is None


def test_svg_sanitize_keeps_clean_markup_unchanged(tmp_path):
    clean = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<rect width="10" height="10" fill="#fff"/>'
        '<text font-family="sans-serif">Hi</text></svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": clean}),
    )

    assert result.status == "succeeded"
    assert result.outputs["svg"] == clean
    assert result.outputs["replacements"] == {"items": []}
    assert result.diagnostics == []


def test_svg_sanitize_rewrites_an_import_and_a_web_font(tmp_path):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<style>@import url("https://fonts.googleapis.com/css?family=Roboto");'
        ' .t { font-family: "Roboto", sans-serif; }</style>'
        '<text class="t">Hi</text></svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    cleaned = result.outputs["svg"]
    assert "@import" not in cleaned
    assert "fonts.googleapis.com" not in cleaned
    assert "font-family: sans-serif" in cleaned
    assert len(result.outputs["replacements"]["items"]) == 2
    assert result.diagnostics == result.outputs["replacements"]["items"]


def test_svg_sanitize_removes_an_external_url_but_keeps_a_gradient(tmp_path):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<style>.x { background: url(https://example.com/a.png); '
        'fill: url(#grad); }</style><rect class="x"/></svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    cleaned = result.outputs["svg"]
    assert "example.com" not in cleaned
    assert "background: none" in cleaned
    assert "url(#grad)" in cleaned


def test_svg_sanitize_keeps_the_rule_after_an_import_without_a_semicolon(tmp_path):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<style>@import url("https://e/x")\n.x{fill:red}</style>'
        '<rect class="x"/></svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    cleaned = result.outputs["svg"]
    assert "@import" not in cleaned
    assert ".x{fill:red}" in cleaned
    assert "<rect class=\"x\"/>" in cleaned


def test_svg_sanitize_removes_an_external_img_src(tmp_path):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<foreignObject><img src="https://example.com/a.png"/></foreignObject>'
        '</svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    assert "<img" not in result.outputs["svg"]
    assert "example.com" not in result.outputs["svg"]


def test_svg_sanitize_handles_an_import_without_a_semicolon(tmp_path):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<style>@import url("https://fonts.example/x")</style>'
        '<text>Hi</text></svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    cleaned = result.outputs["svg"]
    assert "@import" not in cleaned
    assert "fonts.example" not in cleaned
    assert "<text>Hi</text></svg>" in cleaned


def test_svg_sanitize_reports_more_than_sixty_four_replacements(tmp_path):
    scripts = "".join("<script/>" for _ in range(70))
    svg = f'<svg xmlns="http://www.w3.org/2000/svg">{scripts}</svg>'

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    assert len(result.outputs["replacements"]["items"]) == 70


def test_svg_sanitize_accepts_a_self_closing_root(tmp_path):
    svg = '<svg xmlns="http://www.w3.org/2000/svg"/>'

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    assert result.outputs["svg"] == svg


def test_svg_sanitize_handles_unquoted_attributes(tmp_path):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<image href=https://e/x.png/>'
        '<use href=https://e/x.svg />'
        '<text font-family=Georgia>Hi</text></svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    cleaned = result.outputs["svg"]
    assert "<image" not in cleaned
    assert "<use" not in cleaned
    assert "https://e/" not in cleaned
    assert 'font-family="serif"' in cleaned


def test_svg_sanitize_rewrites_an_inline_font_style_without_breaking_it(tmp_path):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<text style="font-family: Georgia">Hi</text></svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    cleaned = result.outputs["svg"]
    assert 'style="font-family: serif"' in cleaned
    assert cleaned.endswith("</svg>")


def test_svg_sanitize_removes_events_foreign_objects_namespaced_scripts_and_html_images(
    tmp_path,
):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg" onload="alert(1)">'
        '<svg:script xmlns:svg="http://www.w3.org/2000/svg">alert(2)</svg:script>'
        '<foreignObject><div onclick="run()">x</div></foreignObject>'
        '<rect width="10" height="10" onclick="alert(3)"/>'
        '<img src="https://evil.test/x">'
        '</svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    cleaned = result.outputs["svg"]
    assert "onload" not in cleaned
    assert "onclick" not in cleaned
    assert "script" not in cleaned
    assert "foreignObject" not in cleaned
    assert "<img" not in cleaned
    assert "evil.test" not in cleaned
    assert '<rect width="10" height="10"/>' in cleaned
    assert cleaned.endswith("</svg>")
    assert result.diagnostics


def test_svg_sanitize_removes_boundary_event_handlers_and_unclosed_foreign_objects(
    tmp_path,
):
    cases = [
        (
            '<svg/onload="alert(1)"></svg>',
            "onload",
            "<svg></svg>",
        ),
        (
            '<svg xmlns="http://www.w3.org/2000/svg">'
            '<rect data-x=">" onclick="alert(1)"/></svg>',
            "onclick",
            'data-x=">"',
        ),
        (
            '<svg xmlns="http://www.w3.org/2000/svg">'
            '<foreignObject><div>hidden</div></svg>',
            "hidden",
            "<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>",
        ),
    ]

    for svg, forbidden, expected in cases:
        result = _run(
            _service(tmp_path),
            _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
        )

        assert result.status == "succeeded"
        cleaned = result.outputs["svg"]
        assert forbidden not in cleaned
        assert expected in cleaned
        assert result.diagnostics


def test_svg_sanitize_removes_external_use_feimage_and_links(tmp_path):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<use href="https://example.com/a.svg"/>'
        '<feImage href="https://example.com/b.png"/>'
        '<a href="https://example.com"><text>Site</text></a>'
        '<rect width="10" height="10"/></svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    cleaned = result.outputs["svg"]
    assert "<use" not in cleaned
    assert "<feImage" not in cleaned
    assert "<a " not in cleaned
    assert "example.com" not in cleaned
    assert "<text>Site</text>" in cleaned
    assert "<rect" in cleaned


def test_svg_sanitize_removes_an_external_image_and_scripts(tmp_path):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<script>alert(1)</script>'
        '<image xlink:href="https://example.com/a.png"/>'
        '<rect width="10" height="10"/></svg>'
    )

    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": svg}),
    )

    assert result.status == "succeeded"
    cleaned = result.outputs["svg"]
    assert "<script" not in cleaned
    assert "<image" not in cleaned
    assert "<rect" in cleaned
    assert any("external image" in note for note in result.diagnostics)


def test_svg_sanitize_refuses_text_that_is_not_an_svg(tmp_path):
    result = _run(
        _service(tmp_path),
        _request("svg.sanitize", output_name="svg", inputs={"svg": "not svg"}),
    )

    assert result.status == "failed"
    assert "complete SVG document" in result.diagnostics[0]


def test_text_parses_json_and_strips_a_fence(tmp_path):
    service = _service(
        tmp_path, inference=FakeInference(_response('```json\n{"score": 4}\n```'))
    )
    result = _run(
        service,
        _request(
            "text.review",
            configuration={"template": "{{text}}", "format": "json"},
            inputs={"text": "draft"},
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs == {"result": {"score": 4}}
    assert service.inference.requests[0].parameters.response_format.type.value == (
        "json_schema"
    )


def test_text_json_uses_the_declared_output_schema(tmp_path):
    inference = FakeInference(_response(structured={"score": 4}))
    schema = {
        "type": "object",
        "properties": {"score": {"type": "integer"}},
        "required": ["score"],
    }
    result = _run(
        _service(tmp_path, inference=inference),
        _request(
            "text.generate",
            configuration={"template": "{{request}}", "format": "json"},
            inputs={"request": {"brief": "a"}},
            output_schema=schema,
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs == {"result": {"score": 4}}
    assert inference.requests[0].parameters.response_format.json_schema == schema


def test_text_json_falls_back_when_a_provider_rejects_the_schema(tmp_path):
    class SchemaRejectingInference:
        def __init__(self) -> None:
            self.requests = []

        async def infer(self, request):
            self.requests.append(request)
            if len(self.requests) == 1:
                raise CapabilityNotSupportedError(
                    "Provider does not support json_schema response_format."
                )
            return _response('{"score": 4}')

    inference = SchemaRejectingInference()
    result = _run(
        _service(tmp_path, inference=inference),
        _request(
            "text.generate",
            configuration={"template": "{{request}}", "format": "json"},
            inputs={"request": {"brief": "a"}},
            output_schema={"type": "object"},
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs == {"result": {"score": 4}}
    assert len(inference.requests) == 2
    assert inference.requests[0].parameters.response_format is not None
    assert inference.requests[1].parameters.response_format is None


def test_text_json_does_not_drop_schema_for_an_unavailable_model(tmp_path):
    class MissingModelInference:
        def __init__(self) -> None:
            self.requests = []

        async def infer(self, request):
            self.requests.append(request)
            raise ModelNotFoundError(
                "Model schema-model is not available.",
                provider_id="fake-provider",
                model_id="schema-model",
            )

    inference = MissingModelInference()
    result = _run(
        _service(tmp_path, inference=inference),
        _request(
            "text.generate",
            configuration={"template": "{{request}}", "format": "json"},
            inputs={"request": {"brief": "a"}},
            output_schema={"type": "object"},
        ),
    )

    assert result.status == "failed"
    assert len(inference.requests) == 1
    assert inference.requests[0].parameters.response_format is not None
    assert "model=schema-model" in result.diagnostics[0]


def test_text_retries_up_to_the_bound_and_includes_error_context(tmp_path):
    class AlwaysBusyInference:
        def __init__(self) -> None:
            self.calls = 0

        async def infer(self, request):
            self.calls += 1
            raise ProviderUnavailableError(
                "Provider is busy.",
                provider_id="fake-provider",
                model_id="fake-model",
                retry_after_seconds=0,
            )

    inference = AlwaysBusyInference()
    result = _run(
        _service(tmp_path, inference=inference),
        _request(
            "text.generate",
            configuration={"template": "x", "format": "text"},
            inputs={"request": {"brief": "a"}},
        ),
    )

    assert result.status == "failed"
    assert inference.calls == 4
    assert "provider=fake-provider" in result.diagnostics[0]
    assert "model=fake-model" in result.diagnostics[0]
    assert result.request_id is not None
    assert f"request_id={result.request_id}" in result.diagnostics[0]
    assert result.provider == "fake-provider"


def test_text_redacts_secrets_in_provider_diagnostics(tmp_path):
    class SecretInference:
        async def infer(self, request):
            raise ProviderUnavailableError(
                "rejected api_key=abc123 and sk-supersecret1234567890",
                provider_id="fake-provider",
                model_id="fake-model",
                retryable=False,
            )

    result = _run(
        _service(tmp_path, inference=SecretInference()),
        _request(
            "text.generate",
            configuration={"template": "x", "format": "text"},
            inputs={},
        ),
    )

    assert result.status == "failed"
    assert "abc123" not in result.diagnostics[0]
    assert "sk-supersecret" not in result.diagnostics[0]
    assert "***" in result.diagnostics[0]
    assert "provider=fake-provider" in result.diagnostics[0]


def test_text_fails_fast_for_an_unavailable_model(tmp_path):
    class MissingModelInference:
        def __init__(self) -> None:
            self.calls = 0

        async def infer(self, request):
            self.calls += 1
            raise ModelNotFoundError(
                "Model was not found.",
                provider_id="fake-provider",
                model_id="missing-model",
            )

    inference = MissingModelInference()
    result = _run(
        _service(tmp_path, inference=inference),
        _request(
            "text.generate",
            configuration={"template": "x", "format": "text"},
            inputs={},
        ),
    )

    assert result.status == "failed"
    assert inference.calls == 1
    assert "model=missing-model" in result.diagnostics[0]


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


class FlakyInference:
    def __init__(self) -> None:
        self.calls = 0

    async def infer(self, request):
        self.calls += 1
        if self.calls == 1:
            raise ResourceExhaustedError("busy", retry_after_seconds=0)
        return _response("after retry")


def test_text_retries_a_retryable_provider_error(tmp_path):
    inference = FlakyInference()
    service = _service(tmp_path, inference=inference)
    result = _run(
        service,
        _request(
            "text.generate",
            configuration={"template": "x", "format": "text"},
            inputs={"request": {"brief": "a"}},
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs == {"result": "after retry"}
    assert inference.calls == 2


def test_text_fails_when_the_model_hits_the_limit(tmp_path):
    service = _service(
        tmp_path, inference=FakeInference(_response(finish=FinishReason.LENGTH))
    )
    result = _run(
        service,
        _request(
            "plan.generate",
            configuration={"template": "x", "format": "json"},
            inputs={},
        ),
    )

    assert result.status == "failed"
    assert "token limit" in result.diagnostics[0]



def test_plan_generate_returns_a_structured_shot_plan(tmp_path):
    plan = {
        "shots": [
            {
                "id": "shot-01",
                "sceneId": "scene-01",
                "index": 0,
                "seconds": 6,
                "location": "street",
                "timeOfDay": "night",
                "action": "A car stops.",
                "camera": "wide",
                "prompt": "A car stops on a wet street at night.",
                "aspect": "16:9",
            }
        ]
    }
    inference = FakeInference(_response(structured=plan))
    result = _run(
        _service(tmp_path, inference=inference),
        _request(
            "plan.generate",
            configuration={"template": "Outline: {{context}}", "format": "json"},
            inputs={"request": {"brief": "a"}, "context": {"title": "Night"}},
            output_name="plan",
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs["plan"] == plan
    assert "Night" in inference.requests[0].messages[-1].content


def test_media_generates_and_stores_an_artifact(tmp_path):
    media = FakeMedia()
    service = _service(tmp_path, media=media)
    result = _run(
        service,
        _request(
            "media.generate",
            configuration={"modality": "image"},
            inputs={
                "items": {
                    "shots": [
                        {"id": "shot-01", "prompt": "a street"},
                        {"id": "shot-02", "prompt": "a room"},
                    ]
                }
            },
            output_name="assets",
        ),
    )

    assert result.status == "succeeded"
    assets = result.outputs["assets"]["assets"]
    assert [asset["id"] for asset in assets] == ["shot-01", "shot-02"]
    assert assets[0]["mediaType"] == "image/png"
    assert assets[0]["byteLength"] == len(PNG)
    stored = tmp_path / assets[0]["path"]
    assert stored.read_bytes() == PNG
    assert media.requests[0].inputs[0].artifact_type == "text"


def test_media_rejects_an_unknown_modality(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "media.generate",
            configuration={"modality": "hologram"},
            inputs={"items": {"items": [{"prompt": "x"}]}},
            output_name="assets",
        ),
    )

    assert result.status == "failed"
    assert "modality" in result.diagnostics[0]


def test_media_speech_requires_text(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "media.generate",
            configuration={"modality": "speech"},
            inputs={"items": {"lines": [{"id": "l1", "prompt": "hello"}]}},
            output_name="assets",
        ),
    )

    assert result.status == "failed"
    assert "text" in result.diagnostics[0]


def _asset(shot_id: str, artifact_id: str) -> dict:
    return {
        "id": shot_id,
        "artifactId": artifact_id,
        "sha256": "a" * 64,
        "mediaType": "image/png",
        "path": f"{artifact_id}.png",
        "byteLength": 1,
    }


def test_timeline_builds_frame_quantised_clips(tmp_path):
    service = _service(tmp_path)
    shots = {
        "shots": [
            {"id": "shot-01", "seconds": 1},
            {"id": "shot-02", "seconds": 1},
        ]
    }
    stills = {"assets": [_asset("shot-01", "a" * 64), _asset("shot-02", "b" * 64)]}
    result = _run(
        service,
        _request(
            "timeline.build",
            configuration={"fps": "24"},
            inputs={"shots": shots, "stills": stills},
            output_name="timeline",
        ),
    )

    assert result.status == "succeeded"
    timeline = result.outputs["timeline"]
    assert timeline["durationFrames"] == 48
    assert timeline["tracks"][0]["clips"][0] == {
        "artifactId": "a" * 64,
        "startFrame": 0,
        "endFrame": 24,
    }
    assert timeline["tracks"][0]["clips"][1]["startFrame"] == 24


def test_timeline_refuses_a_cue_after_the_end(tmp_path):
    service = _service(tmp_path)
    shots = {"shots": [{"id": "shot-01", "seconds": 1}]}
    result = _run(
        service,
        _request(
            "timeline.build",
            configuration={"fps": "24"},
            inputs={
                "shots": shots,
                "stills": {"assets": [_asset("shot-01", "a" * 64)]},
                "voice": {"assets": [{"artifactId": "c" * 64, "durationSeconds": 3}]},
            },
            output_name="timeline",
        ),
    )

    assert result.status == "failed"
    assert "longer than its shot" in result.diagnostics[0]


def test_a_web_font_cover_reaches_the_bundle_without_external_references(tmp_path):
    service = _service(tmp_path)
    cover = (
        '<svg xmlns="http://www.w3.org/2000/svg">'
        '<style>@import url("https://fonts.example/roboto.css");'
        ' .t { font-family: "Roboto", sans-serif; }</style>'
        '<text class="t">Hi</text></svg>'
    )
    sanitized = _run(
        service,
        _request("svg.sanitize", output_name="svg", inputs={"svg": cover}),
    )
    assert sanitized.status == "succeeded", sanitized.diagnostics

    bundled = _run(
        service,
        _request(
            "bundle.package",
            configuration={"fileName": "kit.zip"},
            inputs={
                "documents": {
                    "files": [
                        {
                            "name": "01-welcome.md",
                            "mediaType": "text/markdown",
                            "text": "# Welcome",
                        }
                    ]
                },
                "readme": "# Kit",
                "cover": sanitized.outputs["svg"],
            },
        ),
    )

    assert bundled.status == "succeeded", bundled.diagnostics
    with zipfile.ZipFile(tmp_path / bundled.outputs["bundle"]["path"]) as archive:
        names = archive.namelist()
        packaged_cover = archive.read("cover.svg").decode("utf-8")

    assert "manifest.json" in names
    assert "fonts.example" not in packaged_cover
    assert "@import" not in packaged_cover
    assert 'font-family: sans-serif' in packaged_cover


def test_bundle_packages_documents_readme_cover_and_manifest(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "bundle.package",
            configuration={"fileName": "kit.zip"},
            inputs={
                "documents": {
                    "files": [
                        {
                            "name": "01-welcome.md",
                            "mediaType": "text/markdown",
                            "text": "# Welcome",
                        }
                    ]
                },
                "readme": "# Kit",
                "cover": '<svg xmlns="http://www.w3.org/2000/svg"/>',
            },
        ),
    )

    assert result.status == "succeeded", result.diagnostics
    bundle = result.outputs["bundle"]
    manifest = result.outputs["manifest"]
    assert bundle["mediaType"] == "application/zip"
    with zipfile.ZipFile(tmp_path / bundle["path"]) as archive:
        assert sorted(archive.namelist()) == [
            "01-welcome.md",
            "README.md",
            "cover.svg",
            "manifest.json",
        ]
        written = json.loads(archive.read("manifest.json"))
    assert written["fileName"] == "kit.zip"
    assert [item["name"] for item in written["files"]] == [
        "01-welcome.md",
        "README.md",
        "cover.svg",
    ]
    assert len(written["files"][0]["sha256"]) == 64
    stored_manifest = json.loads((tmp_path / manifest["path"]).read_text())
    assert stored_manifest["fileCount"] == 3
    # fileCount counts content files. manifest.json is a fourth zip entry.
    assert len(written["files"]) == stored_manifest["fileCount"]


def test_bundle_refuses_duplicate_or_unsafe_names(tmp_path):
    duplicate = _run(
        _service(tmp_path),
        _request(
            "bundle.package",
            inputs={
                "documents": {
                    "files": [
                        {"name": "guide.md", "text": "a"},
                        {"name": "guide.md", "text": "b"},
                    ]
                }
            },
        ),
    )
    unsafe = _run(
        _service(tmp_path),
        _request(
            "bundle.package",
            inputs={"documents": {"files": [{"name": "../escape.md", "text": "a"}]}},
        ),
    )
    reserved = _run(
        _service(tmp_path),
        _request(
            "bundle.package",
            inputs={"documents": {"files": [{"name": "Manifest.json", "text": "a"}]}},
        ),
    )

    assert duplicate.status == "failed"
    assert "more than once" in duplicate.diagnostics[0]
    assert unsafe.status == "failed"
    assert "safe name" in unsafe.diagnostics[0]
    assert reserved.status == "failed"
    assert "reserved" in reserved.diagnostics[0]


def test_approval_waits_for_a_person(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "human.approval",
            configuration={"prompt": "Approve?"},
            inputs={"subject": {"id": "x"}},
        ),
    )

    assert result.status == "waiting_for_approval"
    assert result.outputs == {}


def test_an_unknown_step_type_fails(tmp_path):
    result = _run(_service(tmp_path), _request("unknown.step"))

    assert result.status == "failed"
    assert "Unsupported step type" in result.diagnostics[0]


def test_artifact_store_refuses_bad_ids(tmp_path):
    store = WorkflowArtifactStore(tmp_path)

    with pytest.raises(ArtifactError):
        store.get("../escape")
    with pytest.raises(ArtifactError):
        store.get("f" * 64)


def test_the_execute_route_returns_step_outputs_and_failures():
    body = _execute_body()
    with LoopbackTestClient(make_app([])) as client:
        response = client.post("/v1/workflow/steps/execute", json=body)
        unknown = client.post(
            "/v1/workflow/steps/execute",
            json={**body, "type_id": "missing.type"},
        )

    assert response.status_code == 200, response.text
    payload = response.json()
    assert payload["status"] == "succeeded"
    assert payload["outputs"]["text"] == "Shot shot-01"
    assert unknown.status_code == 200
    assert unknown.json()["status"] == "failed"


def test_the_execute_route_rejects_requests_above_the_bounds():
    with LoopbackTestClient(make_app([])) as client:
        long_value = client.post(
            "/v1/workflow/steps/execute",
            json=_execute_body(
                configuration={"template": "x" * (MAX_CONFIGURATION_VALUE + 1)}
            ),
        )
        too_many = client.post(
            "/v1/workflow/steps/execute",
            json=_execute_body(
                inputs={f"value{i}": i for i in range(MAX_INPUT_ITEMS + 1)}
            ),
        )

    assert long_value.status_code == 422
    long_error = long_value.json()["error"]
    assert long_error["code"] == "invalid_request"
    assert any(
        str(MAX_CONFIGURATION_VALUE) in error["msg"]
        for error in long_error["details"]["errors"]
    )
    assert too_many.status_code == 422
    too_many_error = too_many.json()["error"]
    assert too_many_error["code"] == "invalid_request"
    assert any(
        str(MAX_INPUT_ITEMS) in error["msg"]
        for error in too_many_error["details"]["errors"]
    )


def test_step_request_allows_values_at_the_bounds():
    request = _request(
        "text.generate",
        configuration={"template": "x" * MAX_CONFIGURATION_VALUE},
        inputs={f"value{i}": i for i in range(MAX_INPUT_ITEMS)},
    )

    assert len(request.configuration["template"]) == MAX_CONFIGURATION_VALUE
    assert len(request.inputs) == MAX_INPUT_ITEMS


@pytest.mark.skipif(shutil.which("ffmpeg") is None, reason="ffmpeg is not installed")
def test_render_writes_an_mp4(tmp_path):
    store = WorkflowArtifactStore(tmp_path)
    first = store.put_bytes(PNG, "image/png")
    second = store.put_bytes(PNG + b"", "image/png")
    timeline = {
        "fps": 24,
        "width": 64,
        "height": 36,
        "sampleRateHz": 48000,
        "durationFrames": 48,
        "tracks": [
            {
                "kind": "video",
                "clips": [
                    {"artifactId": first.artifact_id, "startFrame": 0, "endFrame": 24},
                    {
                        "artifactId": second.artifact_id,
                        "startFrame": 24,
                        "endFrame": 48,
                    },
                ],
            }
        ],
    }
    service = WorkflowStepService(
        inference=FakeInference(_response()),
        media=FakeMedia(),
        artifacts=store,
    )
    result = _run(
        service,
        _request(
            "timeline.render",
            inputs={"timeline": timeline},
            output_name="video",
        ),
    )

    assert result.status == "succeeded", result.diagnostics
    video = result.outputs["video"]
    assert video["mediaType"] == "video/mp4"
    assert video["byteLength"] > 0
    assert (tmp_path / video["path"]).is_file()


@pytest.mark.skipif(
    shutil.which("ffmpeg") is None or shutil.which("ffprobe") is None,
    reason="ffmpeg is not installed",
)
def test_render_mixes_an_effect_track(tmp_path):
    store = WorkflowArtifactStore(tmp_path)
    still = store.put_bytes(PNG, "image/png")
    effect_path = tmp_path / "effect.wav"
    with wave.open(str(effect_path), "wb") as wav:
        wav.setnchannels(1)
        wav.setsampwidth(2)
        wav.setframerate(48000)
        wav.writeframes(b"\x00\x00" * 2400)
    effect = store.put_bytes(effect_path.read_bytes(), "audio/wav")
    timeline = {
        "fps": 24,
        "width": 64,
        "height": 36,
        "sampleRateHz": 48000,
        "durationFrames": 12,
        "tracks": [
            {
                "kind": "video",
                "clips": [
                    {"artifactId": still.artifact_id, "startFrame": 0, "endFrame": 12}
                ],
            },
            {
                "kind": "effect",
                "clips": [
                    {"artifactId": effect.artifact_id, "startFrame": 0, "endFrame": 12}
                ],
            },
        ],
    }
    service = WorkflowStepService(
        inference=FakeInference(_response()),
        media=FakeMedia(),
        artifacts=store,
    )

    result = _run(
        service,
        _request(
            "timeline.render",
            inputs={"timeline": timeline},
            output_name="video",
        ),
    )

    assert result.status == "succeeded", result.diagnostics
    video = result.outputs["video"]
    probe = subprocess.run(
        [
            "ffprobe",
            "-v",
            "error",
            "-select_streams",
            "a",
            "-show_entries",
            "stream=codec_type",
            "-of",
            "csv=p=0",
            str(tmp_path / video["path"]),
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    assert probe.stdout.strip() == "audio", probe.stderr


def test_voice_starts_with_its_shot(tmp_path):
    shots = {"shots": [{"id": "shot-01", "seconds": 1}, {"id": "shot-02", "seconds": 1}]}
    stills = {"assets": [_asset("shot-01", "a" * 64), _asset("shot-02", "b" * 64)]}
    voice = {
        "assets": [
            {"artifactId": "c" * 64, "durationSeconds": 0.25},
            {"artifactId": "d" * 64, "durationSeconds": 0.25},
        ]
    }
    result = _run(
        _service(tmp_path),
        _request(
            "timeline.build",
            configuration={"fps": "24"},
            inputs={"shots": shots, "stills": stills, "voice": voice},
            output_name="timeline",
        ),
    )

    assert result.status == "succeeded"
    tracks = {track["kind"]: track for track in result.outputs["timeline"]["tracks"]}
    assert [clip["startFrame"] for clip in tracks["voice"]["clips"]] == [0, 24]
    assert [clip["endFrame"] for clip in tracks["voice"]["clips"]] == [6, 30]


def test_an_effect_starts_with_its_shot(tmp_path):
    shots = {"shots": [{"id": "shot-01", "seconds": 1}, {"id": "shot-02", "seconds": 1}]}
    stills = {"assets": [_asset("shot-01", "a" * 64), _asset("shot-02", "b" * 64)]}
    effects = {
        "assets": [
            {"artifactId": "e" * 64, "durationSeconds": 0.5, "shotId": "shot-02"}
        ]
    }
    result = _run(
        _service(tmp_path),
        _request(
            "timeline.build",
            configuration={"fps": "24"},
            inputs={"shots": shots, "stills": stills, "effects": effects},
            output_name="timeline",
        ),
    )

    assert result.status == "succeeded"
    tracks = {track["kind"]: track for track in result.outputs["timeline"]["tracks"]}
    assert tracks["effect"]["clips"][0]["startFrame"] == 24
    assert "effects" not in tracks


def test_an_empty_text_result_reports_the_provider(tmp_path):
    service = _service(tmp_path, inference=FakeInference(_response(text="")))
    result = _run(
        service,
        _request(
            "text.generate",
            configuration={
                "instruction": "Write.",
                "template": "{{instruction}}",
                "format": "text",
            },
            inputs={"request": {"title": "The Quiet Part"}},
            output_name="text",
        ),
    )

    assert result.status == "failed"
    assert "empty text" in result.diagnostics[0]
    assert result.provider == "fake"


def _video_ref(artifact) -> dict[str, object]:
    return {
        "artifactId": artifact.artifact_id,
        "sha256": artifact.sha256,
        "mediaType": artifact.media_type,
        "path": artifact.path,
        "byteLength": artifact.byte_length,
    }


def test_export_writes_the_video_and_manifest(tmp_path):
    store = WorkflowArtifactStore(tmp_path)
    source = store.put_bytes(b"fake-mp4-bytes", "video/mp4")
    service = WorkflowStepService(
        inference=FakeInference(_response()),
        media=FakeMedia(),
        artifacts=store,
    )
    result = _run(
        service,
        _request(
            "export.package",
            inputs={"video": _video_ref(source)},
            output_name="export",
            configuration={"fileName": "episode-01.mp4"},
        ),
    )

    assert result.status == "succeeded", result.diagnostics
    exported = result.outputs["video"]
    manifest_ref = result.outputs["manifest"]
    assert exported["mediaType"] == "video/mp4"
    assert exported["sha256"] == source.sha256
    assert (tmp_path / exported["path"]).read_bytes() == b"fake-mp4-bytes"
    assert manifest_ref["mediaType"] == "application/json"

    manifest = json.loads((tmp_path / manifest_ref["path"]).read_text(encoding="utf-8"))
    assert manifest["schemaVersion"] == 1
    assert manifest["runId"] == "run_1"
    assert manifest["workflowId"] == "test"
    assert manifest["stepId"] == "step"
    assert manifest["sourceArtifactId"] == source.artifact_id
    assert manifest["video"]["sha256"] == source.sha256
    assert manifest["video"]["byteLength"] == len(b"fake-mp4-bytes")
    assert manifest["fileName"] == "episode-01.mp4"


def test_export_needs_a_video_reference(tmp_path):
    result = _run(
        _service(tmp_path),
        _request("export.package", inputs={}, output_name="export"),
    )

    assert result.status == "failed"
    assert "video artifact" in result.diagnostics[0]


def test_export_fails_when_the_artifact_is_missing(tmp_path):
    video = {
        "artifactId": "a" * 64,
        "sha256": "b" * 64,
        "mediaType": "video/mp4",
        "path": "missing.mp4",
        "byteLength": 1,
    }
    result = _run(
        _service(tmp_path),
        _request("export.package", inputs={"video": video}, output_name="export"),
    )

    assert result.status == "failed"
    assert "cannot be read" in result.diagnostics[0]
