# Short-drama production

This package describes one short-drama episode end to end. It validates, but a
full run needs an image, speech, music and effect engine; that run is not yet
verified.

## Stages

1. `outline` plans the episode from the brief and the story context.
2. `outline-approval` pauses the run for a person.
3. `draft` writes the episode.
4. `review` scores the draft.
5. `draft-approval` pauses the run again before media.
6. `shots` turns the outline into six shots.
7. `voice-lines` writes one line per shot.
8. `stills` makes one image per shot.
9. `voice` makes one speech file per line.
10. `sound-plan` plans one music bed and an effect per shot.
11. `music` and `effects` make those audio assets.
12. `timeline` places the clips on a 24 fps timeline.
13. `render` writes one MP4.
14. `export` copies the MP4 into a stable artifact and writes a JSON manifest
    with the hashes and source ids.

## What it needs

- An image engine, a speech engine, a music engine and an effect engine in the
  inference service. The package does not name engines, so each modality must
  resolve to exactly one engine, or set `engine` in the step config.
- ffmpeg on `PATH` for the `render` step.
- A model with a large output limit for the text steps.

## Approval

Both approval steps use `human.approval`. The run waits in
`waiting_for_approval` until a decision arrives. A rejection ends the run as
`cancelled` with `approval.rejected`.

## Media transport

A media asset crosses a step as an artifact reference: id, SHA-256, media type,
path and byte length. The bytes stay in the artifact store. The timeline and the
render step read them by id.

## Run it

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow run \
  --id short-drama-production --version 1.0.0 \
  --inputs inputs.json --project <projectId> --data data
```

The run pauses at `outline-approval`. Approve it with
`workflow approve <runId> outline-approval --decision approved --data data`
to resume the run. It pauses again at `draft-approval`; approve that step in
the same way to continue.

`inputs.json` needs `brief` and `context` objects, as in
`short-drama-episode`.
