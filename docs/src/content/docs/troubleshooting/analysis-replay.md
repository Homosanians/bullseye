---
title: Analysis replay
---

When a camera missed a person, or reported something it should not have, an analysis replay shows
why. It runs a span of the recording through the camera's detection again, step by step, and shows
what each step did with each frame: whether motion woke the detector, what the detector saw and how
sure it was, which detections were dropped and why, and which tracks were confirmed and reported.

A replay only looks. It writes no events, sends no notifications and changes no settings. The one
trace it leaves is a line in the [audit log](../logs.md#the-audit-log) saying who replayed which
camera and span.

## Who can use it, and where

A replay needs an administrator who may watch the camera, and object detection switched on. It
starts from the one-camera view in **Playback**, for the camera shown large:

- **From the clip bar.** Select a span on the time scale and choose **Analysis replay**. The button
  is greyed out when the span is longer than **Longest replay** allows, and says so.
- **From a camera event.** Open an event mark on the time scale. In the **Camera event** window,
  choose **Analysis replay** beside **Play from here**. The replay covers the event from its start
  to its end. An event longer than **Longest replay** is replayed from its start for that long, and
  an event still going on is replayed up to now.

The panel opens beside the view, in the place of the camera's settings. If the camera's settings are
open with changes not yet saved, they ask first, and the replay starts only once they have closed.

Bullseye runs one replay at a time. Another user's replay is refused with the name of who is replaying.
Your own replay never blocks you: starting again, after a reload or from another tab or browser, takes
your running replay over, and closing the panel frees Bullseye at once, even while the replay is still
starting.
Closing the panel, pressing Escape, moving to another camera or going live cancels the replay.

A replay runs below live analysis: live cameras go first, so on a busy server a replay takes longer
than the span itself. When live cameras keep the detector busy all the time, a replay still gets a
small share of it, **Most it may slow live analysis** (`analysis.replay_live_impact_percent`, 10 % by
default), so it always moves forward. That share is never taken from a camera with a track in an
alert zone. Until the first footage is analysed, **Replay again** stays busy, and its tooltip says
what the replay waits for: live cameras keeping the detector busy, or its own model still loading.
If the analysis service goes silent for 15 seconds before any footage, the replay ends with **The
analysis service did not start**.

## The panel

From the top, the panel shows:

- **What happened**: a few sentences that sum the span up. For example, how many frames went to the
  detector, the scores a label was seen at against **Least score**, how many detections were dropped
  and for what reason, and how many tracks were confirmed and reported.
- **Along the span**: the strip (see below).
- **Over the picture**: switches for the overlay's layers.
- **Stream used**: which recording the replay read, and the **Main stream at full size** switch.
- **Settings used**: the camera's detection values the replay ran with, and the **Detector model**
  it ran on.
- **Try other values**: replay again with different values, or on another detector model.
- **Notes**: anything that makes this replay differ from what live analysis saw, such as a stream
  live did not use.
- **Known differences from live analysis**: the list at the end of this page.

**Replay again** runs the span once more, with the stream and the values now chosen.

## Reading the strip

The strip runs along the span. Pressing anywhere on it moves the player to that moment. Its lanes,
from the top:

| Lane | What it shows |
| --- | --- |
| **Motion** | How much of the picture changed, against the wake line (dashed). Over the line, motion wakes the detector. |
| **Woken** | When the detector was awake, and what woke it: **Always**, **Motion**, **Before motion**, **Camera event**, **Camera moved** or **Reported object**. |
| **Detector** | A tick for each frame that went to the detector. |
| **Best score** | The best score of each frame the detector looked at, against **Least score** (dashed). |
| **Tracks** | Each track from its first frame to its last: a tick where it was confirmed, a dot where it was reported. |

Stretches with no footage are marked across every lane.

## Reading the overlay

The overlay draws over the picture, for the frame the player shows. Each layer has its own switch
under **Over the picture**:

| Layer | What it draws |
| --- | --- |
| **Motion** | A light shading over the parts of the picture that changed. |
| **Detector** | Each box the detector kept, in a solid line, with its label and score. |
| **Dropped** | Each box that was dropped, dashed and muted, with its label and score. Point at it or tap it for the reason. |
| **Weak detections** | Detections under **Least score** that were followed as weak tracks, dotted, with their label and score. Point at one or tap it for what happened to it. Off until you switch it on. |
| **Tracks** | Track numbers, with their confirmed and reported marks. |
| **Zones** | The camera's zones, as outlines with their names. |

## The reasons, in plain words

Every frame and every detection carries a reason. They follow the steps of the analysis, in order.

### Decoding

- **Decoded**: the frame was decoded.
- **Not decoded: live decodes nothing while nothing is awake**: live analysis saves work by not
  decoding frames while the detector sleeps, so the replay does the same.

### Motion

- **Motion over the wake line**: enough of the picture changed to wake the detector.
- **Motion under the wake line**: something changed, but too little. If a person was missed here,
  raise **Motion sensitivity**.
- **A sudden change of light**: a floodlight, or the camera switching between day and night. The
  change is let pass for a moment so it does not count as motion.

### Waking the detector

- **Sent to the detector**: the frame was looked at. The reason says what woke the detector: the
  camera always analyses, motion woke it, a camera event woke it, the camera moved, a reported
  object is checked once a second, or the frame is from just before motion woke it.
- **Not sent: too soon after the last frame for the rate**: the detector was awake, but it looks at
  no more frames a second than **Frame rate limit**.
- **Not sent: nothing woke the detector**: the detector was asleep. If a person walked through here,
  check **Woken by** and **Motion sensitivity** on the camera.

### Checks after the detector

- **A label this camera does not look for**: the detector saw it, but the label is not ticked in
  **Look for**. Person and animal are the exception: the detector mixes them up, so while either is
  ticked both go on to the tracker, and the track's own label decides what is reported (see
  [Detection](../detection.md)).
