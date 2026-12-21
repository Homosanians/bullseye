---
title: How detection works
---

Object detection looks for people, vehicles and animals in a camera's sub stream. What it finds
becomes tracks: one object followed from picture to picture. A track that matters becomes an object
and an event on **Events**, and feeds filters, notifications, rules, autotrack and the modules that
read recorded footage. This page explains each step and the settings that drive it.

Detection is set for all cameras on **Settings › Intelligence**, on the **Detection** tab, in the
**Detection** card, and per camera in the camera's **Detection** group. It is off until you switch
it on (`detection.enabled`).

**Settings › Intelligence** has tabs: **Detection**, **Background analysis** (for administrators, while a
module other than detection is on), **Models**, then one tab per module. The tab is in the
address (`#/settings/intelligence/models`); an address with no tab opens the first. A change not yet
saved on one tab is kept when you open another, and **Save** saves the changes of every tab. On a
phone the tab bar scrolls sideways on its own.

## The picture's shape

Some cameras squeeze a wide picture into a narrower sub stream: a 16:9 picture sent as 704 × 576 or
640 × 480, without saying so in the stream. Taken as it comes, everyone in it looks about a third
thinner than they are, and the detector often misses them.

So when the main stream's picture is clearly wider than the sub stream's (1.15 to 2 times as wide
for its height), Bullseye analyses the sub stream stretched back to the main stream's shape. When
the two have the same shape, or the sub stream is the wider one (a crop of the scene, or bars), or
one of them is turned on its side, the sub stream is analysed as it is.

After a start, the sub stream's own shape is used until the main stream has shown its first
picture; the right shape takes over at the sub stream's next keyframe, within a few seconds.
[Analysis replay](troubleshooting/analysis-replay.md) and looking again at skipped frames use the
same shape. Only the analysis is affected: recordings and live view stay as the camera sends them.

## 1. Waking the detector

The detector does not look at every picture all the time. **Woken by** (`detection.wake`) says what
wakes it:

- **Motion** (the default): Bullseye finds motion in the sub stream itself.
- **Camera events**: the camera's own motion and object events.
- **Sound**: the camera's audio alarm.
- **Always**: it runs all the time, at the full cost.

While it is awake, the detector looks at no more frames a second than **Frame rate limit** (`detection.rate_fps`,
5 by default, 1 to 10). Each picture costs one run of the detector, so a lower number lets the server
analyse more cameras. While a PTZ camera moves, or while it follows someone, the detector is awake
too.

Once something has been reported, the detector keeps looking once a second while that track lives,
even after motion has stopped, so a person who stands still is not lost.

**Look back on motion** (`detection.motion_lookback_seconds`, 1 second by default, 0 to 3). When
Bullseye's own motion detection wakes the detector, it also looks at the pictures of this many seconds before the
wake, oldest first. A fast car can be halfway across the picture before motion builds up; looking
back lets it be seen often enough to count. Each camera keeps those pictures in memory, never more
than 16 MB.

How sensitive motion is: **Motion sensitivity** (`detection.motion_sensitivity`, 50 by default, 1 to
100) decides what wakes the detector. A **motion mask** drawn on the camera's
[Zones](zones.md) tab is ignored by motion.

## 2. What the detector reports

Each box the detector finds has a type (person, vehicle, animal) and a score: how sure it is. Then
three checks drop boxes that should not count:

