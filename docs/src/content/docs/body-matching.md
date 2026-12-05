---
title: Body matching
---

Body matching measures how well the image vectors [smart search](smart-search.md) stores for person tracks tell one person from
another across cameras and days. It answers one question before any
cross-camera matching is built: when the same person comes back, on another camera or another day, does their body still look like them,
and how often does someone else look closer?

It reports numbers only, per camera and per bucket of time. It shows no name, no track and no picture, and it writes nothing to your
tracks, their faces or their events. Nothing is deleted.

## Starting a measurement

Only admins can start or read one. Face recognition must be on to start one. There is no card in the app yet; start it through the API:

```
POST /api/v1/faces/body-matching
{ "days": 30 }
```

- `days`: how far back to look, 1 to 30. The default is 30.

The answer (202) comes at once, with the run's `id` and its `state`: `planning` while it reads the window's tracks, faces and vectors,
then `done`, or `failed` if the reading failed; Bullseye's log then says why, by the error's type and message only. `GET /api/v1/faces/body-matching` returns the latest measurement, whether face recognition
is on or off. It returns 404 before the first measurement. Only one measurement runs at a time: while one is planning, starting another
answers 409.

It queues no background work: it reads what is already stored, so it never waits behind live detection. The latest measurement is kept in
memory only, so a restart forgets it.

## What the truth is

The measurement needs to know which tracks are the same person. It takes that from faces: a person track of the window counts as one
person when a clear face of it named them at the match threshold. A face whose quality is under the clarity floor names no one here. A
track that is still open or was deleted is skipped.

A named track is left out when:

- its clear faces name two different people,
- an admin reviewed it as wrong for its person, or
- it was marked **Not &lt;name&gt;** for its person.

Tracks a face named wrongly can still slip in. Such a mistake almost always makes the figures worse. A wrong name puts two people in a
pair counted as one person, whose score is usually low, so fewer of those pairs pass. It also puts one person in a pair counted as two
people, whose score is high, which raises the thresholds. So the real figures are, if anything, better than the measured ones. The one
case where a mistake flatters them: a face mixed up two people who also look alike, such as siblings or two people in one uniform. Their
pairs score high and are counted as one person.

To keep one long visit from weighing for many, at most 3 tracks of one person on one camera in one UTC day are scored, the earliest.

The answer's `truth` counts what was read:

| Field | What it counts |
|---|---|
| `tracks` | Tracks kept as truth, before the 3 a day limit. |
| `reviewed` | Of them, tracks an admin reviewed as right for their person. |
| `unreviewed` | Of them, tracks with no review for their person. |
| `excluded` | Named tracks left out, for the reasons above. |
| `people` | People the truth holds. |
| `withoutVector` | Tracks that were read for scoring (the truth after the 3 a day limit, and the tracks of the sampled one-picture pairs) with no stored vector of the measured model: none of their pairs can be scored. |
| `capped` | One person's named faces in the window reached 50,000, and only their newest were read. |

## How pairs are scored

The measurement scores the image vectors [smart search](smart-search.md) stores for person tracks (the arm `smart_search_image`). A
track keeps one vector per stored crop; they are never averaged into one, so a brief good moment is not lost. One model and version is
measured: the one that made the newest vector of the truth tracks (after the 3 a day limit). After smart search's model was changed,
a track with vectors of the older model only is not scored, and counts in `withoutVector`, so two models are never compared.

Two tracks are compared crop by crop. Each pair gets two scores:

- **Best**: the highest similarity of any crop of one with any crop of the other.
- **Top 3**: the mean of the three highest, or the highest when there are three crop pairs or fewer. This is the rule a live track's
  crops are scored by.

Pairs known to be two people set the thresholds. They are pairs of tracks named as two different people (a fixed sample of up to 20,000),
and pairs of tracks seen in one picture together on one camera (also up to 20,000), which can only be two people. A pair seen in one
picture whose two tracks are both truth tracks is already a pair of two named people, so it is counted there only. The thresholds are the
lowest **Best** scores that only 1 % and 5 % of those pairs reach (`thresholdAt1`, `thresholdAt5`). Either is empty when there are too
few such pairs to show that share.

