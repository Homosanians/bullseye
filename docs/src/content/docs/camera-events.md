---
title: Camera events
---

A camera with ONVIF can tell the server what it sees. Bullseye takes these events, marks them on the
timeline, lists them in the [log](./logs.md), can [notify](./notifications.md) you of them, and
keeps the footage around the ones that matter longer.

## What a camera can send

A camera's events come from two sources, and Bullseye keeps them apart everywhere: in the
settings, on the timeline, in Search, in the log and in the notifications. An event of one source
is never counted as, or merged with, an event of the other, even when both have the same name.

| Source | On screen | Kinds |
| --- | --- | --- |
| The camera's basic alarms | **Camera alarms** | Motion, Tamper (covered, moved or blinded), Audio alarm, Input signal (a wired input such as a door contact) |
| The camera's own analytics | **Camera analytics** | Person, Vehicle, Face, Plate, Line crossing, Intrusion |

A camera may also send kinds of its own, beyond these. Bullseye lists them under the source they
came from, by the name the camera gives them.

The camera's **status reports** (processor load, a clock synchronisation, a restart) are recorded
too, under **Camera status** in the log. They are not alarms: they make no timeline mark, are not
in Search, and never notify.

An event that the camera never ends is ended after 10 minutes (`events.max_duration`, from 1 minute
to 2 hours).

## Detect and Alert

**Settings › Events › Event types** lists every type, grouped by source, with one box. A camera's
panel has the same table, to override the global choice for that camera.

- **Detect:** make an event of this type, a timeline mark you can search for. Off makes nothing at
  all for that type (no mark, no log row, no notification), and the video still records.

The defaults:

| Type | Detect |
| --- | --- |
| Motion | on |
| Tamper | on |
| Audio alarm | on |
| Input signal | off |
| Every camera analytics type | on |
| A camera's own kinds | on, except image too dark, scene change and object count, which are off |

**What alerts is a filter.** On the Events page, the filter **Camera alarms** holds the camera's
tamper and every camera analytics type: its **Notify me** sends them to you, and its **Keep footage**
keeps their footage, from the pre-roll before each to the post-roll after it, for the **Event
footage** days under **Settings › Storage & Retention**. It is an ordinary filter: an administrator
changes its conditions, renames it or deletes it. Plain motion is not in it, because many cameras
report motion all day; add it to Camera alarms, or make a filter of your own, to be told of it.

An installation that had other choices in the old Alert column keeps them: its Camera alarms filter holds
exactly the types that were ticked, per camera where a camera had its own.

## Where events show

