---
title: Face coverage
---

Face coverage measures where good faces are lost: how often a person walked past a camera close enough for a usable face, and whether
[face recognition](faces.md) read one. Run it before and after you change a face setting, a camera's placement or its stream, and compare
the two.

It reports numbers only, per camera. It shows no face, no name and no picture, and it writes nothing to your tracks, their faces or their
events. Nothing is deleted.

## Starting a measurement

Only admins can start one. Face recognition must be on. In the app, open **System**, find the **Face coverage** card and press **Run**
(**Run again** once there is a result). The card uses the default days and sample, shows the progress while it runs, and says why if one
already runs. Through the API:

```
POST /api/v1/faces/coverage
{ "days": 7, "sample": 50 }
```

- `days`: how far back to look, 1 to 30. The default is 7.
- `sample`: how many recent person tracks to read again in detail, 0 to 200. The default is 50, and 0 skips the [dense re-read](#the-dense-re-read).

The answer (202) comes at once, with the run's `id` and its `state`: `planning` while the analysis reads the window's tracks, then
`reading` while the dense re-read's work waits or runs, then `done` (`failed` if the tracks could not be read). `GET /api/v1/faces/coverage`
returns the latest measurement, with the dense re-read's
counts so far, whether face recognition is on or off. It returns 404 before the first measurement. Only one measurement runs at a time:
while one is planning, or while any of its re-read work is still queued (also work left from before a restart), starting another answers 409.

The latest measurement is shown on the **System** page, in the **Face coverage** card, which admins see while face recognition is on, with a result or without. It is kept in
memory only, so a restart forgets it.

## What the analysis counts

The analysis reads the stored person tracks of the window and the faces the normal passes read of them. Per camera:

| Column | What it counts |
|---|---|
| **Tracks** | Person tracks that ended in the window. Weak tracks are left out. |
| **With face** | Tracks with at least one face read. |
| **Face height** | The median of each track's largest face read, in the main stream's pixels. |
| **Quality** | The median of each track's best face quality, from 0 to 1. |
| **Face 80 px** | Tracks with a face read at least 80 px high: the least size of a sample. |
| **Nearest cut** | Tracks whose largest box touched an edge of the picture. |
| **Second pass skipped** | Tracks whose first pass read a face with a confidence at or above the least confidence. |
| **Head estimate** | The median head height at each track's largest box. |
| **Lost faces** | Tracks whose head estimate was at least 80 px while no face was read that large. |

The answer also holds the spread of face heights (under 40, 40 to 79, 80 to 119, and 120 px or more) and of quality (under 0.3, 0.3 to
0.55, and 0.55 or more).

Some of these explain how faces get lost:

- **Nearest cut.** A person walking towards a camera is often cut at the bottom of the picture when nearest. Before December 2026 the
  second pass read only boxes wholly inside the picture, so that moment was never read again; now a box cut at the bottom is read too
  (see [How faces are picked](./faces.md#how-faces-are-picked)), and a high count here is no longer a loss by itself. The count is
  unchanged, so tracks of before and after compare.
- **Second pass skipped.** Before December 2026 the second pass ran only when no face read so far had a confidence at or above the least
  confidence (the camera's match threshold, `faces.match_threshold`; a face marked small never counted), so one such read made far away
  stopped the near read. Now only a sure name skips it (two faces agree and the best could be a sample), so a track counts here when it
  is older, was named surely, or its second pass found no face. The jobs themselves are gone once done, so this is worked out from the faces: every face of the track came from its first job, and
  one of them reached the least confidence. A second pass that ran and found no face counts as skipped too.
- **Head estimate.** A standing person's head is about a seventh (1/7) of their height. The estimate is a seventh of the largest box's
  height, in the main stream's pixels. A box cut at an edge is shorter than the person, so for such a track the estimate is lower than the
  real head. It is empty for a camera whose main stream size is not known yet.

A window with more than 20,000 tracks reads the newest 20,000, and the answer says so (`capped`).

## The dense re-read

The dense re-read takes up to `sample` of the window's newest person tracks, each camera in turn, and reads each one again every half
second, up to 120 moments a track. A longer track's moments are spread over it.

In each frame it looks only at the head: the top 30 % of the person's box, a quarter of its width wider on each side and a tenth of its
height higher. That crop goes to the face detector at its own size, up to 1,280 px, so a near face keeps its pixels. The normal pass
shrinks the whole person box to 320 px instead. Per track it keeps the largest face found, its quality, where in the track it was, and
whether the person's box touched an edge then. It never compares a face with anyone and never stores one.

Per camera, the card shows:

| Column | What it counts |
|---|---|
| **Done** | Tracks whose re-read has ended. |
| **Best face** | The median of each track's largest face the re-read found. |
| **Normal face** | The median of each track's largest face the normal passes read. |
| **Best quality** | The median of each track's best quality the re-read found. |
| **Best 80 px** | Tracks where the re-read found a face of at least 80 px. |
| **Normal 80 px** | Tracks the normal passes read at that size. |
| **Gained** | Tracks where the re-read reached 80 px and the normal passes did not. |
| **Best at** | Where the best face was, as the median share of the track: 0 % its start, 100 % its end. |
| **Best cut** | Tracks whose best face was in a frame where the person's box touched an edge. |

The re-read is background work, the last in line. It goes through the same queue and start gate as the other background analysis
(the catch-up, the second look at skipped frames and re-analysis) and starts only when none of them, and no live work, is waiting. It
runs at the pace the live load allows, so it never slows live detection; on a busy server it can take a while.
