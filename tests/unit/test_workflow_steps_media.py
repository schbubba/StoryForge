# ruff: noqa: F405
"""Workflow step runtime media, bundle, route, render and export tests."""

from __future__ import annotations

from tests.unit._workflow_step_support import *  # noqa: F401,F403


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


def test_report_generate_fails_closed_in_the_runtime(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "report.generate",
            configuration={
                "reportKey": "client-status-report",
                "definitionVersion": "1",
                "templateKey": "default-project",
                "templateVersion": "1",
                "format": "xlsx",
            },
        ),
    )

    assert result.status == "failed"
    assert result.outputs == {}
    assert "host-only" in result.diagnostics[0]


def test_database_query_fails_closed_in_the_runtime(tmp_path):
    result = _run(
        _service(tmp_path),
        _request(
            "database.query",
            configuration={
                "connectionId": "dbc_items",
                "queryId": "dbq_items",
                "queryVersion": "1",
                "rowLimit": "10",
            },
        ),
    )

    assert result.status == "failed"
    assert result.outputs == {}
    assert "host-only" in result.diagnostics[0]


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