- **On the timeline:** a mark for each event, outlined for camera alarms, filled for camera
  analytics and tinted for Bullseye detections. The filter button beside LIVE (on a phone, under
  the timeline's More controls) lists the same three groups as Search, each kind with how many of
  its marks the timeline shows; the group's own box shows or hides all of it, and after hiding a
  group a tick on one kind shows that kind alone. The button's number is how many kinds are
  hidden, and the (i) by the menu's title says how each group's marks are drawn.
- **In Search:** camera alarms and camera analytics, each a group of its own.
- **In the log:** a row for each event; see [Logs](./logs.md).
- **In Notifications:** a row for each alarm and analytics kind, in two groups.

## How events reach the server

The camera panel's **Overview** has an **Events** card: how the camera's events arrive, and when
the last one came.

Bullseye asks each camera for its events in one of two ways:

- **PullPoint**, first: the server asks the camera for new events, again and again. The camera
  needs nothing from the server. The card says **Receiving by PullPoint**.
- **Basic Notification**, when a camera refuses PullPoint: the camera sends each event to the
  server itself. The card says **Receiving by notification**.

**Basic Notification needs the camera to reach the server over plain HTTP**, on the server's HTTP
port (`BULLSEYE_HTTP_PORT`, 8080). The server tells the camera to send to its own address on the
way to the camera, and that port. This is the only thing the server answers over plain HTTP:
everything else there is sent to HTTPS, unless
[plain HTTP](./installation.md#plain-http-on-the-local-network) is on.

- **With host networking** (`network_mode: host`; see
  [Installation › Cameras](./installation.md#cameras)), the server's address is the machine's, and
  this works.
- **On Docker's own (bridge) network**, the server's address is the container's, which the camera
  cannot reach, and publishing the HTTP port does not change that. Use host networking for such a
  camera.
- **Behind a reverse proxy** (`BULLSEYE_PROXY=1`), Basic Notification is not offered: the plain
  port serves the proxy alone.

When Basic Notification cannot work, the card says why, in one of these lines:

- "This camera has no PullPoint, and Basic Notification needs the server reachable from the camera":
  the server has no address on the camera's network, or the camera's first notification did not
  come in time. Usually the bridge network; use host networking. Above it the card says
  **Can't check for events**, never that the camera sends none.
- "This camera has no PullPoint, and Basic Notification is not offered behind a reverse proxy".
- "This camera has no PullPoint, and Basic Notification needs the server to listen on HTTP": the
  server takes nothing over plain HTTP.

Until the server has heard from the camera, the card says **Checking for events…** and refreshes
itself. It goes on saying so while the camera does not answer, with the reason under it. It never
says the camera sends no events before the camera has confirmed it.

When the server itself cannot check a camera, the card says **Can't check for events**, with the
reason under it:

- "The camera's login cannot be opened. Give it again in the camera's settings." The camera
  panel also offers **Replace login**.
- "This server takes events from a limited number of cameras, and this one is beyond it."
- "This camera has no PullPoint, and Basic Notification needs the server reachable from the
  camera": the camera has events, but cannot reach the server to send them (see above).

A camera whose events worked and then fail for 5 minutes raises the `camera-events-failing` alert
in the health indicator. Meanwhile the card says **Reconnecting…**, and the server keeps trying.

The server renews each camera's subscription every 30 seconds (a Basic Notification one every
minute), and the camera says how long the subscription lives (at most the 2 minutes the server asks
for). When a reply does not say, the server keeps the life the camera last gave. A renewal the
camera does not answer is no failure: the server keeps the subscription, keeps pulling events while
the camera answers the pulls, and tries the renewal again at the next turn. The last try comes early
enough to land before the subscription ends, even when the camera holds a pull as long as it may. It
makes a new subscription only when the subscription's life runs out without an answered renewal,
when the camera refuses a renewal (it no longer knows the subscription, say), or when a pull goes
unanswered. So a camera that misses a renewal now and then keeps its events, and its card does not
say **Reconnecting…**.

Because a missed renewal is waited out, a camera that stops answering altogether is marked failing
up to about 30 seconds later than if the first missed renewal counted: within about 45 seconds (one
renewal of 15 seconds, then a pull's limit of 30 seconds). The alert follows 5 minutes after that.
The log says why the events failed and why each later try failed again, with the step (connecting,
subscribing, renewing or pulling) and the camera's fault code when it gave one.

### "This camera sends no events"

The camera offers no events service, or none Bullseye can take. A camera added by its stream
addresses, without ONVIF, always says this. The server looks again from time to time.

To see which events a camera says it sends, and what it does send, run the camera probe's
`events` mode (see [The camera probe](./cameras/discovery.md#the-camera-probe)):

```bash
dotnet run --project tools/CameraProbe -- events 192.0.2.10
```

It lists the topics the camera announces, listens for about half a minute, and prints the topic
paths and item names it saw: never a value, an address or a login. Make some motion in front of
the camera while it listens.

## Not here yet

- **Events only** recording, which keeps only the footage around counted events, is shown in
  **Settings › Recording** but cannot be chosen yet. It comes in a later version.
- **Bullseye's own detection** (motion with zones, and analysis on the server) is not here yet:
  every event today comes from the camera.
