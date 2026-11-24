---
title: Logs
---

# Logs

**Logs** (at the bottom of the menu) has two tabs: **Events**, what happened, and **Audit**, who
did what. Both are kept in `logs.sqlite` in the data volume, apart from the settings database.

This page is about these two logs in the app. The container's own log, for troubleshooting, is
described under [Logging](./troubleshooting/logging.md).

## Events

Every event the server makes, newest first: a camera's alarms and analytics, its status reports,
and the server's own events (a camera offline, the recorder not answering, a storage problem, a
change of mode). You see the events of the cameras you may watch, and the server events everyone
sees: the recorder not answering, Bullseye having been down, and **Mode changed**.

**Mode changed** says which mode is now active and why: "Away, switched by Anna, until 18:00",
"Home, by the schedule" or "Home, the hold ended at 18:00". It is written only when the mode or its
reason changes. See [Home and Away](./modes.md#what-is-logged).

Each row has the time (in the server's time zone and formats; see [Time](./camera-time.md)), the
camera, the event's name and its severity: information, warning or error. An event that lasts, such
as Camera offline, says until when.

### Filtering

The filter column (a **Filters** button on a phone) narrows the list:

- **Search the log:** text in the events.
- **Cameras:** which cameras' events to show.
- **Event type:** a tree of groups, **Camera**, **Camera status** and **Server**, with their kinds
  under them. Tick a whole group or single kinds. A kind is filtered under its own source: a camera
  alarm and a camera analytics event of the same name are never mixed. With nothing ticked the
  list is empty until you tick a type again.
- **Severity:** information, warning, error.
- **Time:** any time, today, the last 24 hours, the last 7 days, or a custom range.

Which events a camera sends, and how to switch a type off, is under
[Camera events](./camera-events.md).

## The audit log

**For admins only.** One row per action, with the time, who did it, the action, what it was done to,
and the outcome: **Done** or **Refused**. Refusals from one place within a minute are one row with a
count. It is filtered by **Action**, **Outcome** and time.

What is recorded:

| Area | Actions |
| --- | --- |
| Signing in | Signed in, Sign-in refused, Signed out, Password changed |
| Video | Watched live, Watched a recording, Downloaded a clip, Downloaded a case |
| Share links | Created, Revoked, Opened (once an hour per device), Refused |
| Users | Created, Changed (which fields, never the values), Deleted, Sent an invitation, Accepted an invitation |
| Settings and cameras | Changed settings, Added a camera, Changed a camera, Removed a camera, Replaced recorder settings, Changed the mail server |
| Access | Access refused (also a Home Assistant mode token sent anywhere but the mode, or one that is wrong or revoked) |
| Modes | Switched the mode (to Home or Away, or back to the schedule; by a user or a mode token, by its name), Changed settings (a mode token made or revoked) |

No row holds a password, a camera login, an invite, a share link's token or a mode token.

## How long they are kept

Under **Settings › System › Logs**:

| Setting | Default | Range |
| --- | --- | --- |
| **Keep events for** (`logs.event_days`) | 90 days | 7 to 3650 days |
| **Keep the audit log for** (`logs.audit_days`) | 365 days | 30 to 3650 days |

Older rows are deleted once a day. The event log also keeps at most 500,000 events and the audit
log 2,000,000 rows; past that, the oldest go first.

One exception: an event that keeps footage (an [Alert](./camera-events.md#detect-and-alert)) stays
in the log as long as its footage is kept for it, even past **Keep events for** and the row limit.

**If `logs.sqlite` is lost**, Bullseye makes a new, empty one and goes on; one it cannot open is
moved aside as `logs.sqlite.unusable-<milliseconds>`. Either way the event history and the audit
log are gone, and so is the longer keeping of event footage, which follows the events in it.