- **Smaller than Smallest object**: the box was shorter than **Smallest object**.
- **Over a parked object it remembers**: the box lies over an object that stood still long enough
  to be remembered as parked, so it is not reported again.

### Tracking

- **Matched a track**: the detection continued a track.
- **Started a new track**: the detection began a new track.
- **Under the new-track score (Least score + 0.1)**: a new track starts only from a detection a
  little surer than **Least score**.
- **Under Least score, so it can only extend a track**: a less sure detection may continue a track
  that already exists, but never starts one. A new person or animal track also takes it, and it
  counts toward confirming that track. The reason says whether there was a track to extend.
- **Under 0.1: the tracker does not use it**: too unsure to use at all.
- **The same object as a track, seen less surely**: a weak detection of an object a normal track
  already follows, so it was folded into that track.

### Tracks

A track is **Confirmed** once it has been seen on a few frames, and **Reported** when it becomes an
event. **Held back** means it was confirmed but not reported yet, for one of these reasons:

- **It did not move far enough**: objects that stand still are not reported.
- **In an exclude zone**: the object stayed in a zone that excludes it.
- **Seen with the camera away from home: zones do not apply**: on a PTZ camera that has moved.
- **Its label is one this camera does not look for**: a person or animal track whose label so far
  is the one not ticked in **Look for**. It is reported as soon as a surer picture gives it the
  ticked label.

A track **Ended** when it was no longer seen, **Ended by a camera move** on a PTZ camera, or
**Ended and remembered as parked** when it stood still. **A surer picture changed its label: it goes
on as a new track** ends a reported track whose label changed; the same object goes on as a new
track, with a new event of the new label from that moment.

### Zones and footage

- **Entered the zone** and **Left the zone**: a track crossed a zone's edge.
- **No footage**: nothing was recorded for this stretch.

## Try other values

**Try other values** replays the span with values you type, to see whether they would have caught
what was missed. It offers the camera's **Motion sensitivity**, **Frame rate limit**,
**Least score**, **Smallest object**, **Look for** and **Keep weaker detections**. A field you leave
alone keeps the camera's value. A value outside its range is marked under the field.

Nothing is saved: the camera's settings stay as they are, and a note says that other values were
tried. **Use the camera's values** puts every field back. To keep a value that helped, change it in
the camera's settings.

### Another detector model

**Detector model** lists the detectors installed in the model library. The live model comes first,
marked "(live)", and is chosen by default. Choose another one and press **Replay again** to see what
that model would have found in the same span.

**The live model is not changed.** Live detection keeps running its own model the whole time: its
objects are not ended, `detection.model` is not written, and other cameras are not affected. A note
says another model was tried, the first sentence of **What happened** names the model the replay ran
on, and **Settings used** shows both models. To switch live detection to a model, use the model
library (the **Models** tab of **Settings › Intelligence**).

How it works: Bullseye loads the chosen model for this replay alone, beside the live one, and lets it
go as soon as the replay ends, stops or fails. Its frames still wait behind every live camera's, as
all replay frames do. Choosing the live model loads nothing extra.

