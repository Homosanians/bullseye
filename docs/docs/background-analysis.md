---
title: Background analysis
---

# Background analysis

Live detection runs on the sub stream as it arrives. Everything else that analyses footage runs in
the background, from the recording, after the fact: reading licence plates, describing people,
vehicles and scenes for smart search, looking again at moments the detector skipped, and
re-analysing older footage. This work is called tier-2 analysis. This page explains what it is, in
what order it runs, and what limits it. The settings and screens are also described in
[Modules and analysis](modules.md).

## The kinds of work

| Kind | What it does | Made by |
| --- | --- | --- |
| **Plate reads** | Reads the licence plate of a vehicle track from the main stream, up to 3 moments per track | [Licence plates](plates.md) |
| **Descriptions of objects** | Describes a person or vehicle track so smart search can find it | [Smart search](smart-search.md) |
| **Scene descriptions** | Describes the camera's whole picture (see [How scenes are made](smart-search.md#how-scenes-are-made)) | Smart search |
| **Stream offset** | Measures how far a camera's sub and main streams are apart, about once a day per camera | Bullseye |
| **Re-analyse footage** | Runs a module's current model over a chosen span again (a re-index) | an administrator, or a model switch |
| **Catch-up** | Describes older footage that has no description of the model in use, newest hour first | Smart search |
| **Look again at skipped moments** | Looks at moments the live detector had no time for | [Detection](detection.md#skipped-frames-and-looking-again) |

A plate read or an object description is queued once when its track is confirmed, and once more
when the track ends if no read so far reached the module's confidence. Face recognition does no
background work yet.

Results of a re-analysis or of the catch-up replace older results and tell no one: no notification,
no rule, no autotrack.

## The order of work

Work is taken by kind, in this order:

1. **Alert work**: a read that can raise an alert, because its track is already part of an alert or
   a filter that acts could fire on its result (such as a plate list's filter).
2. **Other reads of new footage**: plate reads, object and scene descriptions.
3. **Stream offset.**
4. **Re-analyse footage.**
5. **Catch-up**, whenever nothing above wants the compute.
6. **Look again at skipped moments**, only when nothing else waits or runs. Work the budget holds
   does not count as waiting: it wants budget, not compute, and the second look is paid apart. A
   job a module already answered does not count as running, even while its work winds down.
   While moments wait and none is looked at, the log says why once a minute.

Within one kind, the module that used least of the last hour goes first, then the oldest job.
Background work on a camera never keeps that camera's new-footage work waiting.

## The budget

Background work is limited by time, counted as each job's whole time, decoding of the footage
included, over the last hour, rolling.

- **The hourly budget** (`analysis.tier2_hourly_seconds`, 600 seconds by default, 0 to 3600) is the
  most background work Bullseye does in any hour, all modules together.
- **A camera's own budget.** The same setting can be set on a camera. It is then a separate limit
  for that camera's work: the work stops at it even when Bullseye has room. A camera without its own
  value is limited by the global value, as its own separate limit.
- **The night** (`analysis.overnight_from`, 01:00, to `analysis.overnight_to`, 06:00, in the server's
  time zone). When the hour is full, held work may run in the night window, up to the night budget
  (`analysis.overnight_seconds`, 3600 seconds by default, 0 to 86400), on top of the hourly one. With
  both times the same there is no night.
- **Alert work is never held.** It runs at once, and is still counted, so the meter can show
  **Over the budget**.
- **The catch-up fills at most 80 %** of each budget, hourly and night, so new work always has room.
- **Looking again at skipped moments is paid apart.** Its time is not counted against the other
  work. It may use up to half of each hourly budget, only from what the other work left in the hour,
  and never the night budget.

Work that does not fit waits, marked held, with no expiry. A job is dropped and counted when its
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
  5 seconds), it runs one at a time, and Bullseye waits longer before it sends the next.
- **One per module and camera.** Two jobs of one module for the same camera never run at once, and
  when several can run, the last place is kept for new-footage work.
- **Looking again at skipped moments** runs one job at a time, and also slows itself down picture by
  picture whenever live pictures would wait for it.

## Where you see it

- **Settings › Intelligence**, the **Analysis budget** tab, its **Analysis budget** card: this
  hour and tonight against the budgets, how many jobs wait for the budget, and when work resumes.
- **Backlog**, under it: what waits per camera and module (**Waiting**, **Held**, **Oldest**,
  **Skipped**, **This hour**). Looking again at skipped moments is not in it.
- **Re-analyse footage**, also on the **Analysis budget** tab: runs and their progress. See
  [Re-analyse footage](modules.md#re-analyse-footage).
- **System**, **Look again at skipped moments**: what waits, what was looked at and found later,
  and what was dropped.

## A redesign is planned

Today the budget is counted in seconds of work an hour. A redesign that shares the server's CPU between
live detection and background work by share instead is planned. Until it ships, the settings on
this page are the ones that apply.

## Its settings

| Setting | Key | Default | Range |
| --- | --- | --- | --- |
| Hourly budget | `analysis.tier2_hourly_seconds` | 600 seconds | 0 to 3600 seconds, globally and per camera |
| Night starts | `analysis.overnight_from` | 01:00 | a time of day, globally only |
| Night ends | `analysis.overnight_to` | 06:00 | a time of day, globally only |
| Night budget | `analysis.overnight_seconds` | 3600 seconds | 0 to 86400 seconds, globally only |
| Look again at skipped moments | `detection.recheck_skipped` | Off | on or off, globally and per camera |
