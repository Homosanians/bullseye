---
title: Zones and masks
---

# Zones and masks

A camera's **Zones** tab (in its settings panel, for users who may edit the camera) draws places and
masks on the camera's picture. A PTZ camera's zones belong to its home view: use **Go home and take
the picture** before drawing, and away from home its zones and masks pause.

## The kinds

| Kind            | What it does                                                                                                                                                                            |
| --------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Zone**        | A named place, such as Dune or Gate. It marks the detections inside it, so a filter, a search or a notification can pick it. By itself a zone notifies nobody.                      |
| **Object mask** | Objects inside it are not detections while they are there (they are still tracked). Tick the types it hides, such as **Vehicle** for parked cars; with none ticked it hides every type. |
| **Motion mask** | Movement inside it never wakes the detector, such as trees in the wind or a clock on the wall.                                                                                          |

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

## After an upgrade

Zones from before keep working as they did:

- An **alert zone** became a zone. Its labels, hours and push were already moved into a filter of its
  own, which is listed under **Used by** and keeps notifying exactly as before.
- An **exclusion zone** became an object mask that hides every type.
- A camera with no zone keeps the filter **Objects anywhere** as it was; drawing or removing zones does
  not add the camera to it or take it out.
