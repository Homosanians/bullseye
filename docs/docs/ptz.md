---
title: PTZ cameras
---

# PTZ cameras

A camera that pans, tilts or zooms (PTZ) gets its controls in Live: a pad or buttons, its presets,
click to move, and **Pick a target** for autotrack. Bullseye asks the camera over ONVIF what it can do
when the camera is added, and its **PTZ** card (the camera's settings panel, **Settings** tab) shows
the answer, the self-test and the camera's own PTZ settings.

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
notifications and rules run as usual. Listed under that filter, its card and details say "Camera was
turned; the zone was not checked". Zones a filter leaves out exclude nothing while the camera is
away: the whole picture left out would silence everything. A follow rule never starts on such a
match, only on a real zone entry at home. To keep a filter silent instead, switch on **While the camera is turned: stay silent**
under **Where** in the filter. A filter about a line crossing still makes nothing while the camera
is away: a line has no whole-picture meaning. Where the camera points is unknown counts as away. A
camera with PTZ controls switched off is never away, so its zones always apply. More in
[Zones and masks](zones.md#while-a-camera-is-turned).

**Return home after idle** sends the camera home after that many seconds without anyone controlling it
(0, the default, never does).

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
