---
title: Camera and recording health
---

Bullseye watches every stream of every camera and tells you when a camera stops recording what it
should. This page explains when a stream counts as working, what the problems are, how long Bullseye
waits before it calls something a problem, and where the problems are kept.

## When a stream counts as working

A stream counts as working only while **video actually arrives**. A camera that accepts the
connection but sends no picture is not working, even if it keeps reconnecting every few seconds.

A camera with two streams is judged on both: the **main stream** (full quality) and the **sub
stream** (lower quality, used for the live grid and for detection). Bullseye only looks at the
streams the camera is set to use. A camera whose recording is set to **Never** raises nothing.

## Down and flapping

- **Down:** a stream that has sent no video for **30 seconds**. Change this under **Settings ›
  Notifications › Camera health › Stream counts as down after**, from 10 seconds to an hour, for all cameras or for
  one camera.
- **Flapping:** a stream whose connection has dropped **3 times within 10 minutes**, even if some
  video got through each time.

## The problems

A camera has **one problem at a time**: the widest one that fits.

| Problem | When | Severity |
|---|---|---|
| **Camera offline** | Every stream of the camera is down. | Error |
| **Not recording** | Every recorded stream is down, though another stream still sends video. | Error |
| **Recording in low quality only** | The main stream is down or flapping, and the sub stream carries the recording. | Warning |
| **Stream down** | A stream that is not recorded (for example the one detection reads) is down. | Warning |
| **Stream keeps dropping** | A stream is flapping, without being down. | Warning |

Beside these, a camera that records always can have **Recording gaps** (warning): more than
`health.lost_minutes_per_hour` minutes (2 by default) of its expected recording are missing within
the last hour. See below.

A short dip does not turn one problem into another. A wider problem takes over only when it has
lasted a full minute; until then the camera keeps the problem it had.

## A problem that comes and goes

A stream that drops every few seconds is **one problem**, not one problem per drop:

- When a problem clears, Bullseye waits **5 minutes** before it calls it over.
- If it comes back within those 5 minutes, it is the same problem, counted once more.
- Once it stays clear for 5 minutes, it ends at the moment it cleared, so its length is exact.

While it waits, the problem leaves the health indicator, and **Events** shows it as ended where it
cleared (a page already open catches up when the problem is finally over). It shows again if it
comes back.

## Updates and restarts are not drops

When Bullseye is updated or restarted, its streams reconnect. This is not counted as a problem:

- Every stream gets a fresh 30 seconds to send video again.
- A problem that was already open stays open until video really arrives. A restart never makes a
  dead camera look as if it came back.

## Problems are kept

Every problem is kept as a **server event** in **Events**, with its start, its end, how many times
it came back and how many seconds of recorded video were lost while it lasted. Lost time is counted
from when the problem opens, that is after the down delay: the first 30 seconds of a gap are not in
it. The health indicator
in the top bar lists the problems that hold now. Other things the health indicator reports (a camera
the recorder has nothing of, a camera clock that drifts, a refused setting) are kept as server
events too, from when they appear until they are gone.

On a phone, and on a narrow tablet from 600 to 767 px wide, the health indicator is a dot and a
warning icon without words; a tap on it shows the details. From 768 px it says the problem in
words beside the dot.

## System › Health

Admins see the problems at the top of the **System** page, in two parts.

**Active problems** lists every server event that is still open, newest first: camera problems,
the recorder not answering, a storage problem, and the other things the health indicator reports.
An access token that expires within 14 days is listed too, as information; the indicator does not show it.
Each row shows its severity, the camera (or **Server**), what is wrong, how long it has lasted
and, for a camera problem, how many times it dropped and how much recorded video it lost so far.
The list reads itself again every 15 seconds. Left out:

- a problem that has cleared and is waiting out its 5 minutes (see above): it is over unless it
  comes back;
- a recorder outage that was already told when it started;
- a problem of a camera that has been deleted.

**History** lists the server's events, open and over, with their start, end, length, drops and
lost video. Filter it by camera, by problem, by severity (errors or warnings) and by the last 24
hours, 7 days or 30 days. On a phone each event is one row with the same facts. It shows the latest
5 events; **Load more** shows the next 5 and goes away once every event in the time is shown.
Changing a filter or the time goes back to the latest 5.

