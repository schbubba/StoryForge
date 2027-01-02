# ruff: noqa: F405
"""Workflow step runtime text, SVG and provider tests."""

from __future__ import annotations

from tests.unit._workflow_step_support import *  # noqa: F401,F403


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
        "report.generate@1.0.0",
        "database.query@1.0.0",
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



