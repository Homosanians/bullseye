---
title: Home and Away
---

Bullseye has two modes, **Home** and **Away**. One of them is active at any time. Bullseye stores
the mode that was active when each event started, so the event keeps that mode for good. This
page explains how the active mode is chosen, who may switch it, and what is logged.

The mode changes nothing on its own: recording, notifications, footage and autotrack work as
before. A filter can check the mode (see [A filter's Mode condition](#a-filters-mode-condition)),
and that filter then decides which events notify and which keep their footage. A mode can turn
automatic autotrack on or off (see [Automatic autotrack per mode](#automatic-autotrack-per-mode)).
Retention never depends on the mode.

## The mode in the top bar

The top bar shows the active mode to everyone, just before the system health: a house and
**Home mode**, or an open door and **Away mode**. The word "mode" keeps it apart from a site
that is itself named Home. On a phone the icon stands alone; a screen reader reads it as
"Mode: Away". Its tooltip says why the mode is on, for example "Away, switched by Person A, until
18:00". It is not a warning: Away is never drawn in a status colour.

While the page asks Bullseye for the mode, the button's place is held by grey placeholders, so
nothing beside it moves. If the mode cannot be read, the button stays in its place, greyed out,
and its tooltip says why; the page keeps asking, and the button returns once Bullseye answers.

A click opens the mode's popup (a sheet from the bottom of the screen on a phone):

- **The state line** repeats why the mode is on.
- **Home | Away** picks the mode to switch to. The other mode is picked when the popup opens.
- **How long** offers **Until the schedule changes (18:00)**, the default, or **Until I change
  it**. See [Which mode is active](#which-mode-is-active) for what each means. The choice is not
  shown when no change is ahead (no schedule, or one that never changes): the switch then holds
  until someone changes it.
- **Switch to Away** sends the switch. The button spins until Bullseye answers, and the popup
  closes once the switch is made. If Bullseye refuses it or cannot be reached, the popup stays
  open and the button is outlined in red; its tooltip says why. Press it again to retry.
- **Back to the schedule** appears while a switch holds. It ends the switch, and the schedule
  decides again at once. A refusal is shown on it the same way.

A user without the **Switch the mode** permission (View only, Live only) sees the state line
only.

The top bar asks Bullseye for the mode every half minute, as soon as Bullseye answers again after
a drop, and just after the hour the next change is due. A switch made on another device shows
within half a minute.

## The schedule

Admins set the weekly schedule under **Settings › Modes**, in the **Schedule** card. It is one
grid: the days of the week as rows, Monday first, and the 24 hours as columns. Painted hours are
Away; the rest are Home. Tap or drag to paint hours, or use the arrow keys and Space. The hours
are on the server's clock, and the card names its time zone.

- **Save** is off until you change the grid, and spins while Bullseye saves. **Discard** puts the
  grid back as it was saved. Nothing is saved while you paint: each save can change the mode and
  is logged, so the schedule is saved whole.
- **An empty grid** saves no schedule: Home all week.
- **A refused save** keeps your painted hours and marks the Save button, with the reason on its
  tooltip.
- A saved schedule shows in the top bar at once.

## Automatic autotrack per mode

Admins set whether PTZ cameras follow by themselves in each mode under **Settings › Modes**, in
the **Automatic autotrack** card, after the Schedule. It has a row for Home and a row for Away,
each with three choices:

- **As usual**, the default: the mode sets nothing, and each camera's own **Autotrack** setting
  decides, as without modes. A new server starts so, so nothing changes until an admin chooses.
- **Off**: no follow starts by itself while the mode is active, on any camera.
- **On**: follows start by themselves on every camera that can follow, even one whose own
  **Autotrack** is off. A camera still needs its own **Follow automatically** on (Everything or a
  filter): On never picks what a camera follows.

**Save** is off until you change a choice and spins while Bullseye saves; **Discard** puts the
choices back. A refused save marks the Save button, with the reason on its tooltip.

What the mode's value changes, and what it does not:

- **Only the automatic starts read it:** a camera's **Follow automatically** (Everything or a
  filter). **Pick a target** in Live follows in every mode, as long as the camera's own
  **Autotrack** is on.
- **The mode's value wins** over the global and the camera's **Autotrack** while the mode is
  active. A camera that can't follow (see [Autotrack](autotrack.md#cameras-that-cant-follow)) is
  the exception: no mode makes it follow.
- **The other settings screens show the stored value.** The **Autotrack** row on **Settings ›
  Cameras** and on each camera keeps its own value, and a line under it says what each mode does,
  "Home: off, Away: on. Set in Modes", with a link here. The line is shown only when a mode sets
  the value, and only to admins.

**A switch while a follow runs.** When the mode changes to one where automatic autotrack is off
(or an admin saves Off for the active mode), a follow that started by itself ends at once: the
camera stops, then goes back to its return point, as after a lost target, so it does not stay
turned away with its zones paused. A camera whose position is already unknown is sent no move;
it waits for a person to turn it home. A follow started by a click keeps running. A switch to a
mode where it is on starts nothing by itself: the next match starts a follow. See
[How a follow ends](./autotrack.md#how-a-follow-ends-and-where-the-camera-goes).

Saving the card writes **Changed settings** to the audit log.

## A filter's Mode condition

A filter's **Mode** card, under **What** after the Schedule, ticks **Home**, **Away**, or both.
The filter then matches only events that started in a ticked mode. It is one filter for the feed,
search and notifications alike.

- **Nothing ticked** is no condition: the filter matches events in any mode.
- **An event keeps its mode.** Bullseye stores the mode on each event as it starts
  (`events.mode`), so the feed, search, a notice and a rule all read the same mode, before and
  after a switch. An event that starts in Away and is updated after a switch to Home still matches
  an Away filter.
- **Events from before modes existed** have no mode. No Mode condition matches them, not even one
  with both modes ticked.
- **Keep footage.** A `keep_footage` rule on an Away filter keeps the footage of the events that
  started in Away, and keeps it after a switch to Home. How long event footage stays is the
  camera's event retention, never the mode.
- **Notifications.** A user subscribed to the filter is told about its events; each user's quiet
  hours and Pause all still apply after it. See
  [Notify only in a mode](./notifications.md#notify-only-in-a-mode).

The condition is stored as `{ "kind": "mode", "include": ["away"] }`. It names one mode or more and
leaves none out; a condition with no mode, an unknown mode or a leave-out list is refused (422).

Admins see the filters with a Mode condition under **Settings › Modes**, in **Filters that check
the mode**: a list of links to each filter's editor on Events. The list shows the public filters
and the admin's own; other users' private filters are left out, as they notify only their owner.
The mode is edited in the filter, never here.

## Set up as suggested

Under **Settings › Modes**, at the foot of **Filters that check the mode**, an admin can press
**Set up as suggested**. It makes a common Home and Away setup out of ordinary parts. It never runs
by itself: a new server, an update and a restart make nothing.

The button opens a dialog that lists what it makes:

- **Perimeter at night**, a public filter: mode Home, from 22:00 to 07:00 every day on the server's
  clock, on the cameras and zones you pick in the dialog. Bullseye does not guess the perimeter, so
  **Set up** stays off until you pick at least one camera (its whole picture) or one zone. The
  places are stored as the filter editor stores them, so the filter opens on Events with your
  cameras and zones ticked.
- **Any person**, a public filter: mode Away, a person on any camera, with a `keep_footage` rule.
  The rule marks the footage of events that start in Away with a person as event footage. By
  default event footage is kept at Max allocated within each camera's event share, so it outlives
  the continuous footage around it. **While event footage is Same as continuous, nothing is kept
  longer.** Change it under **Settings › Storage & Retention**, Retention tab (see
  [How old footage is removed](./recording/index.md#how-old-footage-is-removed)): how long event
  footage stays is set by each camera's event days or its share of the space. The dialog
  says which holds now, with the days when they are fixed. This is how Away keeps more: retention
  itself never depends on the mode.
- **Automatic autotrack**: off in Home and on in Away, only where you have not chosen yet. A choice
  you made in the **Automatic autotrack** card stays.

You are subscribed to both filters, at your level's channels in your own settings, as **Notify me**
would do it. No other user is subscribed; each can subscribe on Events. **Set up** spins until
Bullseye answers; the dialog closes once it is done, and the two filters appear in the list. A
refusal keeps the dialog open and marks **Set up**, with the reason on its tooltip.

**They are ordinary filters.** Rename them, change their hours, cameras, zones or rules on Events
like any other filter. **To undo the setup, delete the two filters** (and set the Automatic
autotrack card back to **As usual** if you want). Bullseye stores no flag of its own.

**Pressing it again makes nothing twice.** Bullseye finds the earlier filters by their conditions
alone, never by name: a public filter whose mode is exactly Home, with a time condition, that
notifies someone; and a public filter whose mode is exactly Away, with the person label, that
notifies someone. Renaming them, or editing their places, hours and rules, does not hide them.
Once both are there the button gives way to a line that says so. If you deleted one, the button
makes only that one, and asks for the perimeter only when Perimeter at night is the one missing. If
a public filter of that name is already there and is something else, the new one is named with a
number, such as "Any person (2)".

**The notification matrix is not changed.** Its rows under **Settings › Notifications** notify in
every mode until each user turns them off. A line under the button says so.

Making the filters writes **Changed a filter** to the audit log for each, and setting automatic
autotrack writes **Changed settings** for each mode it set.

**Retired: a mode's disabled alert rules.** Older releases stored `alerts.disabled_rules`, a list
of alert rules a mode switched off. Alert rules became filters, so the list named nothing. A stored
value is now ignored, and a save that names it is refused.

## Which mode is active

- **No schedule:** Home all week. A new server has no schedule, so nothing changes until an admin
  sets one.
- **The weekly schedule:** one mode for each hour of the week, Monday 00:00 first. The hours are
  read on the server's clock, in the time zone under **Settings › System › Time** (`time.zone`).
  Bullseye checks the schedule at the start of each hour on that clock.
- **A switch by hand:** it holds for one of two lengths:
  - **Until the schedule changes:** the switch ends at the next hour where the schedule moves
    from one mode to the other, and the schedule decides again from then. It ends there even
    when the schedule moves to the mode you switched to. With no schedule, or one that never
    changes, it holds until someone changes it.
  - **Until I change it:** it holds until the next switch, or until someone goes back to the
    schedule.

**The time of a switch is the server's own.** Bullseye stamps the time when it receives the
switch; a client cannot set it.

**A saved schedule applies to a switch already made.** Bullseye works out where the switch ends
from the time it was made, using the new schedule. If the new schedule changes mode between the
switch and now, the switch ends at once.

**Daylight saving.** On the night the clocks go back, the repeated hour reads the same schedule
hour twice, and a switch neither ends nor comes back in it. On the night the clocks go forward,
the skipped hour's schedule hour is not read.

**A new time zone.** The schedule is read on the new clock from then on. If that moves the end of
a switch but the mode and its reason stay the same, nothing is logged.

**A restart** keeps the schedule and the switch. If the mode changed while the server was
stopped (the schedule changed mode, or a switch's hold ended), Bullseye logs that once as it
starts, "while Bullseye was stopped". Otherwise a restart logs nothing.

**The server's clock set back.** A switch that then lies in the future is taken as made now, so
it keeps holding and nothing false is logged.

## Who may switch

- **Switching** (Home or Away, or back to the schedule) needs the **Switch the mode** permission.
  Admins have it. View only and Live only users do not, and are refused with 403.
- **Editing the schedule** and a mode's values (Automatic autotrack) is for admins only.
- **Reading the mode** is open to every signed-in user.
- **A mode token** may read the mode, switch it and go back to the schedule, and nothing
  else. Admins alone make and revoke tokens. See
  [Switching from other systems](#switching-from-other-systems).

## Switching from other systems

A home automation, a script or any other outside system can switch the mode with a **mode
token**: for example to Away when everyone has left, and back to the schedule when someone comes
home.

**Make a token.** Under **Settings › Modes**, in **Automation tokens**, an admin presses
**New token**, names it after what will use it and presses **Create**. The next dialog
shows the token once, with **Copy** and the three addresses it may call. Copy it then: Bullseye
keeps only a hash of it (SHA-256) and cannot show it again. If it is lost, revoke it and make a
new one. A new token starts with `bse_`; one made by an earlier version has no such start and goes on
working. The card lists each token with when it was made, by which admin, and when it was last used
(written at most once a minute).

**What a mode token can do.** It reads the mode and switches it, and nothing else:

| Method and path | What |
| --- | --- |
| `GET /api/v1/modes` | The active mode, as for a signed-in user |
| `PUT /api/v1/modes/active` | Switch: `{ "mode": "away", "hold": "indefinite" }`, or `"hold": "schedule"` |
| `DELETE /api/v1/modes/active` | Back to the schedule |

Send it in the `Authorization` header as `Bearer` and the token, and send a body with
`Content-Type: application/json` (without it the switch is refused, 415). The token also reads and
switches the mode in the [API for programs](./api.md#the-mode), which a new program should use. Every
address outside these three and that API refuses a request that carries a token, with 401, even with
a signed-in session beside it: a mode token cannot see cameras, footage, events, users or settings,
and cannot change anything but the mode. Such a refusal writes **Access refused** to the audit log,
one row per address and route within a minute, with a count.

The answer is the one a signed-in user gets, except that a token is not told who switched the mode:
`manual.by` is always `null` for it. A token that was not given the right a request needs is refused
with 403, and `right` in the answer names what is missing: `see_mode` or `switch_mode`. A token made
under **Settings › Modes** has both.

**Which hold.** A presence automation usually wants `"indefinite"`: the switch then holds until
the automation switches again or goes back to the schedule. With `"schedule"` the next hour where
the schedule changes mode ends it.

**An example.** With `curl`, where `https://bullseye.example:8443` stands for your server's
address and `<token>` for the token:

```sh
# Switch to Away until switched again
curl -X PUT https://bullseye.example:8443/api/v1/modes/active \
  -H "Authorization: Bearer <token>" \
  -H "Content-Type: application/json" \
  -d '{"mode": "away", "hold": "indefinite"}'

# Back to the schedule
curl -X DELETE https://bullseye.example:8443/api/v1/modes/active \
  -H "Authorization: Bearer <token>"
```

An automation sends the first when everyone has left and the second when someone is home again.
The caller must trust Bullseye's certificate: see
[HTTPS and the certificate](./installation.md#https-and-the-certificate).

**What is logged.** A switch by a token is logged like any other, naming the token: "Away,
switched by Door keypad, until changed." The audit row **Switched the mode** names the token
and the address it came from, and so does **Access refused** when a token that works is refused for
want of a right. **Last used** counts only requests that were let in. The token itself is never
logged, stored or shown again.

**Revoke.** **Revoke** on a token's row asks first, then revokes it. The next request with it is
refused (401); one already being answered finishes. Deleting an admin revokes every token they
made, and the audit log says so; so does making them something less than an admin. Disabling an
admin revokes nothing: their tokens are refused (401) while they are disabled, and work again once
they are enabled. A revoked token leaves the list, but Bullseye keeps its row (name, maker, dates,
never the secret) for the audit, and its name can be used again.

**Wrong tokens.** A wrong or revoked token is refused with 401 and written to the audit log.
Wrong tokens are counted per address (an IPv6 address by its /64), with the rules of sign-in but
in a count of their own, so they never slow down a sign-in. After five, the address waits 30
seconds, then twice as long after each further wrong token, up to 15 minutes. Every token is still
checked first, wait or not: a right one is let in at once, whatever else comes from its address,
and a wrong one sent during the wait answers 429 with `Retry-After` instead of 401 and is not
counted again. A token that works but lacks a right, or whose maker is disabled, is no wrong token
and is not counted. The server log says each kind of refusal once a minute per address, or per token
when it is known.

### Access tokens

A mode token is one kind of **access token**: one with the rights to see the mode and to switch it, and
no end. Through the API an admin can also make a token with fewer rights, and one that expires.

| Right | What it allows |
| --- | --- |
| `see_mode` | Read the mode |
| `switch_mode` | Switch the mode, and go back to the schedule |
| `read`, `images`, `names` | Cameras and events, pictures from the recordings, and the names of people and the number plates, in the [API for programs](./api.md#rights) |

`images` and `names` need `read` too, and `switch_mode` needs `see_mode`.

- **It works for 30 days, 365 days or with no end.** `expiresInDays` is `30`, `365` or `null`, and must be
  sent. An expired token is refused (401) and stays in the list until it is revoked; given more time, it
  works again.
- **Bullseye warns 14 days before a token expires**, with an **Access token expiring** event that names the
  token and the day. Admins alone see it, under **Logs › Events** and **System › Health**, and get a
  [notification](./notifications.md#the-defaults). It is over when the token gets more time, is revoked, is
  replaced or has expired.
- **Its rights and cameras never change.** Replace it instead: the new token has a key of its own, and
  the old one stops at once (`"oldStops": "now"`) or in 24 hours (`"in24Hours"`), so there is time to give
  the new key to the program. An old token that would expire sooner still does. While both are listed,
  the old one's name ends in "(old)". Bullseye does not warn before a replaced token stops, unless you give
  that token another end: then it counts as replaced no more.
- **It stops with its admin.** While the admin who made it is disabled, a token is refused (401), and it works
  again once they are enabled. Deleting the admin, or making them something less than an admin, revokes
  it. A token that replaces another belongs to the admin who replaced it.

The addresses are under [The API](#the-api).

## What is logged

Each time the active mode or its reason changes, Bullseye writes a **Mode changed** event under
**Logs › Events** (group Server, severity information). Everyone can see these events. The text
says which mode, and why:

| Why | Example |
| --- | --- |
| The schedule changed mode | Away, by the schedule. |
| A switch until the schedule changes | Away, switched by Person A, until 18:00. |
| A switch until someone changes it | Away, switched by Person A, until changed. |
| A switch with no scheduled change ahead | Away, switched by Person A. |
| A switch by a mode token | Away, switched by Door keypad, until changed. |
| A switch ended at its hour | Home, the hold ended at 18:00. |
| Someone went back to the schedule | Home, by the schedule, after Person A went back to it. |
| The mode changed while the server was stopped | Away, by the schedule, while Bullseye was stopped. |

Each switch, and each return to the schedule, also writes an audit row, **Switched the mode**.
Saving the schedule, and making, extending, replacing or revoking a token, writes **Changed settings**.

**Mode changed** is also a row under **Settings › Notifications**, off for everyone until they
turn it on. See [Notifications](./notifications.md).

## The API

| Method and path | Who | What |
| --- | --- | --- |
| `GET /api/v1/modes` | any signed-in user, or a mode token | The active mode and why, the modes, the schedule, the switch while it decides the mode, and the next scheduled change |
| `PUT /api/v1/modes/active` | Switch the mode, or a mode token | `{ "mode": "away", "hold": "schedule" }` or `"indefinite"`. A body that names a time is refused (400). |
| `DELETE /api/v1/modes/active` | Switch the mode, or a mode token | Back to the schedule |
| `PUT /api/v1/modes/schedule` | admins | `{ "hours": [168 mode ids] }`, or `null` for no schedule. An unknown mode is refused (422). |
| `GET /api/v1/settings/modes/{modeId}` | admins | A mode's own values: `{ "mode": "home", "values": { "autotrack.enabled": false } }`. A value the mode does not set is left out. An unknown mode is 404. |
| `PUT /api/v1/settings/modes/{modeId}` | admins | `{ "values": { "autotrack.enabled": true } }` replaces the mode's values; a value left out is no longer set in the mode. Only `autotrack.enabled` varies by mode: any other setting, or a value that is not `true` or `false`, is refused (422). |
| `GET /api/v1/modes/tokens` | admins | `{ "items": [{ "id", "name", "createdBy", "created", "lastUsed" }] }`, the live tokens, never a secret |
| `POST /api/v1/modes/tokens` | admins | `{ "name": "Door keypad" }` makes a token (201) and answers `{ "token", "secret" }`, the one answer that holds the secret. An empty, long (over 60 characters) or taken name is refused (422). |
| `DELETE /api/v1/modes/tokens/{tokenId}` | admins | Revokes the token (204); 404 for none or one already revoked |
| `GET /api/v1/access-tokens` | admins | Every token that is not revoked, mode tokens too: `{ "items": [{ "id", "name", "rights", "cameras", "createdBy", "created", "expires", "lastUsed", "replacedBy", "refused" }] }`, never a key. `refused` is the last right it asked for and does not have, since the server started. |
| `POST /api/v1/access-tokens` | admins | `{ "name": "Hallway tablet", "rights": ["see_mode"], "cameras": null, "expiresInDays": 365 }` makes a token (201) and answers `{ "token", "key" }`, the one answer that holds the key. `cameras` is for `read`: a list of camera ids, or `null` for all cameras, later ones too. A value that cannot be taken is refused (422); `cameras` or `expiresInDays` left out is 400. |
| `PUT /api/v1/access-tokens/{tokenId}/expiry` | admins | `{ "expiresInDays": 30 }` from now, or `null` for no end. 404 for none or a revoked one. |
| `POST /api/v1/access-tokens/{tokenId}/replacement` | admins | The body of a new token, and `"oldStops": "now"` or `"in24Hours"`. Answers as for a new one (201). |
| `DELETE /api/v1/access-tokens/{tokenId}` | admins | Revokes the token (204); 404 for none or one already revoked |
| `GET /api/v1/access-tokens/openapi.json` | admins | The [API for programs](./api.md) as an OpenAPI document |
| `POST /api/v1/modes/suggested` | admins | Set up as suggested: `{ "whole": ["yard"], "zoned": { "gate": ["zone-id"] } }`, the perimeter's cameras on their whole picture and cameras in some of their zones. Answers `{ "filterIds": [perimeter, anyPerson], "already": false }`, or `"already": true` with the filters there and nothing made. Nothing picked while Perimeter at night is to be made, an unknown camera, or a zone of another camera is refused (422). |

The reason is one of `schedule`, `manual_until` (with `until`), `manual_held` and
`manual_no_scheduled_change`.
