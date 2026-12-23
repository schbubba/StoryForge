# M9: Media Production — Capability and Coverage Summary

**Status:** Historical snapshot. M9 media production merged on 2026-12-07 in
#171, #172, #173, #174, #175 and #176; #170, #167, #169, #162, #168 and #163 are
complete. Generated video was removed from the milestone (#166) because it needs
model weights and real GPU runs. No GPU or model weights are required for the
default engines, which are deterministic fakes behind the real contract.

The old C# production commands (`episode shots`, `voice cast`, `voice lexicon`,
`music plan`/`music render`, `sfx` and `episode assemble`) and their project
pipeline were later removed. The general workflow step types now support
`media.generate`, `timeline.build`, `timeline.render` and `export.package`.
The former `short-drama-production` example is archived under
`archive/workflows/short-drama-production` and is not part of the default
distribution (#989).

## What M9 delivered (historical)

### Media contract (#170)

The Python service owns `POST /v1/media/generate` for the image, speech, music,
sound-effect and video modalities. A request names the modality, prompt or text,
duration, seed, dimensions, engine and explicit parameters; the response carries
one or more artifacts with their media type, bytes and provenance.

- Engine selection is explicit: a request may pin an engine id, and an unknown id
  fails with `media_engine_not_found`, whose public details list the registered ids,
  rather than falling back silently.
- Every artifact records the engine, model version, parameters, seed, licence and
  the content hashes of its inputs, so a stored asset can be traced to the request
  that produced it.
- Deterministic fake engines (`fake-image`, `fake-speech`, `fake-music`,
  `fake-sound-effect`, `fake-video`) implement the same contract as the optional
  real engines, so every pipeline is testable without a GPU.
- StoryForge stores each returned file append-only with a `manifest.json`, and
  records `image`, `audio` or `video` graph nodes linked to the input artifact;
  see the [.NET application README](../dotnet/README.md) for the
  on-disk layout.

### Shot list and stills (#167)

`ShotPlanBuilder` turns an approved scene plan and a style bible into a deterministic
shot list: stable ids, framing, camera move, target length, characters, location,
seed, reference images and prompt. The same inputs always produce the same
`shots.json` and its hash.

`episode shots generate` renders one still per shot through the media contract and
stores it like any other asset. `episode shots style` writes or prints the style
bible the plan is derived from. A shot with no stored still blocks assembly rather
than rendering a blank frame.

Reference images are recorded only: they appear in the shot list, the prompt
names them, and `episode shots plan` prints a `referencesNote=` line that says no
engine reads them. The media contract has no image input, so no engine receives
the file and no `reference_*` parameter is sent.

### Voice (#169)

`voice cast set` records one engine and voice per character, with optional rate,
pitch and loudness; `voice lexicon set` records pronunciation replacements.
`voice render` extracts `character: line` dialogue from the generated scenes,
applies the lexicon, and sends each line to the Python service, which owns speech
synthesis, pitch and loudness normalization.

Rendered lines are stored as media assets and recorded in the voice manifest.
Identical text with identical voice settings and lexicon is reused from that
manifest instead of being requested twice. An uncast character or unknown
speaker is reported with its line id and does not stop the other lines.

### Music (#162)

`music plan` derives a cue sheet from the scene plan: one cue per scene with enough
beats, a mood chosen from whole-token matches in the objective and beats, a start
accumulated across scenes, a length bounded by `MinCueSeconds` and `MaxCueSeconds`,
a target level and a stable seed. Scenes with no beats, or too short to hold a cue,
are listed as silent rather than guessed at.

`music render` renders each cue through the media contract and stores the result
beside the cue sheet. Cues are normalized to their target level before ducking.

### Sound effects (#168)

`sfx add` records a curated effect with its source, licence, attribution, tags and
duration; `sfx validate` checks the manifest against a distribution profile and,
for commercial distribution, refuses any licence that is not a public-domain
dedication, a CC BY or CC BY-SA name with a version, `commercial` or
`royalty-free`; long-form names are not aliases. `sfx plan` places
explicit effect markers from the scene plan, and `sfx render` renders them, with
`--generate-missing` asking the media contract for effects the manifest lacks.
`sfx credits` lists the attribution a finished episode needs, built from the stored
result rows, so a generated effect carries the licence and attribution the service
reported. A licence that needs attribution but has none stops the credit file. If
only the credit write fails, the placed rows stay in `results.json` and `sfx
render` reports `credits=warning error=...` without changing their status.

### Episode assembly (#163)

`episode assemble --out <file.mp4>` builds a canonical timeline and renders it.

- `TimelineBuilder` lays out dialogue with lead-in and gaps, grows a scene when
  dialogue runs past its planned length, quantises every scene to whole frames,
  splits a scene's frames between its shots, and places music and effects at
  absolute positions. The same inputs always produce byte-identical JSON and the
  same frame count.
- The timeline record is written with a Markdown view and a content hash before
  any rendering happens.
- The Python service renders the timeline with ffmpeg: stills with deterministic
  camera moves, dialogue, ducked music, effects, a `mov_text` subtitle stream,
  loudness normalization, and the requested frame rate and size.
- The renderer returns a receipt with the observed duration, frame count and stream
  types. StoryForge checks that receipt against the timeline's declared frame count
  and duration before reporting success, so a truncated or silent render fails
  instead of shipping.
- Every ffmpeg and ffprobe call has a deadline: 30 minutes by default, changed with
  the renderer's `--timeout-seconds`.
  A timeout and unreadable probe output both report an `AssemblyError`.
- The `.srt` sidecar is replaced only after a successful render, so a failed render
  keeps the previous file. Only the loudnorm digital-silence error retries without
  normalization; other ffmpeg failures are reported once with their stderr.

Default render settings are 30 fps, 1280x720 and -16 LUFS, with 0.25 s of dialogue
lead-in and 0.15 s between lines.

## Verification

- StoryForge tests: 1088 passed, 0 failed; client suites: 51 passed, 0 failed.
  Coverage includes the canonical timeline round trip, frame quantisation, duplicate
  still tie-breaking, music and effect placement, licence enforcement and CLI parsing.
- Python tests: 301 passed, 1 skipped. Coverage includes the media contract, engine
  selection, every fake engine, and the ffmpeg renderer.
- `PythonEpisodeRendererTests` drives the real path end to end: a timeline built in
  C#, rendered by the Python service with ffmpeg, and checked against its receipt.
- `dotnet build InferencePlatform.sln -c Release` completes with no warnings.

## Limitations

- Generated video is not implemented. The video contract and `fake-video` exist, but
  no video engine has been run; generated video is tracked outside this milestone.
- At M9 there was no real image engine; stills came from `fake-image` unless an
  operator supplied one. OpenAI Images, Together Images and the REST media adapter
  were added later.
- At M9, only the deterministic fakes and the contracts they implement were
  exercised by the test suites. Later releases added Kokoro, ACE-Step, Deepgram
  speech and hosted image definitions.
- Camera moves are single-layer zooms and pans over a still, not true parallax.
- Ducking is speech-keyed gain automation, not a mix decision.
- The cue sheet emits one cue per scene. The timeline builder places every cue it is
  given, in order, but nothing yet produces more than one cue for a scene.
- Sound-effect placement comes from explicit markers in the scene plan, not from
  language analysis of the prose.
