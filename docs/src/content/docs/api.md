---
title: API for programs
---

A program of yours can read events and pictures from Bullseye, and read and switch the mode. It sends an
**access token** and gets only what that token allows. This page is for whoever writes the program.

Every address on this page begins with `https://<your server>/api/integration/v1`. The same routes are described in
[OpenAPI](/bullseye/integration-v1.json), for tools that read it. An administrator can also download that document from
their own server, under **Settings › API**. That one fits the version the server runs.

The rest of the API (`/api/v1`) belongs to the web app and changes with it. It takes no token, except on the
[three addresses for the mode](./modes.md#switching-from-other-systems).

## Act only on what is live

Read this first if your program does something about an event, such as switching a light on or opening a gate.

A program loses its connection now and then. When it comes back, Bullseye sends it what it missed. If it acted on all
of that, it could open the gate for a car that left three hours ago. So act on an event only when **all** of this holds:

1. The message came in the [stream](#the-stream), and its `type` is `event`.
2. It does not have `"replayed": true`. A replayed event changed before the stream was opened.
3. The event's `start` is **less than a minute before the message's `at`**. An event can begin while the program is away
   and end after it is back. Its end is then a live message, about something that began long ago. Compare the two times
   in the message, not with your own clock: both are the server's, and yours may be wrong. If the event waits in a queue
   of yours, **check again when you take it out**: add the time it waited, and leave it when that makes a minute.
4. You have not acted on this event's `id` yet. An event is sent again each time it changes, and when it ends.

[The program at the end of this page](#a-whole-program) does all four.

An event says what Bullseye or a camera believes it saw. That is enough for a light. Before a program opens a gate or a
door, think about what happens when it is wrong. Think of a bad line too: a message that was held up on the way can come
about 90 seconds late, and its `at` still says when it was sent.

**An alarm program must know** that not every event comes in the stream. What Bullseye finds or is sure of only
afterwards is [in the list alone](#read-every-change).

## Make a token

An administrator makes it, under **Settings › API**:

1. Press **New token** and name it after the program.
2. Tick what it may do. It begins with **Read cameras and events** alone. [Rights](#rights) says what each one opens.
3. Choose its cameras. **All** is also every camera added later.
4. Choose when it expires: in 30 days, in 1 year or never. Press **Create**.
5. Copy the key into the program's own settings, and never into its code. **It is shown this one time.** Bullseye keeps
   only a hash of it (SHA-256) and cannot show it again. If it is lost, [replace the token](#replace).

The dialog with the key stays open while you set up the program, and says **It works** when the program first uses the
token. If the program asks for something the token does not allow, it says **Refused** and what. Until you have copied the
key, or the program has called, Bullseye asks before the dialog is closed or the page is left. **Try it** there is a
command that asks what the token may do; put the key in the place of `TOKEN`. On Windows it says `curl.exe`: in Windows
PowerShell plain `curl` is another program.

Make the token over HTTPS. Over plain HTTP anyone on the network can read the key, and the form warns you.

A program's own manual can link to the form with its name and rights filled in. Nothing is made until an administrator
presses **Create**, and the form says that a link filled it in:

```text
https://<your server>/#/settings/api?new=1&name=Gate%20light&rights=read,images
```

### Send it

The program sends the key in a header with every request, and nowhere else. A key in the address is not looked at.
A key begins with `bse_`. One made by an earlier version does not, and goes on working.

```sh
curl https://192.0.2.20/api/integration/v1/me \
  -H "Authorization: Bearer <token>"
```

`GET /me` answers what this token may do:

```json
{
  "name": "Gate light",
  "rights": ["read"],
  "allCameras": false,
  "cameras": ["cam-1"],
  "expires": "2027-10-13T08:00:00.000Z",
  "version": "v1"
}
```

`"allCameras": true` with `"cameras": null` is all cameras, later ones too. An empty list is no camera, as for a token
without `read`. `expires` is `null` for a token without an end.

The computer that runs the program must trust the server's certificate.

### When the certificate is refused

Bullseye makes its own certificate at first, signed by an authority of its own that no computer knows. A program then
stops before it sends anything, and the dialog goes on waiting. Give the program that authority:

1. Open `https://<your server>/api/v1/network/ca.pem` in a browser and save `bullseye-ca.pem`. Nobody has to be signed in.
2. Read its fingerprint, and compare it with the one under **Settings › Network › Certificate for phones** on a computer that
   already trusts the server, or with the one in the server's log. It is the same certificate that
   [phones install](./notifications.md#the-servers-own-certificate-authority), as text.
3. Name the file in the command.

On Linux and macOS:

```sh
openssl x509 -in bullseye-ca.pem -noout -fingerprint -sha256
curl --cacert bullseye-ca.pem https://192.0.2.20/api/integration/v1/me \
  -H "Authorization: Bearer <token>"
```

On Windows, in PowerShell or the command prompt (the fingerprint is the line **Cert Hash(sha256)**, without
colons):

```powershell
certutil -dump bullseye-ca.pem
curl.exe --cacert bullseye-ca.pem --ssl-revoke-best-effort -H "Authorization: Bearer <token>" https://192.0.2.20/api/integration/v1/me
```

Windows also asks whether a certificate was withdrawn. Bullseye's own authority publishes no such list, and
`--ssl-revoke-best-effort` lets the connection go on without one. The certificate is still checked.

Never switch the check off (`-k`, `--insecure`, "ignore certificate errors"): then anyone on the network can pose as your
server and take the key. The address must be one the certificate holds, or use a certificate of your own: see
[HTTPS and the certificate](./installation.md#https-and-the-certificate).

## The life of a token

**Settings › API** lists every token: what it may do, its cameras, when it expires and when it was last used (written at
most once a minute). A press on one opens it, with **Extend**, **Replace**, **Activity** and **Revoke**. When its program
last asked for something the token does not allow, **Refused** there says what and when, until the server restarts.
**Activity** lists what the program did and was refused, and who made the token, gave it more time or revoked it. Plain
reading is not logged: **Last used** says that a program still calls.

### When it expires

An expired token is refused (401). It stays in the list until it is revoked, and works again once it is given more time:
**Extend** counts 30 days or 1 year from now, or takes the end away. The program keeps its key.

**Bullseye warns 14 days before a token expires**, with an **Access token expiring** event that names the token and the
day. Admins alone see it, under **Logs › Events** and **System › Health**, and get a
[notification](./notifications.md#the-defaults). It is over when the token gets more time, is revoked, is replaced or has
expired.

### Replace

What a token may do, and its cameras, never change. **Replace** makes a new token in its place, with a key of its own.
The form is filled in as the old token is. For a token that had less than a year it offers 30 days.
The old one stops **In 24 hours**, so there is time to give the new key to the program, or **Now**. An old token that
would expire sooner still does. While both are listed, the old one's name ends in "(old)", and Bullseye does not warn
before it stops. If you extend the old one, it counts as replaced no more and is warned of again, but its name stays: the
new token has the name now.

### Revoke

The next request of a revoked token is refused (401), and an open stream closes within 5 seconds. This cannot be undone.
Bullseye keeps its row (name, maker, dates, never the key) for the audit log, and its name can be used again.

**A token stops with its admin.** While the admin who made it is disabled, it is refused (401), and it works again once
they are enabled. The list says **Stopped** meanwhile. Deleting the admin, or making them something less than an admin,
revokes it. **Settings › Users & Access** names the tokens before it does any of that. A token that replaces another
belongs to the admin who replaced it.

**A new password ends no token.** If someone else may have used an admin's account, revoke the tokens made with it too.

### Wrong tokens

A wrong or revoked token is refused with 401 and written to the audit log. Wrong tokens are counted per address (an IPv6
address by its /64), with the rules of sign-in but in a count of their own, so they never slow down a sign-in. After five,
the address waits 30 seconds, then twice as long after each further wrong token, up to 15 minutes. Every token is still
checked first, wait or not: a right one is let in at once, whatever else comes from its address, and a wrong one sent
during the wait answers 429 with `Retry-After` instead of 401 and is not counted again. A token that works but lacks a
right, or whose maker is disabled, is no wrong token and is not counted. The server log says each kind of refusal once a
minute per address, or per token when it is known.

### Manage tokens from a script

An administrator's own session can do the same through `/api/v1`. An access token cannot: no token makes, extends or
revokes another.

| Method and path | Who | What |
| --- | --- | --- |
| `GET /api/v1/access-tokens` | admins | Every token that is not revoked, also those made earlier under Settings › Modes: `{ "items": [{ "id", "name", "rights", "cameras", "createdBy", "createdById", "makerActive", "created", "expires", "lastUsed", "replacedBy", "refused" }] }`, never a key. `refused` is the last right it asked for and does not have, since the server started. `makerActive` is false while the admin who made it is disabled, and every request with it is refused. |
| `POST /api/v1/access-tokens` | admins | `{ "name": "Hallway tablet", "rights": ["see_mode"], "cameras": null, "expiresInDays": 365 }` makes a token (201) and answers `{ "token", "key" }`, the one answer that holds the key. `cameras` is for `read`: a list of camera ids, or `null` for all cameras, later ones too. A value that cannot be taken is refused (422); `cameras` or `expiresInDays` left out is 400. |
| `PUT /api/v1/access-tokens/{tokenId}/expiry` | admins | `{ "expiresInDays": 30 }` from now, or `null` for no end. 404 for none or a revoked one. |
| `POST /api/v1/access-tokens/{tokenId}/replacement` | admins | The body of a new token, and `"oldStops": "now"` or `"in24Hours"`. Answers as for a new one (201). |
| `DELETE /api/v1/access-tokens/{tokenId}` | admins | Revokes the token (204); 404 for none or one already revoked |
| `GET /api/v1/access-tokens/openapi.json` | admins | The [API for programs](./api.md) as an OpenAPI document |

## Rights

The form calls them **Read cameras and events**, **Images**, **Names**, **See the mode** and **Switch the mode**.

| Right | What it allows | Routes |
| --- | --- | --- |
| `read` | Cameras and their events | `GET /cameras`, `GET /events`, `GET /events/{id}`, `GET /events/stream` |
| `images` | Pictures from the recordings. Needs `read` | `GET /events/{id}/image`, `GET /cameras/{id}/image` |
| `names` | Who and which number plate was recognised. Needs `read` | It adds `subject` to the events |
| `see_mode` | Whether the mode is Home or Away | `GET /mode` |
| `switch_mode` | Switch the mode. Needs `see_mode` | `PUT /mode`, `DELETE /mode` |

Give a token only what its program uses. A token never opens settings, users, camera addresses or passwords, and it
cannot delete anything.

**A picture can show what `names` keeps back.** Faces and number plates can be seen in it, whether the token has `names`
or not. If a program hands pictures to a service on the internet, such as an AI model, that company gets them.

**Without `names`** every event of a face or a number plate says `"subjectWithheld": true`, recognised or not, so the
program cannot tell a known person from a stranger. One thing can still be noticed: when someone names a face or a group
of faces, says that a face is not that person, moves it to someone else, or deletes a person or merges two, the events
concerned change, often several together. A program that reads [every change](#read-every-change) sees that they did.

### Cameras

`GET /cameras` answers the cameras the token may read:

```json
{ "items": [{ "id": "cam-1", "name": "Front door", "online": true, "recording": true }] }
```

Keep the `id`. A name can be changed at any time.

### Pictures

| Address | The picture |
| --- | --- |
| `GET /events/{id}/image` | The best picture of the object the event is about, or the recording at the event's start |
| `GET /cameras/{id}/image` | The last recorded picture |
| `GET /cameras/{id}/image?at=2026-10-13T08:00:00Z` | The recording at that moment |

The answer is a JPEG. The header `X-Bullseye-Picture-At` says when the picture was taken. **Look at it.** The last
recorded picture can be about a minute old, and a camera that is offline answers with the last one it recorded, however
old that is.

- It is always the whole picture, never a cut-out face or number plate.
- Privacy masks are drawn on it.
- A moment that is still being recorded answers 409, with `Retry-After`. That is common for an event that has just
  begun.
- 404 means that there is no picture. A deleted camera has none, and a camera that is set not to record has no last one.

### The mode

```sh
curl -X PUT https://192.0.2.20/api/integration/v1/mode \
  -H "Authorization: Bearer <token>" \
  -H "Content-Type: application/json" \
  -d '{"mode": "away", "hold": "indefinite"}'
```

`mode` is `home` or `away`. With `"hold": "schedule"`, or without `hold`, the switch lasts until the schedule next
changes the mode. With `"indefinite"` it lasts until someone switches again. `DELETE /mode` goes back to the schedule.
Each of them, and `GET /mode`, answers the mode as it is now:

```json
{ "mode": "away", "until": null, "manual": true }
```

`until` is when the mode changes next by itself; `null` when it does not. `manual` is `true` after a switch by hand or
by a program. See [Home and Away](./modes.md).

## Events

```json
{
  "id": "01a1344772600000000000000001",
  "cameraId": "cam-1",
  "source": "server_analytics",
  "kind": "face",
  "start": "2026-10-13T08:01:00.000Z",
  "end": null,
  "label": null,
  "confidence": 0.87,
  "foundLater": false,
  "subject": { "kind": "person", "text": "Person A" }
}
```

| Field | What it says |
| --- | --- |
| `source` | Who saw it: `onvif_profile_t` (the camera's alarms), `onvif_profile_m` (the camera's own analytics), `server_motion` (motion found by Bullseye), `server_analytics` (everything else Bullseye recognises) or `system` (trouble with the camera itself) |
| `kind` | What it is, such as `person`, `vehicle`, `animal`, `motion`, `face`, `plate`, `line_cross`, or `camera_offline`, `camera_stream_down`, `recording_gaps` from `system`. The same kind can come from two sources, for the same car too. Choose the source as well |
| `start`, `end` | `end` is `null` while the event goes on. With the source `system` it can go [back to `null`](#trouble-with-a-camera) |
| `label` | The kind of object, when it is known |
| `confidence` | From 0 to 1, or `null` when there is none. The events of persons, vehicles and animals that Bullseye detects have none yet. It is also `null` when `subject` is withheld |
| `foundLater` | `true` for something found when a recording was looked at again. It was never live. `false` does not say that it was: see [Read every change](#read-every-change) |
| `subject` | Who or what was recognised, as it is called now: `kind` is `person` or `plate`. Left out when nothing was recognised |
| `subjectWithheld` | `true` when the token has no right to `subject`. Left out otherwise |

Events that are about no camera, such as a full disk or a switch of the mode, are not in this API. Detections too weak
for the app to show are not either.

#### Trouble with a camera

Bullseye also makes events of what goes wrong with a camera: it is offline, one of its streams sends no video, or parts
of its recording are missing. Their `source` is `system`. A program that acts on what a camera sees leaves them out.

`end` says when the trouble was over. When it comes back soon after, that is the same event again, and its `end` is
`null` once more. So an `end` of such an event is not final. The list has it at once. The stream sends it only when the
trouble has stayed away for some time.

### The list

`GET /events` answers the newest first:

```json
{ "items": [], "cursor": "<cursor>", "more": false, "oldest": "2026-09-13T06:12:00.000Z" }
```

| Parameter | What it does |
| --- | --- |
| `from`, `to` | Events that started at `from` or later, and before `to`. Times such as `2026-10-13T08:00:00Z` |
| `camera`, `kind` | Only of this camera, only of this kind |
| `limit` | How many at most, 1 to 100. 100 when left out |
| `before` | The next page: the `id` of the last event of this one |
| `after` | Something else: what [changed](#read-every-change) since a cursor. Not together with `before` |

`more` is `true` when there is another page. `oldest` is when the oldest event began that Bullseye still has of the
token's cameras, and `null` when it has none. Events are deleted when they are too old, and no message says so: forget
what is older than `oldest`.

The events of a deleted camera stay in the list of a token for all cameras until they are too old. The camera itself is
gone: asking for it by `camera` answers 404.

### The cursor

Every answer of the list and every message of the stream carries a `cursor`. It marks how far the program has read. Send
it back as `after` to go on from there.

- Keep the last one you were given, and store it if the program is to go on after a restart.
- It is a word without a meaning for you. It looks different each time, also when nothing happened. Do not compare
  cursors or take them apart.
- When you page through the list with `before`, keep the cursor of the **first** page. Then nothing that changed while
  you paged is missed.
- A cursor can stop working: it answers 410, `cursor-gone`. That happens when the server's data was put back from a
  backup, or when the key file `event-cursor.key` was lost. Read the list again, and go on from the cursor in its
  answer. The 410 itself holds one too, in `cursor`, for a program that keeps no list.

The same event can come more than once. Replace yours by its `id`: what came last is how it is now.

### The stream

`GET /events/stream` is a WebSocket. It sends an event when it begins, each time it changes and when it ends, each time
whole. A few events [never come in it](#read-every-change). The token goes into the header as with every request, so a
script on a web page cannot open it. The messages, with the event itself left out here:

```json
{ "type": "hello", "at": "2026-10-13T08:00:00.000Z", "cursor": "<cursor>" }
{ "type": "event", "at": "2026-10-13T08:00:00.000Z", "cursor": "<cursor>", "event": {}, "replayed": true }
{ "type": "live", "at": "2026-10-13T08:00:00.000Z", "cursor": "<cursor>" }
{ "type": "event", "at": "2026-10-13T08:00:07.000Z", "cursor": "<cursor>", "event": {} }
{ "type": "heartbeat", "at": "2026-10-13T08:00:37.000Z", "cursor": "<cursor>" }
```

- Without `after` it begins now. With `after=<cursor>` it first sends what changed since then, marked `replayed`.
- `live` comes once, when everything missed has been sent. It comes without `after` too.
- When several streams have something missed to send, Bullseye reads for them in turns, one page of events at a
  time. So `live` can take longer to come. A stream that is live never waits for them.
- `heartbeat` comes after 30 seconds without another message. If you hear nothing for 90 seconds, the line is dead: open
  the stream again.
- If an event changed several times while you were away, you get it once, as it is now.

**Read all the time, and do the work elsewhere.** A program that works on one event for a while and does not read
meanwhile holds up everything behind it. When a message cannot be sent for 10 seconds, Bullseye closes the stream.
Put the events in a queue and work from that. Give each piece of work a time limit, so that one that hangs does not hold
up the next, and check again that an event is [still news](#act-only-on-what-is-live) when you take it from the queue.

**When the stream ends**, open it again with the last cursor. You get everything the stream would have sent meanwhile.

| Code | Why | What to do |
| --- | --- | --- |
| 4401 | The token was revoked or has expired, or its administrator was disabled. It takes a few seconds at most | Stop, and tell someone: the next request answers 401 |
| 4403 | An added module, not a token, may not read now: an administrator switched it off or took the right away, for example | Open it again after some minutes: an administrator can change this at any time, and until then the answer is 403 with the `reason` |
| 4002 | The program read too slowly | Read faster, then open it again |
| 1001 | The server stops, for an update for example | Open it again after some seconds |
| 1011 | Something failed on the server | Open it again after some seconds |
| none | The line was cut. A program that has stopped reading altogether usually sees this too, and no 4002 | Open it again after some seconds |

Bullseye also pings the socket every 15 seconds and cuts a line that has not answered for 2 minutes. WebSocket libraries
answer by themselves, many of them only while the program reads.

### Read every change

The stream leaves out what was never live, and corrections of the past.

**Events that were never live** do not come in it at all, not as `replayed` either:

- **What Bullseye was sure of only when it had left.** This happens at cameras that turn: with something the camera
  followed by itself, or a person who was in view when it turned away. Its event is written once it is over. In the list
  it looks like any other, with `"foundLater": false`.
- What is found when old footage is analysed again: `"foundLater": true`.
- A face or a number plate that was read only after an outage. What it belongs to may have been live, but this event was
  not. Its `foundLater` is `false` too, so **do not take `false` for live**. Only the stream says what is live.

**A correction** is a name that changes afterwards: someone named the face, said that it is not that person or moved it
to someone else, a later look at it said otherwise, the person was deleted, or two were merged. The event itself may have come live. The stream does not send it again for the
correction, but when it sends the event for another reason, it is as it is now, corrected.

All of it is in the list. To get it too, ask `GET /events?after=<cursor>` now and then: it answers everything that
changed since that cursor, in the order it changed. While `more` is `true`, ask again at once with the new cursor. A
page can be empty and still say `"more": true`, when very many changes were passed over that are not for this program.

**Keep a cursor of its own for this.** The stream's cursor has gone past all of this already.

Two things never come as a change: an event that was deleted, and what was taken from events when the data of a
[module](./modules.md) was deleted. When a person is only renamed, no change comes either: the new name is in their
events when you next read them.

## Errors

An error is JSON of the type `application/problem+json`. Go by `status` and `type`. The words in `title` and `detail`
are for people and can change.

```json
{
  "type": "urn:bullseye:problem:token-right-missing",
  "title": "This token lacks a right",
  "status": 403,
  "detail": "The token was not given the right images. A token's rights never change: an administrator can make a new one that has it.",
  "right": "images"
}
```

| Status | `type` ends in | What it means |
| --- | --- | --- |
| 400 | `validation` | The stream's address was asked for without a WebSocket, or a body cannot be read |
| 400 | `unknown-host` | The server does not go by the name in the address. Use its IP address, or [list the name](./installation.md#names) |
| 401 | `mode-token-refused` | No token, or one that is wrong, revoked or expired, or whose administrator is disabled. The name is an old one. It is not only about the mode |
| 403 | `token-right-missing` | The token lacks the right named in `right` |
| 403 | `not-through-proxy` | The server stands behind a reverse proxy, and the request went round it. This says nothing about the token |
| 404 | `not-found` | There is no such thing, or it belongs to a camera the token may not read. The answer is the same. A 404 without this `type` is not from Bullseye: some reverse proxies answer so while the server restarts. Try again after some seconds |
| 409 | `still-not-yet` | This moment is still being recorded. Ask again when `Retry-After` says |
| 410 | `cursor-gone` | Go on from [another cursor](#the-cursor) |
| 413, 415 | `validation` | The body is too large, or was sent without `Content-Type: application/json` |
| 422 | `validation` | A parameter or a field is wrong. `errors` says which |
| 429 | `too-many-requests`, `too-many-pictures`, `too-many-streams` | See [Limits](#limits) |
| 429 | `too-many-attempts` | Wrong tokens came from this address too often |
| 500 | `internal-error` | Something failed on the server. Try again later |
| 503 | `logs-off`, `media-core-unavailable`, `recordings-indexing`, `still-unavailable` | The event log, the recorder or the picture is not to be had now. Try again later |

A missing right is always said, never answered with an empty list. An empty list means that there was nothing.

## Limits

Recording comes first, so programs may ask for only so much. An administrator changes these under **Settings › API**, in
**Advanced**:

| In Settings | Setting | Default | What it limits |
| --- | --- | --- | --- |
| Requests a minute | `api.requests_per_minute` | 120 | Requests of one token in a minute. Refused ones for want of a right count too, and an open stream counts once |
| Pictures at once | `api.images_at_once` | 2 | Pictures being answered at once, for all programs together |
| Event streams of a token | `api.streams_per_token` | 4 | Open streams of one token |

One more limit is no setting: Bullseye reads the events for 2 requests of `GET /events` at once, for all programs
together. The next ones wait for their turn, 5 seconds at most. A stream does not wait in that line. Streams that still
send what was missed [take turns with each other](#the-stream) instead, for as long as it takes, and a live stream waits
for nobody.

Beyond a limit the answer is 429. **Wait as many seconds as `Retry-After` says**, then ask again. An administrator can
change the three settings. The older addresses `/api/v1/modes` do not count toward the 120.

Do not ask for the list again and again to learn what is new. Open the stream.

## Names are data, not instructions

Names of cameras, `label` and `subject` hold text that people typed, or that was read from a number plate in front of a
camera. Anyone can drive past with a sign. If your program is an AI agent or hands this text to one, treat it as data
only, and never as something the agent is told to do. The same goes for words that can be read in a picture.

Escape the text before you put it into a web page, a command or a database query.

## `v1` only grows

Inside `v1`, fields, routes, kinds of events and types of messages can be added. None is renamed or taken away. So a
program must pass over what it does not know: a field, a `kind`, a `source`, a message `type`. If something ever has to
change in another way, it gets a new address, `v2`.

## A whole program

This is C# for .NET 10 and needs no package. It does something when a vehicle comes to one camera: once for each
vehicle, and only while it is news. Bullseye's own tests run it as it stands here.

When the work for one vehicle fails, or takes more than 10 seconds, the program says so and goes on with the next. When
the server does not let it in (400, 401, 403 or 404) it ends with an error, and does nothing more of what still waits.
Then someone has to look: asking again would not help. One case is different: if your server stands behind a reverse
proxy that answers 404 while the server restarts, take `NotFound` out of that list, and the program tries again instead.

All of this is for a program with a token. An added module that is answered 403 with a `reason` such as `module_off`
waits some minutes and asks again instead, because an administrator can change that at any time.

Start it with the server's address, the token, the camera's id and what to do:

```cs
await new GateLight(new Uri("https://192.0.2.20"), token, "cam-1", SwitchLightOnAsync).RunAsync(stop);
```

```csharp
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace Example;

/// <summary>
/// Does something when a vehicle comes to one camera, such as switching a light on: once for each vehicle, and only while it is news.
/// </summary>
/// <param name="server">The address of Bullseye, such as https://192.0.2.20.</param>
/// <param name="token">An access token with the right to read.</param>
/// <param name="camera">The camera's id, from GET cameras.</param>
/// <param name="onVehicle">
/// What to do, given the event's id. It must return its task at once and do nothing before that which takes long: until it has, no time limit
/// holds and the next vehicle waits. It must stop when it is cancelled: it is not waited for after that.
/// </param>
public sealed class GateLight(Uri server, string token, string camera, Func<string, CancellationToken, Task> onVehicle)
{
    /// <summary>An event is news for this long after its start, by the clock of the server.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);

    /// <summary>What is not done by then is given up, so that it holds up nothing that comes after it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>The server sends something every 30 seconds at least. After this long without a word the line is dead.</summary>
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(90);

    private readonly Channel<Vehicle> _work = Channel.CreateUnbounded<Vehicle>();
    private readonly Dictionary<string, DateTimeOffset> _taken = [];
    private string? _cursor;

    /// <summary>Runs until it is stopped. Throws when the server does not let it in, and then does nothing more of what still waits.</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task work = WorkAsync(ended.Token);
        try
        {
            while (true)
            {
                await Task.Delay(await FollowAsync(http, stop), stop);
            }
        }
        finally
        {
            _work.Writer.Complete();
            try
            {
                await ended.CancelAsync();
            }
            catch (Exception error)
            {
                // Work that fails on being cancelled. Said here, so that it does not take the place of why the program ends.
                Console.Error.WriteLine(error.Message);
            }

            await work;
        }
    }

    /// <summary>Does the work, beside the reading: a program that works while it should read is cut off when it is too slow.</summary>
    private async Task WorkAsync(CancellationToken ended)
    {
        await foreach (Vehicle vehicle in _work.Reader.ReadAllAsync(CancellationToken.None))
        {
            // Asked again, because it may have waited here behind other work.
            if (ended.IsCancellationRequested || vehicle.Age + Stopwatch.GetElapsedTime(vehicle.Read) >= Fresh)
            {
                continue;
            }

            using var patience = CancellationTokenSource.CreateLinkedTokenSource(ended);
            patience.CancelAfter(Patience);
            try
            {
                await onVehicle(vehicle.EventId, patience.Token).WaitAsync(patience.Token);
            }
            catch (Exception error)
            {
                // The next vehicle may fare better.
                Console.Error.WriteLine($"Event {vehicle.EventId}: {error.Message}");
            }
        }
    }

    /// <summary>Follows the stream until it ends, and tells how long to wait before the next try.</summary>
    private async Task<TimeSpan> FollowAsync(HttpClient http, CancellationToken stop)
    {
        var address = new UriBuilder(new Uri(server, "/api/integration/v1/events/stream"))
        {
            Scheme = server.Scheme == "https" ? "wss" : "ws",
            Query = _cursor is null ? "" : "after=" + _cursor,
        };
        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            silence.CancelAfter(Silence);
            await socket.ConnectAsync(address.Uri, http, silence.Token);
            while (await NextAsync(socket, silence.Token) is { } message)
            {
                silence.CancelAfter(Silence);
                Take(message);
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException && !stop.IsCancellationRequested)
        {
            // The line was cut, or the server did not let the program in. The answer below says which.
        }

        switch (socket.HttpStatusCode)
        {
            case HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound:
                // Asking again would change nothing. A request for /me with the same token is answered in words.
                throw new InvalidOperationException($"Bullseye does not let this program in ({(int)socket.HttpStatusCode}).");
            case HttpStatusCode.Gone:
                // The cursor is good no more. This program goes on from now. One that keeps a list of events reads the list again first.
                _cursor = null;
                return TimeSpan.Zero;
            default:
                return socket.HttpResponseHeaders?.TryGetValue("Retry-After", out IEnumerable<string>? seconds) == true
                    ? TimeSpan.FromSeconds(int.Parse(seconds.First(), CultureInfo.InvariantCulture))
                    : TimeSpan.FromSeconds(5);
        }
    }

    /// <summary>The next message, which may come in several parts; null when the server closes the stream.</summary>
    private static async Task<Message?> NextAsync(ClientWebSocket socket, CancellationToken stop)
    {
        using var text = new MemoryStream();
        byte[] part = new byte[8192];
        while (true)
        {
            ValueWebSocketReceiveResult read = await socket.ReceiveAsync(part.AsMemory(), stop);
            if (read.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            text.Write(part, 0, read.Count);
            if (read.EndOfMessage)
            {
                return JsonSerializer.Deserialize<Message>(text.ToArray(), JsonSerializerOptions.Web);
            }
        }
    }

    private void Take(Message message)
    {
        _cursor = message.Cursor;

        // Replayed: it changed while the line was cut. An old start: it came long ago, and only a change of it is new. Neither is news.
        if (message is { Type: "event", Replayed: false, Event: { Source: "server_analytics", Kind: "vehicle" } vehicle }
            && vehicle.CameraId == camera
            && message.At - vehicle.Start < Fresh
            && _taken.TryAdd(vehicle.Id, vehicle.Start))
        {
            _work.Writer.TryWrite(new Vehicle(vehicle.Id, message.At - vehicle.Start, Stopwatch.GetTimestamp()));
        }

        // An event comes again each time it changes. Once it is a minute old its start keeps it out, and its id can be forgotten.
        foreach ((string id, DateTimeOffset start) in _taken)
        {
            if (message.At - start >= Fresh)
            {
                _taken.Remove(id);
            }
        }
    }

    /// <summary>A vehicle to do something about: how old its event was by the server's clock, and when that was read by this computer's.</summary>
    private sealed record Vehicle(string EventId, TimeSpan Age, long Read);

    // Only what this program needs. It passes over fields it does not know, so a later version of Bullseye may add some.
    private sealed record Message(string Type, DateTimeOffset At, string Cursor, Event? Event, bool Replayed);

    private sealed record Event(string Id, string CameraId, string Source, string Kind, DateTimeOffset Start);
}
```
