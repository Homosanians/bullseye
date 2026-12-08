---
title: Autotrack
---

Autotrack lets a PTZ camera follow a person or a vehicle by itself. The camera keeps the target in
the picture by turning (and, if you allow it, zooming) as the detector's box for it moves. This page
explains how a follow starts, how the camera moves, how a follow ends and where the camera goes
afterwards. For PTZ in general, home and away, and the PTZ on/off switch, see
[PTZ cameras](ptz.md).

## What it needs

- **PTZ controls on** for the camera (see [Switching PTZ off](ptz.md#ptz-controls-switching-ptz-off)).
- **Object detection on** for the camera: autotrack follows the detector's tracks (see
  [How detection works](detection.md)).
- **Autotrack on** (`autotrack.enabled`, off by default). It is set for all cameras on
  **Settings › Cameras**, in the **Autotrack** card, and per camera in the camera's own **Autotrack** card,
  next to its **PTZ** card.
- A camera that can turn: by its own steps, by continuous moves, or by short timed turns. A camera
  that none of these turns shows "This camera can't turn, so it can't follow."

The camera's **Autotrack** card lists what is left to do before the camera follows well, with a
link for each: **Turn on detection**, **Calibrate click to move** and **Measure the response**.

## How a follow starts

There are three ways, and only the first is started by a person.

- **Pick a target**, in Live. While it is on, a click or a tap on a person or a vehicle makes the
  camera follow it. It is off whenever the page opens. Where boxes overlap, a click picks the
  person. A click replaces any follow already running, and it never waits for the pause after a
  follow (see below). It is refused while someone else is controlling the camera.
- **Follow automatically: Everything.** Chosen in the camera's **Autotrack** card
  (`autotrack.follow_everything`, per camera only, off by default). Any object the camera detects
  starts a follow, wherever it is in the picture, a person first. Only objects that were seen moving
  start one, and weak detections never do.
- **Follow automatically: a filter.** The camera follows what a filter matches on it: in its zones,
  of its types. The same choice is shown on the filter as **Follow with a PTZ camera**. One filter
  per camera. A camera has either **Everything** or a filter, never both.

Some rules hold for the automatic starts (Everything or a filter), not for a click:

- **A track is followed once.** A track that was followed is not started again while it lasts.
- **No start from a zone while the camera is turned.** A filter's zone that counts as the whole picture while
  the camera is away (see [While a camera is turned](zones.md#while-a-camera-is-turned)) never
  starts a follow. A follow starts only on a real zone entry at home.
- **No start while someone holds the camera.** A person moving it from Live, or a rule, comes
  first. A match that arrives while a start is already under way is dropped, not queued.
- **The pause after a follow** (`autotrack.cooldown`, **Pause after**, 30 seconds by default). After
  a follow ends, a filter or Everything may start the next one only this long after the camera is
  back at its return point. "Back" means home, or at the return preset, reached by anyone. So after **Stop**, or after a person took the camera, nothing starts
  by itself until the camera is sent home. The card then says "The camera is not back yet".
- **People first** (`autotrack.prefer_people`, on by default). When people and vehicles match at
  once, the follow starts on a person. A follow of a vehicle moves to a person once the vehicle has
  been followed for at least 3 seconds and the person has matched the filter twice. A follow of a person never moves to another
  person, and a click is never moved.

Live shows what starts follows by itself ("Auto-follow: off", "Auto-follow: everything" or the
filter's name) and a **Following** badge while the camera follows.

**Home and Away.** A mode can turn the automatic starts (Everything or a filter) on or off, under
**Settings › Modes**, in **Automatic autotrack**: for example off in Home and on in Away. The
mode's value wins over the global and the camera's **Autotrack** while that mode is active. It
never stops a click: **Pick a target** follows in every mode, as long as the camera's own
**Autotrack** is on. A camera that can't follow (see [Cameras that can't follow](#cameras-that-cant-follow))
never follows, whatever a mode says. A new server sets no mode value, so
nothing changes until an admin sets one. The **Autotrack** row keeps showing its stored value; a
line under it, "Home: off, Away: on. Set in Modes", says what each mode does. See
[Automatic autotrack per mode](modes.md#automatic-autotrack-per-mode).

## How the camera moves

### Aim

**Aim at** (`autotrack.aim`, `head_body` by default) is the point of the target the camera keeps in
the middle:

- **Head and body** (`head_body`): a point 35 % of the box's height down from its top on a person,
  so the head and upper body stay in view; the middle of a vehicle.
- **Box centre** (`centre`): the middle of the box.
- **Box edges** (`edges`): the camera moves only when an edge of the box comes near the edge of the
  picture, and just enough to bring it back. The margin is half the dead zone in from each edge. A
  box too big to fit keeps a person's head, else the middle.

### Dead zone

**Dead zone** (`autotrack.dead_zone`, 0.15 by default, 0.05 to 0.4) is how far from the middle of
the picture, as a share of it, the aim point may be before the camera moves. More is calmer; less
keeps the target nearer the middle.

- **Moving in steps**, the camera turns only on an axis where the aim point is outside the dead
  zone. After each step it waits for the step to finish, plus a short settle of at least 0.2
  seconds, before it judges the next picture: a box from a picture taken mid-turn says nothing of
  where the target is. One follow turns the camera at most about one picture away from where it
  began, unless the target's own box is seen out that way.
- **Moving continuously**, the camera makes one turn at a time. Each turn covers how far the
  target is off the middle and how far it will walk until the next turn can land, so the target
  ends the turn a little behind the middle and walks back through it; a turn lasts up to 2.5
  seconds, and a faster speed is used where a slower one would take longer than a second. Then the
  camera settles: nothing more is sent until the turn is over and the camera is still, and a box
  from a picture taken before then is not used to aim, as it shows the picture mid-turn. The
  target's own speed is read only from pictures taken while the camera stood still, over most of a
  second (before the first turn of a follow, the tracker's own reading, as the camera has not
  moved; a box cut off at the edge of the picture waits for those pictures too). Inside the dead
  zone it keeps pace only with a target that is really walking (its box moved over the last
  second); a person standing still does not make it creep. The settle makes each turn land where
  the pictures say the target is, so the camera never swings back and forth on old pictures; the
  cost is a pause between turns, longest on a camera whose pictures reach Bullseye late.

### Steps, continuous moves and short timed turns

**How it moves** (`autotrack.move_mode`, per camera only, `auto` by default):

- **Auto** turns the camera at a speed where the response measurement found continuous moves that
  work on both pan and tilt, and moves it in steps otherwise.
- **Steps** moves it by an amount, the way click to move does (`ptz.move_mode`).
- **Continuous** turns it at a speed. It can be chosen only once the measurement found continuous
  moves; without them the camera moves in steps.

A camera whose own steps don't turn it, or that has none, is turned by **short timed turns**
instead: a turn at a speed for a moment. The card then says following is rougher on this camera.
If a step is seen not to turn the camera during a follow, the follow switches to short turns at
once. If neither works, the follow ends.

### The response measurement

**Measure response**, in the camera's **Autotrack** card, times how the camera answers: how long
before it starts to move, how long a step takes, how fast the picture moves at each of five speeds
on each axis, and how much its zoom narrows the picture. It moves and zooms the camera for about a
minute, asks first, and puts the camera back where it was. Pressing any PTZ control ends it and keeps
nothing. It needs a camera that reports where it points. Without it, autotrack moves in steps with
standard timings. Continuous moves also need click to move calibrated on both axes.

### Zoom

**Zoom to keep the size** (`autotrack.zoom`, off by default) zooms in on a small target and out of a
large one: a person is kept between a quarter and a half of the picture's height, a vehicle between
a fifth and two fifths. It zooms only while the target is near the middle. When the target is lost,
the camera first zooms all the way out, then goes back.

## End stops and cameras that turn all the way round

A camera that reports where it points tells autotrack when it has reached the end of its range on
an axis. An end is learnt only from a real stop: the camera was asked to turn that way, without a
break, for longer than its delay before moving, and two readings a moment apart still show it at
the end. A reading right after a command, before the camera started, is never taken as a stop.

A learnt end holds that direction back for 5 seconds. After that the camera is sent that way again,
and a real end is learnt again from its next stop, so one wrong reading never takes an axis away
for the whole follow.

A pan that is seen passing its seam (from one end of its range straight to the other) turns all the
way round, as 360° cameras do, and never has an end. What autotrack learns of a camera's ends is
kept for later follows.

## When the target is lost

A target not matched for 1 second is lost: the camera stops and holds. While it is lost:

- **The same target may come back.** A confirmed track of the same type is taken as the target when
  it is within 0.15 of the picture of where the target was heading: anywhere from where it was last
  seen to where its last speed would have carried it in 2 seconds. It must have moved, or have
  started after the target was last seen.
- **Someone new may take over** a follow started by a filter or Everything. A new track takes the
  follow at once when it is of the same type or a better one (a vehicle never takes a lost person's
  follow), has matched the filter twice, and started after the target was last seen. A follow
  started by a click is never taken over this way.

If nothing is found for **Give up after** (`autotrack.lost_after`, 10 seconds by default, 1 to 60),
the follow ends.

## How a follow ends, and where the camera goes

| What ends it                                                                                                                  | What the camera does                                                                   |
| ----------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------- |
| The target lost for **Give up after**                                                                                         | Goes back to its return point                                                          |
| **Longest follow** reached (`autotrack.max_duration`, 300 seconds by default, 0 for no limit)                                 | Goes back to its return point                                                          |
| Detection switched off for the camera                                                                                         | Goes back to its return point                                                          |
| Detection stopped answering                                                                                                   | Stops, then goes back to its return point                                              |
| **Stop** pressed in Live                                                                                                      | Stops and stays where it is                                                            |
| A person takes the camera (any PTZ control)                                                                                   | Stays where the person moves it                                                        |
| Autotrack switched off, or a switch to a mode where it is off, under a follow that started by itself (Everything or a filter) | Stops, then goes back to its return point                                              |
| Autotrack switched off under a follow started by a click                                                                      | Stops and stays where it is                                                            |
| PTZ controls switched off                                                                                                     | Stops, then goes home (see [Switching PTZ off](ptz.md#ptz-controls-switching-ptz-off)) |
| The camera can't turn, or stops answering                                                                                     | Stays where it is                                                                      |

**A follow that started by itself goes back when autotrack goes off.** No one is steering it, so
leaving the camera turned away would keep its zones paused, the zones of Home's own filters
among them. It goes back the same way as after a lost target: to the return preset, or home. A follow
started by a click stays where it is, as after **Stop**: the person is
watching.

**The return point** is **Return to** (`autotrack.return_preset`, per camera only). Unset, it is the
camera's home. A preset that is no longer on the camera, or a move to it that fails, sends the
camera home instead. The way back runs below a person: a press of any PTZ control interrupts it.
It is given up after 30 seconds.

**Return home after idle** (`ptz.return_home_after`, see [PTZ cameras](ptz.md#home-and-away))
starts counting once a follow lets the camera go. So a camera that went back to a return preset is
still sent home once it has been idle that long. At 0 a camera with position never returns this way; one with no position is still counted home after 5 minutes.

## Events from a follow

A track the camera followed is kept as an object and an event even if it never passed the moved
test that normally decides whether a track is reported (see
[Tracks ended by a PTZ move](detection.md#tracks-ended-by-a-ptz-move)). Its path was not read live
and holds the camera's own turns, so such an event notifies no one and starts no autotrack. Starts
and stops by a person are written to the audit log.

## Its settings

| Setting                          | Key                           | Default       | Range                                                                  | Where                                                                                 |
| -------------------------------- | ----------------------------- | ------------- | ---------------------------------------------------------------------- | ------------------------------------------------------------------------------------- |
| Autotrack                        | `autotrack.enabled`           | Off           | on or off, globally and per camera; per mode for automatic starts only | **Settings › Cameras**, a camera's **Autotrack** card; per mode, **Settings › Modes** |
| Follow automatically: Everything | `autotrack.follow_everything` | Off           | per camera only                                                        | a camera's **Autotrack** card                                                         |
| How it moves                     | `autotrack.move_mode`         | Auto          | Auto, Steps or Continuous, per camera only                             | a camera's **Autotrack** card                                                         |
| Aim at                           | `autotrack.aim`               | Head and body | Head and body, Box centre or Box edges                                 | **Settings › Cameras**, a camera's **Autotrack** card                                 |
| Dead zone                        | `autotrack.dead_zone`         | 0.15          | 0.05 to 0.4                                                            | **Settings › Cameras**, a camera's **Autotrack** card                                 |
| Give up after                    | `autotrack.lost_after`        | 10 seconds    | 1 to 60 seconds                                                        | **Settings › Cameras**, a camera's **Autotrack** card                                 |
| Longest follow                   | `autotrack.max_duration`      | 300 seconds   | 0 (no limit) to 3600 seconds                                           | **Settings › Cameras**, a camera's **Autotrack** card                                 |
| Pause after                      | `autotrack.cooldown`          | 30 seconds    | 0 to 600 seconds                                                       | **Settings › Cameras**, a camera's **Autotrack** card                                 |
| Return to                        | `autotrack.return_preset`     | Home          | a preset, per camera only                                              | a camera's **Autotrack** card                                                         |
| Zoom to keep the size            | `autotrack.zoom`              | Off           | on or off                                                              | **Settings › Cameras**, a camera's **Autotrack** card                                 |
| People first                     | `autotrack.prefer_people`     | On            | on or off                                                              | **Settings › Cameras**, a camera's **Autotrack** card                                 |

## Cameras that can't follow

A camera that can't say where it points and whose own home did not pass its self-test never
follows. Its **Autotrack** card has no switch, only a line that says why; Live shows no **Pick a
target** for it; and neither **Follow automatically** nor a mode starts a follow on it. A value of
**Autotrack** stored for it earlier, globally or on the camera, is kept but has no effect.

**Why.** A follow turns the camera wherever the target goes. On such a camera Bullseye can't read
where that is, and has no home to bring it back to, so after a follow the camera would stay turned
away, its zones paused, until someone noticed. Sending the follow's moves again backwards would
only bring it back approximately.

Its presets and manual moves work as on any camera, and it goes home by itself, as set up in its
own app. See [Cameras that can't say where they point](ptz.md#cameras-that-cant-say-where-they-point).
A camera whose home works, or that reports where it points, can follow.
