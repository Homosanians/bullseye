---
title: Zones and masks
---

# Zones and masks

A camera's **Zones** tab (in its settings panel, for users who may edit the camera) draws places and
masks on the camera's picture. A PTZ camera's zones belong to its home view: use **Go home and take
the picture** before drawing. Away from home its zones and masks pause, and a filter's zone counts as
the whole picture instead (see [While a camera is turned](#while-a-camera-is-turned)). A PTZ camera
cannot have a privacy mask yet (see below).

## The kinds

| Kind             | What it does                                                                                                                                                                            |
| ---------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Zone**         | A named place, such as Dune or Gate. It marks the detections inside it, so a filter, a search or a notification can pick it. By itself a zone notifies nobody.                      |
| **Object mask**  | Objects inside it are not detections while they are there (they are still tracked). Tick the types it hides, such as **Vehicle** for parked cars; with none ticked it hides every type. |
| **Motion mask**  | Movement inside it never wakes the detector, such as trees in the wind or a clock on the wall.                                                                                          |
| **Privacy mask** | Blacked out wherever the camera's picture is shown, such as a neighbour's window. See [Privacy masks](#privacy-masks).                                                                  |

Inside means the bottom centre of an object's box: a person whose feet are in the zone is in it.

## Zones are places, filters say what matters

A zone has no labels, hours or notifications of its own. To be told about people at the gate in the
evening, make a filter: the zone, the person type and the hours, then subscribe to it on
**Events › Notifications**.

Each zone lists the filters you can use that refer to it, under **Used by**, each a link to it.
**Make a filter for this zone** opens a new filter on **Events** with the camera and the zone already
chosen; it is saved only when you save it. A zone you have just drawn needs saving first.

Saving zones never adds, changes or removes a filter. A filter that names a zone you remove later
finds nothing through it until a zone of that name is drawn again. A filter can pick a zone by name
across cameras: "Street" picks every zone called Street on the cameras the filter covers.

## While a camera is turned

A PTZ camera's zones are drawn on its home view. While the camera is turned away from it (following
someone, moved by hand, after a patrol, or when Bullseye cannot tell where it points), a zone would
cover the wrong place, so Bullseye does not check zones. Detection goes on.

- **By default, a filter's zone counts as the whole picture.** A filter "a person enters the
  Walkway" still makes an event for a person anywhere in that camera's picture, and its
  notifications and rules run as usual. The whole picture is only that zone's own camera's: a turned
  camera never lets in events from another camera.
- **The event says so.** Listed under such a filter and opened, its details show "Camera was
  turned; the zone was not checked" on a muted line, so it is not mistaken for someone seen in the
  zone. Its card in the list stays as any other, so the note does not repeat under every one.
- **Zones left out don't apply.** A filter that leaves a zone out ("not in the Street") excludes
  nothing while the camera is turned: the whole picture left out would silence everything.
- **Autotrack is not started by it.** A follow rule starts only on a real zone entry at home, so a
  follow never starts the next one from what it saw while turning, and a track followed once is not
  followed again while it lasts.
- **To stay silent instead,** open the filter on **Events** and, under **Where** with a zone picked,
  switch on **While the camera is turned: stay silent**. That filter then makes no event on a turned
  camera, as before.
- **Lines still pause.** A line has no whole-picture meaning, so a filter about a line crossing makes
  no event while the camera is turned.
- **Back home, zones apply again.** From the moment the camera is home, everyone in view, someone
  first seen while it was turned included, is judged by the zone again.

A camera without PTZ, or one whose PTZ is switched off, is never turned, so its zones always apply.

## Drawing

- Drag a corner, or the whole zone by its inside. Tap an edge for a new corner; hold a corner (or use
  **Remove corner**) to remove it. Arrow keys move a focused corner, Delete removes it.
- **Corners snap.** A corner dragged within about 8 screen pixels of another zone's or mask's corner
  takes exactly that corner, so two zones side by side share their edge. Failing that it lands on the
  nearest edge of another shape, or on the picture's edge. A ring shows where it will land. Hold
  **Alt** to place it freely.
- **Limits:** at most 16 zones and masks on a camera, each with 3 to 24 corners. A zone drawn before
  this limit with more than 24 corners is simplified to 24 at the next start, keeping its shape as
  closely as it can, and the change is written to the audit log.

## Privacy masks

A privacy mask is blacked out, in solid black, everywhere the camera's picture is shown, for every
user, administrators too:

- live, in the grid and the one-camera view, with digital zoom too;
- playback, clips on **Events** and hover previews; a share link does not play such a camera's clips,
  and says to download the case instead;
- the pictures Bullseye makes: timeline and search stills, best frames, plate pictures, the zone
  editor's picture and notification pictures;
- downloads: a clip download and a case archive (a share link's too) are encoded again with the masks
  burned in, so they take longer to prepare than a plain copy, and are H.264 without sound. One such
  download is prepared at a time: another is asked to wait, and the server needs 2 GB free to prepare
  one.

What it does not do, in this release:

- **Detection still sees under it.** A person behind a privacy mask is still detected and can still
  notify; mask what should not be detected with an object mask too.
- **The recording keeps the full picture.** The masks are laid over the picture whenever it is shown or
  downloaded; masking inside the recording itself comes later. A plate picture read before this
  release (where it was cut from is not known) is not shown on a camera with a privacy mask.
- **A camera that turns cannot have one.** Once a PTZ camera leaves its home view, a mask drawn on the
  home view would cover the wrong place, and Bullseye keeps no record of where the camera pointed for
  playback and downloads. A camera whose PTZ Bullseye cannot check is refused too. If a camera with a
  privacy mask turns out to turn, Bullseye does not move it at all, home included, until the mask is
  removed.
  A camera with its [PTZ controls](ptz.md#ptz-controls-switching-ptz-off) switched off counts as
  fixed and can have one.
- **The masks are drawn on the sub stream's picture and laid over the main stream's as the same share
  of the picture.** This holds when both streams show the same view, as cameras do, also when the sub
  stream is squeezed to another shape (704 × 576 under a 16:9 main stream).

Changing or removing a privacy mask is written to the audit log, like any change of zones.

## After an upgrade

Zones from before keep working as they did:

- An **alert zone** became a zone. Its labels, hours and push were already moved into a filter of its
  own, which is listed under **Used by** and keeps notifying exactly as before.
- An **exclusion zone** became an object mask that hides every type.
- A camera with no zone keeps the filter **Objects anywhere** as it was; drawing or removing zones does
  not add the camera to it or take it out.
