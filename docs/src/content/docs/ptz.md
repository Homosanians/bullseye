---
title: PTZ cameras
---

A camera that pans, tilts or zooms (PTZ) gets its controls in Live: a pad or buttons, its presets,
click to move, and **Pick a target** for autotrack. Bullseye asks the camera over ONVIF what it can do
when the camera is added, and its **PTZ** card (the camera's settings panel, **Settings** tab) shows
the answer, the self-test and the camera's own PTZ settings. How the camera follows people by itself
is on its own page: [Autotrack](autotrack.md).

## Home and away

A PTZ camera has a **home** position: the view it watches when nobody is moving it. Its zones and
masks are drawn on the home view (see [Zones and masks](zones.md)).

While the camera is moving, or pointing anywhere else, it is **away**. Away, its zones pause: a zone
drawn around the gate would now lie over some other part of the picture, so what is inside it means
nothing. Detection goes on, and recording is not affected. When the camera comes back home and
settles, its zones work again.

### Filters while the camera is turned

By default, while the camera is away a filter's zone counts as that camera's whole picture: a filter
"a person enters the Walkway" still makes an event for a person anywhere in the picture, and its
notifications and rules run as usual. Listed under that filter and opened, its details say "Camera
was turned; the zone was not checked"; its card in the list does not. Zones a filter leaves out exclude nothing while the camera is
away: the whole picture left out would silence everything. A follow rule never starts on such a
match, only on a real zone entry at home. To keep a filter silent instead, switch on **While the camera is turned: stay silent**
under **Where** in the filter. A filter about a line crossing still makes nothing while the camera
is away: a line has no whole-picture meaning. Where the camera points is unknown counts as away. A
camera with PTZ controls switched off is never away, so its zones always apply. More in
[Zones and masks](zones.md#while-a-camera-is-turned).

**Return home after idle** sends the camera home after that many seconds without anyone controlling it
(0, the default, never does; a camera that can't say where it points is still counted home after 5 minutes, see below). The key is `ptz.return_home_after`, 0 to 3600 seconds, for all cameras
or per camera. The move home gives way to anyone else: it never interrupts a person or a follow.

## Who controls the camera

Several things can move a PTZ camera: a person in Live, a rule, autotrack and the move home after
idle. One of them holds the camera at a time, in this order, first wins:

1. a person in Live;
2. a rule;
3. autotrack;
4. the move home after idle.

Something of the same or a higher rank takes the camera over; a lower one waits. A person's hold
lasts while they use the controls and a moment after; when a hold ends, the camera is stopped,
unless someone else has taken it since. Any press of a PTZ control ends a follow. The idle time of
**Return home after idle** counts from when the last hold ended.

## Cameras that can't say where they point

Some cameras turn but never report where they point, and their own home does not work. Bullseye
finds this in the camera's self-test. Such a camera has **no home in Bullseye**:

- Live shows no **Home** button, and going home or setting home is refused.
- **Return home after idle** sends it nothing. It is the time after which Bullseye counts the camera
  home again (see below), so set it to the same time as the camera's own return. At 0 it is counted home after 5 minutes.
- Switched off away from home (see [Switching PTZ off](#ptz-controls-switching-ptz-off)), it is sent
  nothing and is counted home the same way.
- It has no autotrack: no switch, no **Pick a target**, and no follow starts on it by itself (see
  [Autotrack](autotrack.md#cameras-that-cant-follow)).

Its presets, the pad, taps and **Click to move** work as on any camera.

**Why.** Bullseye can't see where such a camera points, so it can't bring it back to a known place
or check that it got there. Sending its own moves again backwards would only be approximate, and
could leave the camera away for hours. Set the camera's home, and when it goes there, in the
camera's own app instead: the camera then goes home by itself.

**Position unknown.** Once Bullseye has moved such a camera (a tap, a click, a preset, its self-test),
it can't see when the camera is home again, and its zones pause (see [Home and away](#home-and-away)).
Once the camera has been left alone for its **Return home after idle** time, Bullseye counts it home,
as its own return should have brought it there, and its zones apply again. Each new move starts that
time again. On Live the PTZ button carries a small warning dot while the zones are paused, on a
computer and on a phone alike. Its tooltip says when they resume, "Zones resume in 1:23", counting down
to that moment. Nothing else is shown, and nothing is drawn over the picture, so the camera's own clock
stays readable. A camera with PTZ switched off has no PTZ button, so it shows no dot. With the time at
0, the default, the camera never returns by Bullseye's word, but one with no position still counts as
home after 5 minutes with no move, so its zones never stay paused for good; the tooltip counts down
to that. Its PTZ card and **Zones** tab warn about this until the time is set. Moves made outside
Bullseye, such as in the camera's own app or by its patrol, are not seen at all.

A camera that reports where it points, or whose own home works, is not affected: it goes home as
described above, and can follow.

## A camera the self-test did not see move

The self-test counts a move only when it sees one: the camera's reported position changed, or its
picture did. A camera that answers its moves is not enough, because some fixed cameras say they have
PTZ over ONVIF and answer every move without turning.

The picture is checked only while detection is on for the camera. With no position that changes and
no picture, the test can't confirm the move. It then says **Moves when told to: not checked**, with
the reason and what to do: turn on detection for the camera and run the test again. **Moves
diagonally** says **not checked** too, because that check is tried only on a camera seen to move.

A camera the test did not see move is one it sent a turn to and then saw nothing change. Either it
refused the move, or its position and picture did not change or could not be read. Live offers such
a camera nothing that turns it: no pad, zoom buttons, taps, **Click to move** or **Pick a target**.
Autotrack, follow rules and the move home don't run for it. Its zones never pause, because it was
not moved. Its **PTZ** card keeps the self-test, so you can run it again with detection on, and the
**PTZ controls** switch. A camera with no continuous pan or tilt is not judged this way, since the
test sends it no turn.

**Why.** Bullseye can't tell a camera that turns from one that only answers unless it sees a change.
Offering a pad that does nothing, or saying "passed" for a move nobody saw, would be wrong either
way. A stored result from before this rule may still say "passed": run the test again.

## PTZ controls: switching PTZ off

Some fixed cameras say they have PTZ over ONVIF but cannot move. The self-test finds most of them
(see [A camera the self-test did not see move](#a-camera-the-self-test-did-not-see-move)). To make
such a camera count as fixed everywhere, switch **PTZ controls** off in its **PTZ** card and save:

- Live shows no PTZ controls, no presets, no **Pick a target** and no follow status.
- Autotrack, follow rules and the move home do not run for it.
- It is never away: its zones and events always work, and no frame is skipped as away.
- Its PTZ and Autotrack cards give way to the switch and one line, "PTZ is off for this camera".
- It can have a privacy mask, like any fixed camera (see [Privacy masks](zones.md#privacy-masks)).

A camera switched off while it is away from home goes home first, the way it always goes home (its
own home, or the home Bullseye keeps), and its zones stay paused until it is there. If it can't go
home, it is not sent again and its zones stay paused until Bullseye counts it home, once its **Return home after idle**
time has passed (5 minutes when that is 0). One with no home in Bullseye (see [Cameras that can't say where they
point](#cameras-that-cant-say-where-they-point)) is sent nothing, and is counted home the same way. Once switched off, nothing moves it: a move
from another Live tab, a rule or autotrack is refused.

A camera with a privacy mask does not turn, so PTZ controls can't be switched on again while it has
one: remove the mask on its **Zones** tab first. Such a camera shows no pad in Live, and says why.

Bullseye still asks the camera what it can do; the camera's **Overview** says "Reports PTZ (switched
off)". Switch **PTZ controls** on again and save to bring everything back. The switch is per camera
only, and on by default, so a camera that reports PTZ has its controls unless you switch them off.