A camera whose clock runs at the wrong rate is not a problem, because Bullseye corrects its
timestamps itself. It is logged once per camera and stream, as an information entry such as
"Gate, main stream: its clock runs at 1.01× real time; Bullseye corrects the timestamps.", when the
correction is first applied. A reconnect or a restart logs nothing new. Only a rate that moves by
2 % or more from the last entry, or a switch to stamping the frames by their arrival, logs one more.
These entries have no length, are never in **Events**, and History leaves them out unless you
choose their kind (**Camera clock rate corrected**) in the problem filter. The camera's alerts on
**Devices** show the correction while it lasts, and **Logs** keeps every entry. An entry that was
still open from an earlier version ends where it began when the server is updated.

Cameras that went down together are listed as the group and as each camera's own problem, each a
row of its own.

### Dismissing a warning

A warning you have dealt with (a camera stream you know is flaky, a camera clock you cannot fix
now) can be dismissed with **Dismiss**:

- It leaves the active list and the health indicator in the top bar at once. It stays in
  **History** and in **Events**; the server keeps who dismissed it and when.
- It stays dismissed while it is the same problem, also when it clears and comes back within 5
  minutes, since that is still one problem.
- Once it is over, a new problem of the same kind is a new event, and it shows again.
- If the same problem grows into an **error** (a stream that was not recorded becomes the only
  recorded one), it shows again: an error cannot be dismissed. The dismissal is gone for good
  then: if the problem drops back to a warning, it still shows, and you can dismiss it again.
- Dismissing tells no one and changes no notice. The problem's notice was already sent when it
  opened, and its recovery notice still goes out when it is over.

Only admins can dismiss, and only a warning. An error stays until it is over.

## Recording gaps

Once a minute Bullseye checks the footage of each camera that records **always**. When more than
`health.lost_minutes_per_hour` minutes of the last hour have no footage of a recorded stream, it opens
**Recording gaps** and tells it at once (gaps are never grouped). It ends like any problem: once the
missing minutes in the hour fall below the limit and stay so for 5 minutes, it is over, dated where
it cleared.

The hour is shortened to what could be expected of the camera. It starts no earlier than:

- when the camera was added;
- when its recording mode or recorded streams last changed (as Bullseye saw it, checking once a
  minute);
- when the recorder last started (an update or a restart);
- when the camera's last problem that counted lost video ended.

So a camera switched to always 20 minutes ago is measured over those 20 minutes, not the hour.

It is not raised:

- for a camera that records on events (gaps between events are normal) or not at all; a gaps problem
  that was open ends without a recovery notice when the camera is set so, or deleted;
- while the camera has a problem open that already counts the lost video: offline, its recorded
  stream down, a recorded stream dropping, or low quality only. A stream that is not recorded being
  down or dropping holds nothing back.

When that last problem ended is read from the event log, so a restart of Bullseye
does not count video another problem already counted.

The footage being written at this moment is counted as recorded.

## A camera's health strip

A camera's panel shows, on its **Overview**, a bar of the camera's **last 24 hours**; **7 days** and
**30 days** use the same bar. It starts when the camera was added, if that was later. For a camera
that records always it starts at its oldest footage still kept: footage that retention removed was
recorded, not lost. Where the main stream's footage was removed sooner than the sub stream's
(tiered retention), the older stretch is not low quality only. Each stretch
of the bar is one of:

| Stretch | When |
|---|---|
| **Recording** | Footage was recorded. For a camera that records on events, **Streams working**: nothing was wrong, whether or not it recorded. |
| **Low quality only** | Only the sub stream was recorded where the main stream should have been. |
| **Down** | The camera was offline, or its recorded stream was down. A stream that is not recorded (one only detection reads) being down is not shown here. |
| **Keeps dropping** | A stream kept dropping its connection. |
| **No footage** | A camera that records always recorded nothing. |

Point at a stretch, tap it or move to it with Tab to read what it was, from when to when, and how
long. Stretches too short to see on the bar (under 1/59 of the range; the bar never shows more than 120 stretches) are shown together as
**Several states**, which lists how long the camera spent in each; the figures under the bar are
always exact. Down and keeps dropping come from the camera's problems (see above); low quality only and no
footage come from the footage itself, so they show where footage is missing for any reason.

Under the bar:

- **Availability**: how much of the time the camera did what it should. The whole range is judged
  by the camera's recording setting as it is now (a camera switched from events to always yesterday
  is judged as always for the whole week). For a camera that records always, the share of the time
  with footage of a recorded stream (low quality only still counts), from when it was added or from
  its oldest footage still kept. For one that records on events, the gaps between events are normal:
  the share of the time it was not offline and its recorded stream was not down, so it could have
  recorded. A camera set to record nothing reads **Not recorded**.