**What it costs.** While the replay runs, two models are in memory instead of one. The extra memory
is what the chosen model takes when it is live: its weights, plus the inference runtime's working
memory on top. The weights are the model's file, as the model library lists it: yolo26n about 10 MB,
yolo11n about 11 MB, dfine-n about 15 MB, yolo26s about 38 MB. The runtime's working memory on top
has not been measured yet. Loading the model also takes a moment before the first frame. The replay
decodes at the chosen model's own input size, as live detection would for that model. On a server with 4 GB of memory that also records, prefer small models for a
replay, and replay while the server is quiet. If the model cannot be loaded (not enough memory, or
no device can run it), the replay stops with "The chosen detector model could not be loaded" and
live detection is not affected.

Through the API, `POST devices/{id}/replay` takes an optional `model`, the name of an installed
detector as the model library lists it. A name that is not installed, or a model that is not a
detector, is refused with a 422 that says so on the `model` field. The 201 answer carries `model`
(the model the replay runs on), `liveModel` (the model live detection runs, unchanged) and the note
`model_tried` when they differ.

## Which stream is read

A replay reads the stream live analysis looks at, the sub stream, when it was recorded for the span.
When it was not, the replay reads the main stream and scales it down to the sub stream's size, so
the detector gets the same size of picture as live did. A note then says so.

**Main stream at full size** asks a different question: would a bigger picture have helped? The
detector shrinks every frame to its own fixed size, so a sharper frame alone is no bigger to it.
With this switch on, the replay gives the detector the whole main stream frame and also four
overlapping quarters of it, each as its own picture, so small and distant objects come out larger.
It then joins the boxes into one set:

- a box cut by a quarter's edge is dropped when most of it (80 %) lies inside a box of the same label
  seen on the whole frame;
- the cut halves of an object larger than a quarter are joined into one box.

Live analysis never works this way, and the panel says so. If a person is found only with this
switch on, the person was too small in the sub stream for the detector. A camera closer to the spot,
or a sub stream at a higher resolution, helps more than any setting.

If the main stream was not recorded for the span, this choice is refused.

### When boxes lead or trail the picture

The sub and main streams of a camera do not start at quite the same moment. Bullseye measures the
difference for each camera, and the replay uses it to put its boxes on the stream the player shows.
Until the difference has been measured, the note **Streams not yet aligned** says the boxes may lead
or trail the picture by up to a second. It is measured on a recent track that moved, once a module
that reads recordings is on for the camera (see [The stream offset](../background-analysis.md#the-stream-offset)).

## Known differences from live analysis

A replay is close to what live analysis did, but not the same:

- Live may drop frames under load and the replay does not. Which frames live dropped is not kept.
- The replay uses the settings in force now, or the values tried, not those of the time.
- The detector model may have changed since.
- The tracker warms up from a few seconds before the span (**Warm-up before the span**), not from
  live's state at the time.
- The memory of parked objects starts empty; live remembers them for up to 24 hours.
- Live applies detections a frame or more late; the replay applies them at once.
- Wakes from Stays rules are not stored, so they are not replayed.
- PTZ positions are not stored: a PTZ camera replays as if it were at home.
- The detector's own filtering is not shown.
- A wake by a camera event starts at the event's stored start; live's started when the event
  arrived.
- A camera event's stored end may be the camera's own, earlier than when live heard it.

## When a replay does not start, or stops

| Message | What to do |
| --- | --- |
| A replay takes at most N seconds | Select a shorter span, or raise **Longest replay**. |
| *Name* is replaying now | Wait for that replay to end. |
| There is no recording of this span | Pick a span the time scale shows as recorded. |
| The main stream was not recorded for this span | Switch **Main stream at full size** off. |
| Only an administrator who may watch this camera can replay it | Ask an administrator. |
| The analysis service did not start, or stopped answering | Check the [logs](../logs.md), then try again. |
| Recordings are busy being read; try again in a minute | Wait a minute and replay again. |
| The footage of this span is gone, or its start is no longer recorded | Retention removed it. Pick a later span. |
| The footage could not be decoded | The recording is damaged at this point. Try a span next to it. |
| The chosen detector model could not be loaded | Try a smaller model, or replay when the server is less busy. The live model is not affected. |
| The connection to Bullseye was lost | Reload the page and replay again. |

## Settings

The replay's own settings are under **Settings › Intelligence**, on the **Detection** tab, in the **Analysis replay** card,
for an administrator. They apply to all of Bullseye. See
[Analysis replay settings](../configuration/index.md#analysis-replay-settings).
