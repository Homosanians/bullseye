---
title: Logs
---

**Logs** (at the bottom of the menu) has two tabs: **Events**, what happened, and **Audit**, who
did what. Both are kept in `logs.sqlite` in the data volume, apart from the settings database.

This page is about these two logs in the app. The container's own log, for troubleshooting, is
described under [Logging](./troubleshooting/logging.md).

## Events

Every event the server makes, newest first: a camera's alarms and analytics, its status reports,
and the server's own events (a camera offline, the recorder not answering, a storage problem, a
change of mode). You see the events of the cameras you may watch, and the server events everyone
sees: the recorder not answering, Bullseye having been down, and **Mode changed**.

**Access token expiring** is for admins only. It opens 14 days before an [access token](./api.md#when-it-expires)
stops working, names the token and the day, and is over when the token gets more time, is revoked, is
replaced or has expired. Its severity is information.

**Mode changed** says which mode is now active and why: "Away, switched by Person A, until 18:00",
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
count. It is filtered by **Action**, **Outcome**, **Who** and time. **Who** is one user, or one access token when you
come from **Activity** of that token under **Settings › API**. For a token it also finds who made, extended, replaced or
revoked it.

What is recorded:

| Area | Actions |
| --- | --- |
| Signing in | Signed in, Sign-in refused, Signed out, Password changed |
| Video | Watched live, Watched a recording, Downloaded a clip, Downloaded a case |
| Share links | Created, Revoked, Opened (once an hour per device), Refused |
| Users | Created, Changed (which fields, never the values), Deleted, Sent an invitation, Accepted an invitation |
| Settings and cameras | Changed settings, Added a camera, Changed a camera, Removed a camera, Replaced recorder settings, Changed the mail server |
| Access | Access refused (also an access token sent to an address that takes none, one that lacks the right for what it asked, or one that is wrong, expired or revoked) |
| Modes | Switched the mode (to Home or Away, or back to the schedule; by a user or an access token, by its name) |
| Access tokens | Changed settings (one made, with its rights, how many cameras and how long it works; given another end; replaced; revoked) |
| People (Face recognition) | Enrolled, Renamed, Added or removed a sample, Put on or taken off a list, Named a group of unknown faces, Merged two people, Started deleting, Deleted |

No row holds a password, a camera login, an invite, a share link's token or an access token's key.

**How a row names a person.** A row about a person of Face recognition does not keep their name.
It keeps a reference to the person, and the name is looked up each time the row is shown, so:

- **After a person is deleted**, every row about them reads "a deleted person", and the delete's
  own rows read "a person" ("admin deleted a person of Face recognition"). The rows stay, as many
  as before: the log still shows who did what and when, but no longer who it was done to. Their
  id is not shown either.
- **After two people are merged**, the merge's row names the person kept and says "a merged
  person" for the one merged in. Older rows about the person merged in read "a deleted person",
  since that person is gone (see [Merging two people](./faces.md#merging-two-people)).
- **After a rename**, older rows show the new name too. The rename's own row says that the name
  was changed, without the old or the new one.
- **A reader who is not shown the person** (see [Who sees named people](./faces.md#who-sees-named-people))
  would read "a person" in its place, with the row itself still shown. Today only admins read the
  audit log, and they are shown every person.

Rows written by an earlier version of Bullseye keep the name they were written with.

## How long they are kept

Under **Settings › System › Logs**:

| Setting | Default | Range |
| --- | --- | --- |
| **Keep events for** (`logs.event_days`) | 90 days | 7 to 3650 days |
| **Keep the audit log for** (`logs.audit_days`) | 365 days | 30 to 3650 days |

Older rows are deleted once a day. The event log also keeps at most 500,000 events and the audit
log 2,000,000 rows; past that, the oldest go first. The audit log's old rows go a batch at a
time, so new rows are still written while a large purge runs.

One exception: an event that keeps footage (an [Alert](./camera-events.md#detect-and-alert)) stays
in the log as long as its footage is kept for it, even past **Keep events for** and the row limit.
Under Automatic retention with event footage Max allocated and no age limit (the defaults), no age bounds that footage, so
its events follow **Keep events for**: past it, their footage is kept as continuous footage.

**If `logs.sqlite` is lost**, Bullseye makes a new, empty one and goes on. The event history and the
audit log are gone, and so is the longer keeping of event footage, which follows the events in it.

`logs.sqlite` also holds the faces Bullseye has seen, the verdicts, the background analysis queue,
and the face splits and "not this person" marks. So Bullseye never replaces a file that is there.
It refuses one it must not use, keeps it as it is, and goes on without it:
- one a newer release wrote (it has a schema version this release does not know);
- one it cannot read (not a database, or damaged), or whose schema version is not a number;
- one whose update failed. The update is all or nothing: the file is left as it was, and the copy
  taken before it stays (see [Backups](./updating.md#backups));
- one that needs an update when the disk lacks the space for the copy before it: twice the file's size.

Then events, faces, background analysis and the audit log are off, and recording, live view and
playback go on. System, Health shows the error "Event and audit logs are off" with the reason. Nothing
is moved, renamed or deleted. To fix it, run the release that wrote the file, or stop Bullseye and
put back a copy (`logs.sqlite.v<N>.bak`) as [Going back to an earlier release](./updating.md#going-back-to-an-earlier-release)
says. To start with empty logs instead, stop Bullseye and move `logs.sqlite` (with `logs.sqlite-wal`
and `logs.sqlite-shm`) out of `/data` yourself: Bullseye makes a new one at the next start.