- **Look for** (`detection.labels`, all three by default): a type that is not ticked is dropped. With
  none ticked, nothing is reported and only motion is recorded. Person and animal are the exception:
  while either is ticked, both go on to the tracker, and the track's own label decides what is
  reported (see [Person or animal](#person-or-animal-one-track-whatever-the-label)).
- **Smallest object** (`detection.min_box_height`, 3 % by default, 0 to 30 %): a box shorter than this
  share of the picture's height is dropped. Insects at the infrared lights at night are the usual
  reason to raise it.
- **Parked objects:** a box that lies over an object remembered as standing still is dropped, so a
  parked car found again is not a new object (see [Stationary objects](#stationary-objects)).

## 3. Tracks: confirmed and reported

The tracker joins the boxes into tracks. **Least score** (`detection.min_score`, 0.5 by default, 0.3
to 0.85) is the camera's line between sure and unsure:

- **A new track starts** only from a box a little surer than the least score: the least score plus
  0.1.
- **A box at or above the least score** continues a track.
- **A box under the least score** (down to 0.1) can only continue a track; it never starts one.
  Below 0.1 a box is not used at all. It continues a confirmed track of any label, and a new person
  or animal track too.
- **A track is confirmed** after three pictures in a row each have a box for it. For a vehicle each
  of the three must be at or above the least score. For a person or an animal, once a track has
  started from a sure box, an unsure box counts too: at night a walking person often scores under
  the least score on most pictures, and three sure pictures in a row never come. A new track that
  misses a picture before it is confirmed is dropped.
- **A confirmed track ends** when nothing has matched it for 3 seconds.

**Confirmed is not yet reported.** A confirmed track is reported (it becomes an object and an event)
only once it has **moved**: the bottom centre of its box has moved at least 2 % of the picture from
where it was first seen. And it is not reported while it is inside an object mask that hides its
type. This keeps parked cars and a coat on a chair out of your events.

A reported track sends its changes at once when it enters or leaves a zone, otherwise at most every
2 seconds, and its whole path when it ends.

### Person or animal: one track whatever the label

The detector mixes up people and animals, most of all at night: one person walking past can be
"animal" on one picture and "person" on the next. So a person or animal track takes the boxes of
both labels; a vehicle track takes only vehicle boxes. Of two boxes equally close, a track takes the
one of its own label, so a person walking a dog stays two tracks.

**A track's label is the label of its surest box so far**, with one exception: a single person box
sure enough to start a track (the least score plus 0.1) makes it a person for good. The detector can
be as sure of "animal" as of the person it really is, and missing a person costs more than one
wrong person event. The label changes only when a surer box comes, so it never flips back and forth,
and one sure picture outweighs many unsure ones: a night walk seen as "animal" at 0.2 to 0.5 for
seconds and as "person" at 0.78 once is a person. A dog read once as a person under that score stays
an animal.

**Look for applies to the track's label**, not to each box. On a camera that looks for people but not
animals, a track labelled "animal" so far is held back, not reported. If a surer box later makes it
a person, it is reported then.

**An event keeps the label it was opened with.** When a reported track's label changes, and the new
label is looked for and its box is at or above the least score, the track ends there and the same
object goes on as a new track of the new label. Its event starts at that moment, not where the
object was first seen. A person first read as an animal, on a camera that looks for both, so makes
an animal event and then a person event.

### The two-hit shadow rule

Three pictures in a row is strict: a person who is hard to see, at night say, can score high enough
once or twice and then miss a picture, and the new track is dropped before it is confirmed. To
measure what a looser rule would do, the tracker also runs a **shadow rule** beside its own. It
never changes what the tracker does; it only counts.

The shadow rule would confirm a new track at its **second** picture, when that second box scores at
least the least score plus 0.1 (the score a new track starts from). Each camera keeps two counts:

- **Sooner** (early): tracks the shadow rule would have confirmed that the tracker confirmed later
  anyway. These show how much sooner objects could be seen; the average time saved is kept too.
- **Added** (rescued): tracks the shadow rule would have confirmed that the tracker dropped before
  confirming. Each is an object that would have been reported in addition, real or false. If these
  are mostly people you missed, a looser rule would help; if they are mostly shadows and leaves, it
  would only add false events.

The counts are totals since the camera's analysis last started (they start again from zero when
Bullseye restarts the AI service or the camera's analysis), and also a rate in tracks a minute.

Where to see them:

- **System**, **AI load**: open the **Detection** row. The **Cameras** table has the columns
  **Sooner** and **Added** under "Confirmed at 2 hits, counted only": tracks a minute, and under it
  the total since start.
- The API: `GET system/ai-load` gives each camera's `shadowEarlyPerMinute`, `shadowEarlyMs`,
  `shadowRescuedPerMinute`, `shadowEarlyTotal` and `shadowRescuedTotal`. `GET system/metrics` gives
  each camera's `shadowEarlyTotal`, `shadowRescuedTotal`, `shadowEarlyPerMinute` and
  `shadowRescuedPerMinute`, and the series `cam.<id>.shadow_early` and `cam.<id>.shadow_rescued`
  (tracks a minute) over the range. The detector's series `shadow_early`, `shadow_early_ms` and
  `shadow_rescued` of the AI load add up all cameras.

## Stationary objects

A confirmed track that ends without ever moving is remembered as a stationary object: its box is
kept. A later box that lies almost exactly on it is dropped before the tracker,
unless it matches a track that is already alive. Up to 64 such boxes are kept per camera; one not
seen for 24 hours is forgotten. A PTZ move clears them all, since every box jumps when the camera
turns.

A person who walks in and then stands still is not affected: they moved, so they were reported, and
the once-a-second look keeps their track alive.

## Zones, masks and lines

Inside means the bottom centre of an object's box. A track enters a zone after three pictures in a
row inside it, and leaves after three outside, so a box that flickers on the edge does not enter
and leave over and over.

- A **zone** marks the tracks inside it; filters, search and notifications pick it.
- An **object mask** holds back the types it hides while a track is inside it. A track whose first
  box is inside one is held back from the start.
- A **motion mask** is ignored by motion only; detection still sees there.

While a PTZ camera is away from home, zones and masks are not checked (see
[While a camera is turned](zones.md#while-a-camera-is-turned)).

Bullseye does not detect line crossings itself today. The line crossings a filter can pick come
from the camera's own analytics (see [Camera events](camera-events.md)), by the line's name and the
way it was crossed. While a PTZ camera is away, a filter about a line crossing makes nothing.

## Weak detections

**Keep weaker detections** (`detection.keep_weak`, off by default, global only) also keeps
detections under a camera's least score, down to **Keep down to** (`detection.weak_floor`, 0.2 by
default, 0.1 to 0.3), marked weak.

- They are followed by a second tracker of their own, fed only the boxes the camera's tracker did
  not take. The camera's own tracks are exactly the same with this on or off.
- A weak track over a normal track of the same type (person and animal count as one) is the same
  object seen less surely: it is folded into that track, not kept apart.
- A weak track keeps one small picture, never a full best picture. It is never remembered as a
  stationary object and never keeps the detector awake.
- Every screen still shows only detections at or above the least score. Only a filter whose label
  condition asks for a confidence below the least score finds weak ones.
- They are kept for **Keep weak detections for** (`detection.weak_days`, 7 days by default), from 1
  day up to as long as the event log keeps events, and never count toward the event log's limit.

## Tracks ended by a PTZ move

When a PTZ camera's move ends, and the move was not autotrack's own, every box has jumped, so every
live track ends. (Autotrack's own turns are allowed for: the boxes are shifted by the turn, and the
tracks go on.)

A track that ends this way before it moved would normally leave nothing. Two kinds are kept anyway,
reported as they end, whole:

- **a confirmed person**, unless they had stood in place for 10 seconds or more, or on a spot
  remembered as stationary (someone seated in view is not kept);
- **any track autotrack followed**, at any time.

Such a track is "kept late". It is an object and an event like any other: kept, found by search,
and its footage kept by a keep rule. But its path was never read live, so it notifies no one, takes
no critical urgency and starts no autotrack. A parked car is never kept this way, and neither is a
track an object mask held back at home, nor a weak one.

## Skipped frames, and looking again

When the server is too busy, the detector can miss pictures it should have looked at. **Look again at
skipped moments** (`detection.recheck_skipped`, off by default) has Bullseye look at those moments
again later, from the recording, when nothing else needs the compute. It slows down whenever live
pictures would be skipped for it.

- What it finds is marked **Found later**, with the note "Found later, when Bullseye looked at the
  recording again". It never notifies, fires a rule or keeps footage.
- It costs about 14 seconds of detector time per skipped minute on a fast PC, more on a small server.
- Footage deleted before it was looked at is not looked at.
- A look slowed down for the live pictures stops at its time limit and goes on later from where it
  got to. Only a look that hangs, such as a read or a decoder that never comes back, fails on time.
- If the detector model is switched while a moment is being looked at, even between two parts of
  one look, what that look found is thrown away and the moment waits in the queue to be looked at
  again in full on the new model. Nothing is lost, and the switch never counts against it.
- Its progress is on **System**, in **Look again at skipped moments**: what waits, what was looked
  at, what was found later, and what was dropped.

How it shares the server with other work is on [Background analysis](background-analysis.md).

## Why Analysis replay can see more than live

[Analysis replay](troubleshooting/analysis-replay.md) runs a span of recording through the same
steps, with the same rate cap. It can still find what live missed:

- **Live may skip pictures under load; the replay never does.** It waits for each picture's result.
  Which pictures live skipped is not kept.
- **Live applies a picture's result a picture or more late; the replay applies it at once.**
- **The memory of stationary objects starts empty** in a replay; live remembers them for up to 24
  hours.
- **The replay uses today's settings,** or the values you try, and today's detector model.
- **A PTZ camera replays as if at home:** its positions are not stored.

**Main stream at full size** in the replay also lets the detector see the main stream in quarters,
which live never does. See [Known differences from live analysis](troubleshooting/analysis-replay.md#known-differences-from-live-analysis).

## The detector model

The detector model (`detection.model`, `yolo26n` by default, global only) is the model that
finds the objects. It is chosen on the **Models** tab of **Settings › Intelligence**. A change ends the tracks being followed and loads the new model; objects already stored
keep the model that found them. See [Model library](models.md).

## Its settings

| Setting | Key | Default | Range |
| --- | --- | --- | --- |
| Object detection | `detection.enabled` | Off | on or off, globally and per camera |
| Woken by | `detection.wake` | Motion | Always, or any of Motion, Camera events and Sound |
| Motion sensitivity | `detection.motion_sensitivity` | 50 | 1 to 100 |
| Look back on motion | `detection.motion_lookback_seconds` | 1 second | 0 (off) to 3 seconds |
| Frame rate limit | `detection.rate_fps` | 5 | 1 to 10 |
| Look for | `detection.labels` | person, vehicle, animal | any of them |
| Least score | `detection.min_score` | 0.5 | 0.3 to 0.85 |
| Smallest object | `detection.min_box_height` | 3 % | 0 to 30 % |
| Look again at skipped moments | `detection.recheck_skipped` | Off | on or off |
| Keep weaker detections | `detection.keep_weak` | Off | on or off, globally only |
| Keep down to | `detection.weak_floor` | 0.2 | 0.1 to 0.3, globally only |
| Keep weak detections for | `detection.weak_days` | 7 days | 1 day to the event log's days, globally only |
| Detector model | `detection.model` | `yolo26n` | a model in the library, globally only |
