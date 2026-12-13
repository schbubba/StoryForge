import pytest

from inference.json_output import JsonObjectParseError, parse_json_object


@pytest.mark.parametrize(
    "text",
    [
        '{"score": 4}',
        '```json\n{"score": 4}\n```',
        'Here is the review:\n{"score": 4}\nUse it.',
        '[Review] {"score": 4}',
    ],
)
def test_accepts_one_json_object_with_light_wrapping(text):
    assert parse_json_object(text) == {"score": 4}


@pytest.mark.parametrize(
    "text",
    [
        '{"score": 4',
        '[{"score": 4}]',
        '```json\n[{"score": 4}]\n```',
        'Here: [{"score": 4}]',
        '["x", {"score": 4}]',
        '[1, {"score": 4}]',
        '["x"] {"score": 4}',
        "",
    ],
)
def test_refuses_arrays_and_partial_objects(text):
    with pytest.raises(JsonObjectParseError):
        parse_json_object(text)