- **Stream drops**: how many times its problems began, each problem counting every time it came
  back.
- **Footage lost**: for a camera that records always, the minutes with no footage; for one that
  records on events, the minutes its recorded stream sent nothing while a problem was open.

The footage being written at this moment is in no list until its part is finished, a few seconds
later; the strip counts it as recorded up to now.

Anyone who may watch the camera live sees its strip.

## Low quality only on the timeline

On the timeline, a stretch where only the sub stream has footage is drawn thinner and softer, and says **Low quality only** when you point at it. A camera set
to record only its sub stream has no such stretch: what it records is all it should. This holds on
the grid's timeline too, where all the cameras share one track.

## Cameras down together

When **2 or more cameras** go down within **60 seconds** of each other (counted from their last
frames), the cause is most likely the network between the server and the cameras: a switch, a
cable, a PoE budget. Bullseye then opens one **Cameras down together** problem for the server, an
error, with one notice: "3 cameras lost their streams at once". The cameras' own offline problems
still open and are kept, but none of them is told on its own:

- A camera that goes down while the group is open joins it.
- A camera that stays online but loses a stream in the same blip (its main stream down, recording low
  quality only, or a stream that keeps dropping) is folded into the group too, when its problem began
  within 60 seconds of the group's start. It is told on its own only if it still holds when the group
  clears. A stream problem that begins later in a long outage is its own, and told as usual.
- The group clears once fewer than 2 of its cameras are still down. A camera of it still down then
  is not the network any more: it is told on its own at once, as **Camera offline**.
- The group ends where it cleared once it has stayed clear for **5 minutes**, like a camera's
  problem. If cameras of it go down together again sooner, it is the same group, counted once more:
  a network that keeps failing for an hour is one notice when it starts and one when it is over.
  Other cameras going down together meanwhile are another outage, a group of their own.
- Its end, "2 cameras are back", counts and names only the cameras that came back, with what each
  lost: "Gate lost 1 h 28 min, Yard lost 4 min."

On a server with few cameras, half of the cameras is enough, but never fewer than 2. An update or a
restart of Bullseye is never a group: no group opens in the first 5 minutes after Bullseye starts,
nor in the first minute after the recorder restarts, and only a stream that had video since the
recorder last started can count towards one. After a restart of the recorder, a camera with a
problem is not judged until its video comes back, or until it has been dark for the down delay and
the group window together (90 seconds): its problems stay as they were, so a dark spell that ends
with the restart tells nothing, and a camera that never comes back is never told as back.

## AI modules

The health indicator also watches the detector and each AI module (**System**, **AI load** shows
their figures). Each problem names its module, as a camera's problem names its camera: two modules
in trouble are two problems, such as **Licence plates: An AI module is stuck** and **Face
recognition: An AI module works far over its usual load**, each kept as its own server event.

| Problem | When | Severity |
|---|---|---|
| **An AI module is stuck** | A job of the module outlived its time limit and has not come back. The module takes no more work until the AI service restarts; detection and recording go on. | Error |
| **An AI module works far over its usual load** | Its live load of the last 10 minutes, and of the last 5, is more than 3 times its usual: the 95th percentile of the day before, with at least half that day measured, and above a tenth of one core. It ends once its last 5 minutes are under 2 times the usual. | Warning |

Only live work is judged against the usual. Work on old footage that someone or Bullseye asked
for, a re-analysis an administrator started, the catch-up, or a measurement of what a module could
read, is left out of both the last minutes and the usual. A long re-index therefore raises no
problem, and a day of catch-up does not make a later burst of live work look usual. That work is
still shown, as **On old footage** in the module's row of **AI load**. Load measured before this
was counted apart is read as live.

## When the server itself stalls

Bullseye learns that a stream has video by asking the recorder every 5 seconds how many frames each
stream has received. A stream is down only when those counts stop rising in the recorder's reports.
If the server is too busy to ask for a while (another heavy program on the same machine, a slow
disk), nothing new is known, and not knowing is not the same as no video. The recorder keeps
recording all along.

- A report counts as fresh for **15 seconds**: the 5 seconds between questions, plus the 10 seconds
  one question may take before Bullseye gives up on it. While the newest report is older than that,
  no camera is judged: nothing opens, clears, joins a group or is told. A problem that was already
  open keeps counting the footage it loses. The log says "no fresh status from the recorder" once
  when this starts, and once more when a fresh report is read and cameras are judged again.
