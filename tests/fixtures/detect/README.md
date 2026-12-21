# Golden clips for the detector

The golden regression test (`tests/Bullseye.Tests.Component/Ai/GoldenClipTests.cs`) runs every
shipped model over four clips and compares its tracks with the ones recorded here. The clips themselves are **not in git and
never will be**: one of them shows a car's number plate. No frame of them is committed, logged or pasted.

## The clips

- **Who made them:** the project owner, on their own cameras at their own property, for this test.
- **Consent:** the owner provided them for testing. Whether everyone who appears in them agreed to that use is for the owner
  to confirm; until then, the clips stay out of the repository and are not shared further.
- **Where they live:** `.superpowers/fixtures/detect/` of a checkout (git-ignored), or wherever `BULLSEYE_DETECT_CLIPS` points.
  `clips.sha256` here pins each file; the test refuses a clip that differs.

| Clip | What is in it | Size, codec |
| --- | --- | --- |
| `3_persons_go_behind_trees_and_foliage_pets_a_dog_and_walks_away.mp4` | three people pass behind trees and foliage; one pets a dog and walks away | 1280 x 720, H.264, about 15 fps, 21.5 s |
| `laggy_twitchy_video_dune_car_with_visible_lp_drives_people_come_out_and_it_drives_in.mp4` | an entrance: a car drives up, people get out, it drives in; the stream stutters; **the plate is readable** | 1920 x 1080, H.265, 25 fps, 30.4 s |
| `person_on_dune_while_camera_moves_with_ptz_presets.mp4` | a person at an entrance while the PTZ camera moves between presets (the PTZ move's regression case) | 1920 x 1080, H.265, 25 fps, 57.4 s |
| `person_walks_by_and_walks_away.mp4` | one person walks across a garden and away; no plate | 1920 x 1088, H.264, 25 fps, 19.0 s |

## The expected tracks

`<model>.tracks.json`, one per shipped entry of `src/Bullseye.Ai.Inference/models.json`. Each holds, per clip, the number of
frames at 5 fps and every confirmed track: its label, the frame it was first seen and last matched, and
`[frame, x1, y1, x2, y2]` (fractions of the picture) for every frame it was matched. Labels and boxes only, no picture.

How they are made: each clip decoded at 5 fps and 640 px wide by the `ffmpeg` binary (until the AI host's decoder exists), the model
on ONNX Runtime's CPU execution provider with one thread, every detection at or above 0.1, and our tracker at the default
`detection.min_score` of 0.5.

The tolerance (made strict): the track count per clip exact; each recorded track matched by one
of the same label whose first and last frames are within 2 frames, with no track left over; and on every frame where both
are alive, the same frames matched, each pair of boxes at an IoU of at least 0.5.

## The PTZ moves

`ptz-moves.json` holds the times the PTZ clip's camera moves, which `PtzClipTests` replays as the camera's PTZ
state. They were measured, not marked by hand: ffmpeg's scene score between frames at 5 fps. The walking person moves the score
too, so the owner should confirm them against the clip.

## Running and recording

```
BULLSEYE_TEST_MODELS=<folder with the shipped .onnx files> dotnet test tests/Bullseye.Tests.Component --filter GoldenClipTests
```

Without the model files, the clips or `ffmpeg` (on the PATH, or `BULLSEYE_FFMPEG`), the test is skipped with the reason.
After a deliberate change of model, decoder or tracker, record again with `BULLSEYE_GOLDEN_RECORD=1` and have the owner check
the new tracks by eye against the clips in the PR.

## The short-pass bench

`ShortPassBench` measures how many short crossings (a person in view for a second or two) become events, and how many events
match nothing that crossed. It runs one camera's footage through the real pipeline under each variant: every detector rate the
set asks for, in the clips' own pixels and, when the set names the camera's picture, in that shape (a squeezed sub stream).

A set is a folder outside git: the clips and a `passes.json` that lists, on one timeline in seconds, where each clip starts and
every crossing of the labels it covers. The format is in the summary of `PassSet` in `ShortPassBench.cs`. Footage that shows
people stays out of git, so only public clips may ever be given to CI; with no set, or no ffmpeg, it is skipped.

```powershell
$env:BULLSEYE_TEST_MODELS = "<folder with the model files>"; $env:BULLSEYE_SHORT_PASSES = "<set folder>"; dotnet test tests/Bullseye.Tests.Component --filter "FullyQualifiedName~ShortPassBench" --logger "console;verbosity=detailed"
```

It prints, per variant, the passes caught, the events that matched none, and the times of the passes missed. A set's optional
`floor` (a share, 0 to 1) fails the run when a variant catches less.
