---
title: PTZ cameras
---

# PTZ cameras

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
(0, the default, never does). The key is `ptz.return_home_after`, 0 to 3600 seconds, for all cameras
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

Some cameras turn by steps but never report where they point, and their own home does not work.
Bullseye finds this in the camera's self-test. For such a camera it keeps a list of the moves it sent
itself, and goes home by sending them again backwards, last first: a step by the same amount the
other way, a continuous turn for as long at the same speed the other way. This is approximate: it
can never be confirmed that the camera arrived.

**Position unknown.** Some moves can't be undone this way: a move to a preset, a move to a position,
the camera's own home, a move whose answer could not be read, or a way back that did not finish.
Moves made outside Bullseye, such as in the camera's own app or by its patrol, are not seen at all.
After such a move Live shows "Position unknown, zones paused": the camera can't find its way home,
and its zones stay paused (see [Home and away](#home-and-away)).

**Camera is home.** Turn the camera to its home view first, in its own app if need be, then press
**Camera is home** in Live. Bullseye sends the camera nothing; it counts the camera as home, its
zones apply again and the list of moves starts afresh. Autotrack's pause after a follow also counts
from then.

**Autotrack is experimental on such a camera.** Its autotrack switch carries an **Experimental**
badge: it follows by steps with no position to read back, and returns only by undoing its moves.
It follows only when **Autotrack** is switched on in that camera's own settings, never from the
setting for all cameras. Live shows no **Pick a target** for it otherwise. More in
[Autotrack](autotrack.md).

## PTZ controls: switching PTZ off

Some fixed cameras say they have PTZ over ONVIF but cannot move. For such a camera, switch **PTZ
controls** off in its **PTZ** card and save. The camera then counts as a fixed camera everywhere:

- Live shows no PTZ controls, no presets, no **Pick a target** and no follow status.
- Autotrack, follow rules and the move home do not run for it.
- It is never away: its zones and events always work, and no frame is skipped as away.
- Its PTZ and Autotrack cards give way to the switch and one line, "PTZ is off for this camera".
- It can have a privacy mask, like any fixed camera (see [Privacy masks](zones.md#privacy-masks)).

A camera switched off while it is away from home goes home first, the way it always goes home (its
own home, the home Bullseye keeps, or by undoing Bullseye's moves), and its zones stay paused until
it is there. If it can't go home, Live says its position is unknown and its zones stay paused until
you turn it to its home view and press **Camera is home**. Once switched off, nothing moves it: a move
from another Live tab, a rule or autotrack is refused.

A camera with a privacy mask does not turn, so PTZ controls can't be switched on again while it has
one: remove the mask on its **Zones** tab first. Such a camera shows no pad in Live, and says why.

Bullseye still asks the camera what it can do; the camera's **Overview** says "Reports PTZ (switched
off)". Switch **PTZ controls** on again and save to bring everything back. The switch is per camera
only, and on by default, so a camera that reports PTZ has its controls unless you switch them off.