- When two reports are further apart than 15 seconds, only 5 seconds of the gap count towards a
  stream's silence. A camera whose video really stopped during the stall still goes down, just that
  much later.
- If health checks themselves run more than 15 seconds apart, the log says so once ("The health pass
  ran late"), and once more when they are back on time. Cameras are still judged, but only on the
  newest report.
- A stall is never a camera's problem and never "the network". It sends no Camera offline notice,
  no notice that cameras are back and no Cameras down together notice. Up to a minute, it shows only
  in the log.
- A stall that lasts longer than a minute raises one recorder problem for the server, never one for
  each camera: "The recorder has given no fresh status for over a minute". Like any recorder problem,
  it notifies admins. The minute is counted only while health checks run on time, so a server that
  froze as a whole and has just woken first gets a fresh report. From then on, lost footage stops
  being counted, as during any recorder outage. When fresh reports come back, the problem ends, and
  each camera gets a fresh delay before it can count as offline.

## Who is told

A problem is told **once**, when it has lasted a full minute more (the group window) and no group
of cameras formed around it. With the defaults, a camera offline notice goes out about 90 seconds
after its last frame. It comes back and goes again within 5 minutes as often as it likes: that is
the same problem, and nobody is told again. A recovery is pushed by default only for a camera back
from offline and for cameras back together; the others are in Events and the health panel. A
recovery that is told arrives 5 minutes after the camera came back: "Gate is recording again", with how long it lasted, how
much of its recording was lost and, if it dropped more than once, how many times.

| Notice | Admins | Everyone else |
|---|---|---|
| Camera offline | push and e-mail | push |
| Camera back online | push | off |
| Camera stream down | push and e-mail | off |
| Cameras down together, and when they are back | push and e-mail, and push | through Camera offline |
| Camera stream keeps dropping, Recording has gaps | push | off |
| Recording low quality only (the sub stream is still recorded, without the main stream's detail) | off | off |
| A camera's own "over" notice for a stream down, keeps dropping, low quality only or gaps | off | off |

A server made before these defaults had its admins pushed low quality only and every "over" notice.
Once, at the first start of this version, an admin's subscription to one of those is removed when it is
still exactly as it was made (push only, never changed); one you changed is yours and stays. Turn any
of them back on under **Events › Notifications**.

Each of them is a row you can switch on or off for yourself under **Events › Notifications**.
Everyone else can turn on the notices about the cameras they may watch. The Cameras down together
rows are listed for admins only. Anyone who gets **Camera offline** and would not get a group's
notice by its own row (everyone but admins, and an admin who turned that row off) is told of the
group through Camera offline, when they may see at least one of its cameras:

- at its start, or as the first camera they may see joins it;
- at its end, when one of the cameras they may see came back.

Their notice names only those cameras: "Gate lost its stream", "Gate is back".

These group notices through Camera offline need a server whose notices run on subscriptions, as
they do once it has moved from the old notification matrix. On a server still on that matrix, cameras
in a group send no Camera offline notice of their own.

No recovery is told for a problem that was never told, for one a wider problem of the same camera
took over, or for a camera that is deleted or set to record nothing. A camera's problems fold into
a group's while it holds, so only the group says they are back.

## Offline events from before

A **Camera offline** event that was already open when this version was installed stays the same
event. It is not told again, and nothing else is opened beside it. When the camera comes back, the
**Camera back online** notice goes out once. Offline events that had already ended are kept as they
were.

A camera offline that was already told before this version is not told again.

A value you set for **Camera counts as offline after** (`events.offline_after`) is kept and read
as **Stream counts as down after** (`health.stream_down_after`).

## Settings

| Setting | Default | Meaning |
|---|---|---|
| `health.stream_down_after` | 30 seconds | How long a stream may send no video before it is down. |
| `health.flap_count` | 3 | How many drops make a stream flapping. |
| `health.flap_window` | 10 minutes | The window those drops are counted in. |
| `health.merge_within` | 5 minutes | How long a problem must stay clear to be over. |
| `health.group_window` | 60 seconds | How long a wider problem must last to take over. Also how close together cameras must go down to count as going down together. |
| `health.group_count` | 2 | How many cameras going down together count as one network problem (half of all cameras when that is fewer). |
| `health.lost_minutes_per_hour` | 2 | How many minutes of recording may be missing in an hour. |

Admins set them under **Settings › Notifications › Camera health**. All of them can be set for one
camera, on its **Notifications** tab, except `health.group_count` and `health.group_window`, which
are for the whole server. Recording gaps are raised as described above.
