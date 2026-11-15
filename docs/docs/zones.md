---
title: Zones and masks
---

# Zones and masks

A camera's **Zones** tab (in its settings panel, for users who may edit the camera) draws places and
masks on the camera's picture. A PTZ camera's zones belong to its home view: use **Go home and take
the picture** before drawing, and away from home its zones and masks pause. A PTZ camera cannot have a
privacy mask yet (see below).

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
- playback, clips on **Events**, hover previews and share links;
- the pictures Bullseye makes: timeline and search stills, best frames, the zone editor's picture and
  notification pictures;
- downloads: a clip download and a case archive (a share link's too) are encoded again with the masks
  burned in, so they take longer to prepare than a plain copy, and are H.264 without sound.

What it does not do, in this release:

- **Detection still sees under it.** A person behind a privacy mask is still detected and can still
  notify; mask what should not be detected with an object mask too.
- **The recording keeps the full picture.** The masks are laid over the picture whenever it is shown or
  downloaded; masking inside the recording itself comes later. A plate or face picture of an object
  that was ever near a privacy mask is not shown at all, since where the crop lay is not kept.
- **A camera that turns cannot have one.** Once a PTZ camera leaves its home view, a mask drawn on the
  home view would cover the wrong place, and Bullseye keeps no record of where the camera pointed for
  playback and downloads.

Changing or removing a privacy mask is written to the audit log, like any change of zones.

## After an upgrade

Zones from before keep working as they did:

- An **alert zone** became a zone. Its labels, hours and push were already moved into a filter of its
  own, which is listed under **Used by** and keeps notifying exactly as before.
- An **exclusion zone** became an object mask that hides every type.
- A camera with no zone keeps the filter **Objects anywhere** as it was; drawing or removing zones does
  not add the camera to it or take it out.
