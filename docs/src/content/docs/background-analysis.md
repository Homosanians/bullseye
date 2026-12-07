---
title: Background analysis
---

Live detection runs on the sub stream as it arrives. Everything else that analyses footage runs in
the background, from the recording, after the fact: reading licence plates, describing people,
vehicles and scenes for smart search, looking again at moments the detector skipped, and
re-analysing older footage. This work is called tier-2 analysis. This page explains what it is, in
what order it runs, and how it gives way to live detection. The settings and screens are also described in
[Modules and analysis](modules.md).

## The kinds of work

| Kind | What it does | Made by |
| --- | --- | --- |
| **Plate reads** | Reads the licence plate of a vehicle track from the main stream, up to 3 moments per track | [Licence plates](plates.md) |
| **Descriptions of objects** | Describes a person or vehicle track so smart search can find it | [Smart search](smart-search.md) |
| **Scene descriptions** | Describes the camera's whole picture (see [How scenes are made](smart-search.md#how-scenes-are-made)) | Smart search |
| **Stream offset** | Measures how far a camera's sub and main streams are apart, about once a day per camera (see [The stream offset](#the-stream-offset)) | Bullseye |
| **Re-analyse footage** | Runs a module's current model over a chosen span again (a re-index) | an administrator, or a model switch |
| **Catch-up** | Describes older footage that has no description of the model in use, newest hour first | Smart search |
| **Look again at skipped moments** | Looks at moments the live detector had no time for | [Detection](detection.md#skipped-frames-and-looking-again) |

A plate read or an object description is queued once when its track is confirmed, and once more
when the track ends if no read so far reached the module's confidence. Face recognition does no
background work yet.

Results of a re-analysis or of the catch-up replace older results and tell no one: no notification,
no rule, no autotrack.

### The stream offset

Detection runs on the sub stream, while plates and descriptions are read from the main stream. The
two come from separate encoders, so the same moment can sit a few hundred milliseconds apart in
them. Bullseye measures this offset for each camera that has a module on that reads recordings,
such as licence plates or smart search:

- **When.** Soon after a module is switched on for the camera, then once a day. It needs a recent
  track of the camera that moved (a parked car changes nothing to measure on), whose recording is
  written: a camera with none waits until one comes, and is looked at again every minute.
- **On what.** That track's recording, from a second before it starts to a second after it ends,
  at most 20 seconds: the sub stream, and the main stream 3 seconds wider either way. Bullseye
  finds the shift at which the change in the two pictures agrees best.
- **When it finds nothing.** A measurement that finds no clear shift, or that could not read the
  recording, leaves the offset as it was. The next try waits 1 hour, then 2, 4 and so on up to a
  day. After a restart a camera is tried again at once.
- **Until it is measured.** Plate and description reads on that camera look half a second further
  either side of each moment, to be sure to catch it, and an
  [analysis replay](troubleshooting/analysis-replay.md#when-boxes-lead-or-trail-the-picture) on it
  says **Streams not yet aligned**.
- **When it moves.** A measurement that differs from the one before by more than 200 ms (or twice
  the precision of a camera with a slow sub stream) is written to the log as a warning: the camera's
  encoder may wander, or it was reconfigured.

## The order of work

Work is taken by kind, in this order:

1. **Alert work**: a read that can raise an alert, because its track is already part of an alert or
   a filter that acts could fire on its result (such as a plate list's filter).
2. **Other reads of new footage**: plate reads, object and scene descriptions.
3. **Stream offset.**
4. **Catch-up**: recent footage you notice is missing a description.
5. **Look again at skipped moments**, one at a time.
6. **Re-analyse footage**, so a long re-analysis never holds the catch-up or the second look back.

The order only says which job is sent next. It never stops a later kind: that kind runs beside the
earlier ones while there is room, slowed by the background pace below. While skipped moments wait and
none is looked at, the log says why once a minute: waiting behind the core's own work (the stream
offset), or slowed by live load.

Within one kind, the module that used least of the last hour goes first, then the oldest job.
Background work on a camera never keeps that camera's new-footage work waiting.

## Priorities and the background pace

Background work has no quota: no seconds an hour, no night window, no limit per camera. It runs as
fast as the server allows while the live cameras leave room, so the detector never sits idle while
work waits.

- **Live work comes first.** Alert work and the other reads of new footage are live work: they are
  sent first and are not held to the background pace. The kinds after them run beside them.
- **One pace for all background work.** Every kind after the reads of new footage shares one pace
  on the analysis worker. It is not a budget: it only says how hard background work may push right
  now.
- **It slows within a second, for harm it caused.** When a live picture waits behind background work,
  is skipped while background work took up half its wait or more, or a live read takes longer than
  5 seconds (its model's first load not counted), the pace slows down within one second, and stops
  background work altogether if it has to. Pictures the server skips with no background work in the
  way do not slow it. Nothing is counted against an hour, so there is no hour boundary to wait for.
- **It speeds up again** as soon as the live load falls, step by step, until background work runs
  as fast as the server takes it. A pace that has heard no harm is open from the start, so with no
  live load background jobs start one after another with no wait. After a pause between jobs a pace
  that was healthy carries on where it was; one that had stopped tries again from its slowest.
- **A job is paced for as long as it runs.** What a catch-up or re-analysis job does to the live
  cameras while it runs, and a live read it slows, hold back the next background start.
- **The pace is a start gate for a module's work.** A catch-up or re-analysis job starts when the pace
  gives it a turn, waiting up to 15 seconds for one while holding nothing. Once started it runs to
  its end, as before, giving way only to a live read of the same module that needs its place. A job
  that got no turn is asked again a few seconds later; that costs it none of its tries.
- **Looking again at skipped moments keeps to the pace frame by frame.** It waits for its first turn
  before it opens anything. When the pace pauses it stops, keeping what it saw, and goes on later from
  where it got to with a two-second overlap. A look that gives way with nothing done while its pace
  was open waits a minute; every third such time counts as one of its three tries, so after nine it is
  given up. A look held back because the pace stopped never counts: a busy evening never fails a
  moment for good.

Work that waits has no expiry. A job is dropped and counted when its
footage was deleted before it could run, or after it failed three times. A skipped moment whose
second look failed three times is not lost: it is kept and counted as failed, but not queued
again, so a moment that cannot be decoded does not use the detector for ever. A second look that
runs out its time nine times while slowed for the live pictures, with nothing done in between, is
given up the same way. When a camera
already keeps its 1000 moments, these failed ones are let go first.

## Which recordings it may read

Every read of a recording carries a grant that Bullseye signs. The recorder checks the grant's
cameras, streams, span of time and expiry before it serves anything. There are four kinds:

- **Job grants** are for one background job: one camera, the moments that job reads, valid for
  minutes. They are counted, not audited.
- **Range grants** are for re-analysing one chosen camera: that camera over the chosen hours,
  valid for 6 hours and issued again while the run lasts. They are audited.
- **Re-analysis grants for every camera** name the cameras the module is switched on for, and no
  others: that module never reads a camera only another module has on. They are valid for 6 hours
  and audited.
- **Replay grants** are for an [analysis replay](troubleshooting/analysis-replay.md) that a
  signed-in administrator started: one camera over the replayed span, valid for minutes, and
  audited.

For job, range and re-analysis grants the recorder also needs the camera to have some background
work on: a module that reads recordings (licence plates, or smart search with its catch-up), or
looking again at skipped moments with detection. A camera with none of them on stays closed to
them, and switching one on sends the recorder its new configuration at once. A replay grant
needs no such switch, since a replay may be run on any camera, but it reads only its own camera
and span.

If the recorder refuses a job's read anyway, for example in the moments before that
configuration arrives, the job is not failed and uses none of its three tries. It waits and is tried again
every minute until the recorder allows the read, and Bullseye logs this once per camera. A job
that can never run is cancelled instead and counted under its reason: its camera was deleted, or
its module was switched off for that camera.

## How it shares the server with live detection

- **Live detection comes first.** Background work runs at the lowest priority of the machine, below
  the detector.
- **Few at once.** The analysis worker runs background jobs on at most half its CPU cores, and never
  more than 3 at once. While the detector is busy (it skipped a picture for lack of time in the last
  5 seconds), it runs one at a time. Bullseye waits a little before it sends the next read of new
  footage; background work is not held back here, only by its pace.
- **One per module and camera.** Two jobs of one module for the same camera never run at once, and
  when several can run, the last place is kept for new-footage work.
- **Looking again at skipped moments** runs one job at a time, and also slows itself down picture by
  picture whenever live pictures would wait for it.

## Where you see it

- **Settings › Intelligence**, the **Background analysis** tab, its **Backlog** card: what waits
  per camera and module (**Waiting**, **Oldest**, **Skipped**, **This hour**). Looking again at
  skipped moments is not in it.
- **Re-analyse footage**, also on the **Background analysis** tab: runs and their progress. See
  [Re-analyse footage](modules.md#re-analyse-footage).
- **System**, **Look again at skipped moments**: what waits, what was looked at and found later,
  and what was dropped.
- **System**, **AI load**: open a module's row. **On old footage** is how many of its seconds of
  work a minute went to work on old footage (re-analysis, catch-up, a measurement), with a chart of
  its own over the day. It is part of the module's CPU and accelerator load, so the load and the
  day's sparkline still show it. It never counts towards the problem "An AI module works far over
  its usual load": see [AI modules](health.md#ai-modules).

## Its settings

| Setting | Key | Default | Range |
| --- | --- | --- | --- |
| Look again at skipped moments | `detection.recheck_skipped` | Off | on or off, globally and per camera |

The pace has no setting. The hourly budget and the night (`analysis.tier2_hourly_seconds`,
`analysis.overnight_from`, `analysis.overnight_to`, `analysis.overnight_seconds`) were retired on
2026-11-30: a server that stored them still loads and saves, the values are ignored, and they are
dropped at the next save.