## The buckets

Pairs of one person are put in a bucket by how far apart the two tracks are, from the end of the first to the start of the second:

| Bucket | When |
|---|---|
| `SameCameraSameDay` | One camera, under a day apart. |
| `OtherCameraWithinHour` | Two cameras, the second starting at most an hour after the first ends. |
| `OtherCameraSameDay` | Two cameras, more than an hour and under a day apart. |
| `Days1To7` | 1 to 7 whole days apart, either camera. |
| `Days8To30` | 8 to 30 whole days apart, either camera. |

Each bucket shows:

| Field | What it means |
|---|---|
| `best`, `top3` | The spread of the pairs' scores by each rule: `pairs`, how many could be `scored` (both tracks have vectors), and the 10th, 50th, 90th and 99th percentile. |
| `acceptedAt1` | The share of scored pairs whose **Best** score is at or above the 1 % threshold: how often the same person would be matched. Shares use the **Best** rule only, as the thresholds do. |
| `acceptedAt5` | The same at the 5 % threshold. |
| `rightFirst` | The share of the tracks with the same person in the bucket whose closest track there (by **Best**) is that person. A tie counts as wrong. |

A share is empty when it rests on fewer than 20 pairs (or tracks, for `rightFirst`), since a share of a handful says little, and
`acceptedAt1` or `acceptedAt5` is empty when its threshold is. The percentiles of a spread are empty when fewer than 5 of its pairs were
scored: below that they would be single pairs' scores, the figures of one or two people.

`namedApart` and `onePicture` show the spread of the two kinds of pairs known to be two people. In `namedApart`, `pairs` counts every
pair of two named people, while the percentiles come from the sample of up to 20,000 only. In `onePicture`, `pairs` is the sample, and
`onePictureFound` counts every such pair found before it.

## Too few people

With fewer than 3 people in the truth, the answer holds the `truth` counts and `readiness` only: `arms` and `hops` are empty,
`hiddenHops` is 0 and `tooFewPeople` is true. With one or two people, every figure would be theirs.

## Hops

`hops` counts how people walk from one camera to another. For each person, two of their tracks in a row on two cameras make a hop when the
second starts within ten minutes of the first ending. Two that overlap, the second starting before the first ends, make no hop. Each pair
of cameras, in the order walked, shows how many hops were `seen` and the median gap in seconds. Every truth track counts here, without the
3 a day limit.

A pair of cameras is shown only with at least 5 hops, walked by at least 2 people; fewer would show one person's comings and goings.
`hiddenHops` counts the hops of the pairs of cameras not shown.

## Readiness

`readiness` counts, per camera, how many person tracks hold enough walking for a gait model to read. It reads the boxes the detector
stored, never a picture. A track is ready when it has a stretch of at least 25 frames (at the main stream's frame rate) where the person
is:

- **moving**: over the next second the box centre travels at least a quarter of its width, or its height changes by a tenth;
- **whole**: the box is not cut at an edge of the picture;
- **alone**: the box overlaps no other person's box by more than 30 %;
- **large enough**: at least 64 px high in the main stream (`ready64`), or 128 px (`ready128`), the size a gait model reads comfortably.

A stretch ends at a gap of a second or more between two boxes. `stretchMedianSeconds` is the median of each track's longest stretch at
64 px, over the tracks that have one. The counts are empty for a camera whose main stream size or frame rate is not known yet. A window
with 20,000 or more detected objects reads the newest 20,000, and the answer says so (`readinessCapped`). The pairs seen in one picture
together come from the same read.

**Known gap.** Readiness does not know how steeply a camera looks down. A gait model reads a body walking seen from the side; a camera
high above a door sees mostly the tops of heads and shoulders. Such a camera can count many tracks as ready that a gait model would read
poorly.

## What it never does

- It never names anyone. Tracks are grouped by the person a face named only in memory, while it runs. The answer holds numbers and camera
  ids only: no name, no track and no picture.
- It never stores a link between tracks, never makes or raises a suggestion and never changes what [face recognition](faces.md) or
  body re-identification do.
- It queues no work, writes nothing and deletes nothing. It runs only when an admin starts it.
