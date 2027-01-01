---
title: Modules and analysis
---

A module is a feature of analysis that can be switched on and off as one piece: object detection is
one, [licence plates](./plates.md) another. A module that is off shows nothing anywhere: no screen,
no menu entry, no search filter, no setting. Its data is kept while it is off, so switching it back
on brings back what it made.

Modules that read recorded footage, such as licence plates, share one queue of **background
analysis**, which runs after live work and gives way to it. This page covers the switch, background
analysis, the backlog and **Re-analyse footage**. A module runs on a server whose
analysis worker can run it; when none can, its switch says so (see below).

## Switching a module on

Each module has its own tab on **Settings › Intelligence**, after **Detection**, **Background analysis**
and **Models**, named after it (**Licence plates**, **Face recognition**, **Smart search**). That tab
is the one place for everything about the module. Object detection's is the **Detection** tab. The tab
is there whether the module is on or off: it is where you switch it on.

The settings search finds a module's switch and its settings on that tab: a search for "plate
height" shows **Intelligence › Licence plates**, and opening it goes to the tab with **Minimum plate
height** focused. A setting Bullseye refused that sits on another tab is a link in the Save bar that
goes to the same place. A camera's own values are not in the search; they are in the camera's panel.

**Settings › Modules** lists the modules Bullseye has, with the cameras each runs on, its licence,
where it runs and its version. Nothing is changed there: a row opens the module's tab. Its
**Cameras** column says what is saved: **All**, **All but 1**, **2 cameras** or **Off**.

A module's tab, from the top:

- **The switch** turns the module on or off. It reads **On** while the module runs on any camera;
  when that is some cameras but not all, the line under it names them, such as "On for Dune,
  Pantry, Fence". Switching it **Off** turns the module off on every camera, the cameras' own
  values included. Switching it **On** while no camera is ticked turns it on for all of them.
  The module's own page, such as **Plates**, says it too while that is not every camera: "On for
  Dune and Pantry only.", with **Choose cameras**, which opens this tab. Where the names would take more than
  two lines on a phone, it says how many cameras. Someone who is not an administrator reads only about the
  cameras whose recordings they may watch, and has no link.
  A badge beside it says when it cannot simply run:
  - **Needs models:** it is on, but its models are not installed yet. **Download**, with the size,
    gets them; the link under the switch leads to the **Models** tab of **Settings › Intelligence**.
  - **Downloading:** its models are on their way. The tab shows how far they are, with **Stop**.

  - **Coming later:** a module marked as not ready yet. Its switch stays off; no module is marked
    this way at present.
  - **No worker can run this:** no machine of this installation has the hardware it needs; the note says
    which.
  - **Failed:** its manifest did not pass Bullseye's checks; the tab says why.

  Switching a module on also downloads its models: before you save, the line under the switch says
  how much that is. Switching it off while they come does not stop the download; **Stop** does. See
  [Model library](./models.md).
- **Cameras** picks the cameras it runs on: **All cameras**, or some of them. A camera the module
  runs on also has a block of the module's rows in its own panel, in the **Detection** group: its
  switch first, then the values that camera may have of its own. A camera the module does not run
  on has no block; tick it here first. Each block ends with an **All cameras** link back to the
  module's tab. A block changes that camera's values only.
- **Settings** holds the module's own settings, for every camera. It is shown only while the
  module is on.
- **Cameras that differ** lists the cameras that have a value of their own of any of the module's
  settings, its switch included, and which settings those are. A camera's name opens its panel at
  the module's block, where its own values are changed or reset. Changes not saved yet count: a
  camera ticked under **Cameras** shows up at once. A camera that was deleted, or whose settings
  are still being read, is not listed. With no camera different the list is not shown, and while
  the module is off neither is it. A camera the module is off for has no block, so its name takes
  you to its box under **Cameras** on the same tab, where it is switched back on.
- **Shared** says what the module uses with other modules, each with a link: background analysis
  ("Its work on recorded footage runs in the background with Smart search, after live work.", or
  "Its work on recorded footage runs in the background, after live work." when no other such
  module is on, linked to **Background analysis**) for a module that reads recorded footage, and
  its models, which are on the **Models** tab. It is shown only while the module is
  on.
- **About** says its licence, where it runs and where it runs faster, its version, its models and
  who signed it. **Resources** shows the memory, CPU and GPU time it declares, marked estimated
  until they are measured on a server.
- **Permissions** lists what it may do, such as read recorded footage, and how sensitive that is.
- **Data** deletes everything the module made: its rows in the shared tables and its own tables.
  It cannot be undone. Its settings are kept. Switch the module off on every camera first.

While a module is off its tab keeps the switch, **Cameras**, **About**, **Resources**,
**Permissions** and **Data**. **Settings**, **Cameras that differ** and **Shared** are not shown, and the values in them are
kept for when the module is switched on again.

The filters a module made for its lists go with it: while it is off they are in no list and notify
no one. They come back, with who follows them, when it is switched on again.

### Face recognition

Switching face recognition on downloads its models, as for any module. Its tab, its settings, who sees named people, the Faces screen,
calibration, face lists, how long face data is kept, deleting a person and the jurisdiction
presets are on [Face recognition](./faces.md).

Each module that has a screen also has a feature in the [user permissions](./users.md#features):
**Licence plates** is offered there only while the module is on.

## Background analysis

On **Settings › Intelligence**, the **Background analysis** tab shows the work on recorded footage
that waits, and **Re-analyse footage**. It is shown to administrators while a module of recorded
footage is on. It has no settings.

- **There is no quota.** No seconds an hour, no night window, no limit per camera. Background work
  runs as fast as the server takes it while the live cameras leave room.
- **Live work comes first.** Work that can raise an alert runs at once: a vehicle that is already
  part of an alert, or one on a camera where a filter could fire on its read (such as a plate
  list's filter). The other reads of new footage follow it.
- **The rest shares one pace.** When a live picture waits or is skipped because of background
  work, the pace slows within a second, and stops if it has to; when the live load falls it speeds
  up again. See [Priorities and the background
  pace](./background-analysis.md#priorities-and-the-background-pace).

### The order of work

The queue takes work that can raise an alert first, then the other reads of new footage, then
**Re-analyse footage**, so a long re-analysis never holds up new footage. Only Smart search's catch-up
of older footage and the second look at skipped moments come after it. Among work of the same kind,
the module that has used least of the last hour goes first. The whole order, and how background work
shares the server with live detection, is on [Background analysis](./background-analysis.md).

## The backlog

**Backlog**, on the **Background analysis** tab, lists the work waiting per camera and module:

- **Waiting:** the jobs in the queue.
- **Oldest:** how long the oldest has waited.
- **Skipped:** jobs dropped in the last two days because their footage was deleted before they
  could run.
- **This hour:** that camera and module's analysis in the last hour.

Each module of footage has its own rows, named as the module: **Licence plates** and, once it
runs, **Face recognition**, one row per camera it is on for.

A backlog that only grows means the live cameras leave too little room on this server for what
they see: switch the module off where it is not needed, or run analysis on a faster machine.
On a phone the backlog is summed per module, its cameras listed under it.

## Re-analyse footage

**Re-analyse footage** (a re-index) runs a module's current model over recorded footage again,
such as after a model update. It is on the **Background analysis** tab of **Settings › Intelligence**, for administrators.

1. Press **Re-analyse**.
2. Pick the **Module**, the **Cameras** (**All cameras** it is on for, or some) and the **Time**: a
   span that has ended. The module must be on for each camera picked.
3. **Next** says what will happen and roughly how many hours of footage it is. **Start** queues it.

- **It runs in the background,** after the reads of new footage and at the background pace, so a
  long one may take a while.
- **What is still going on is left out:** an object that is still in view, or one whose first reads still wait
  their turn, is read live, so that you are told of it. The run does not count it; start another once it is over
  if you want it read again.
- **A track read again with a new result loses its older results** of this module. A track whose
  footage is gone, or where nothing is found this time, keeps its older ones.
- **Old matches never notify.** A plate found on a list by a re-analysis is recorded and found by
  a search, but pushes no one.
- **Runs** are listed with their progress ("12 of 40 tracks") and state: Waiting, Running, Done
  or Cancelled. **Cancel** stops one: what was read again stays replaced, the rest keep their
  results.
- **The runs list shows the newest first,** ten at a time: **Load more** under it shows the next
  ten older runs, and goes once the oldest is shown. Runs still waiting or running always stay at
  the top, however long ago they were started, and their progress keeps moving.
- Above the runs, a line per module says how many hours still hold results of an older model.

The same is available to administrators through the API, under `/api/v1/reindex`: its list comes
a page at a time, with `limit` (50 unless asked, at most 200 finished runs) and the `next` of a page
passed as `before` for the one after it.

## For developers: a module's filter group

What a module makes is listed as the module's, never among the things people made. A module whose
lists make filters says in its manifest (`src/Bullseye.Control.Host/Modules/manifests/`) which group
they are listed under:

```json
"contributes": {
  "settings": [],
  "filterConditions": ["list_match"],
  "filterGroup": { "label": "Plate lists", "order": 220, "route": "/plates/lists" }
}
```

- **`label`** is the heading over the group, 1 to 64 characters.
- **`order`** is its place, 201 to 299: after **Shared** (200) and before **Other people's** (300).
  Two modules with the same order are sorted by their ids.
- **`route`** is the page the module's lists are on. A filter of the group links there, because that
  is where it is renamed and deleted.
- **The group's id is the module's own id,** so a module cannot name another module's group. An id
  that is one of Bullseye's own groups (`system`, `mine`, `shared`, `other`) is refused.
- **A module that adds `list_match` must have a `filterGroup`.** Without one its manifest does not
  pass, and the module is off.
- **`filterGroup` needs manifest schema 2.** The schema is `src/Bullseye.Contracts/module.schema.json`.

The API gives each filter its `module` and its `group`. A module's filter cannot be renamed or
deleted through the filters API (409, `module-filter`): that is done through its list. Nor can it let
go of its list or take another one (422 at `conditions`). Its name has to be unique only within its module.

While a module is off the lists of filters leave out its filters and its group, and its filters notify
no one. The same goes for a module that is not in this build or whose manifest did not pass.

## For developers: a module's filter conditions

Each kind in `contributes.filterConditions` needs a card in the filter editor. A test
(`web/src/modules/contributionsGuard.test.ts`) reads every manifest and fails for a kind without one.

- **`list_match` needs no card of the module's own.** One card, **On a list**, shows the lists of every
  module that declares it. The module answers `GET {its API prefix}/lists` with
  `{ "items": [{ "id": "…", "name": "…", "ruleId": "…" }] }`; anything more in an item is the module's own
  business. `ruleId` is the filter made with the list (null for none): in that filter's editor the list is
  shown and cannot be taken off.
  Beside it, another list the filter holds can be taken off. They are shown under the `filterGroup`'s
  label, and its `route` is where a user who may make lists
  (`userAccess` at Manage) is led while there is none. A filter takes the condition once.
- **`identity_match` needs no card either.** One card, **By name**, shows whom and what every module that
  declares it knows by name. The module says so in its manifest, beside `filterConditions`:

  ```json
  "byName": { "label": "Vehicles", "read": "vehicles", "route": "/plates/vehicles" }
  ```

  `label` is the title of its row. The module answers `GET {its API prefix}/{read}` with
  `{ "items": [{ "id": "…", "name": "…" }] }`. `route` is the page they are kept on, where a user who may
  add one is led while there is none. An id must be unique among all modules, as one filter holds the ids of
  several. A module that does not pass one of these is off, as its filters could never tell of anything:

  - `byName` and `identity_match` come together.
  - `tier2.event` is an event of the source `server_analytics` (`"server_analytics.plate"`): a notice comes
    of that event.
  - Bullseye's own ingest names a read by its text. So the module has an `identities` block, which serves
    them at `read`, and `"text": true` in `tier2`.
  - A module that is recognised by anything else, as a face is, needs an ingest of its own in Bullseye. It
    says so with `"ownIngest": true` in `tier2`, has routes of its own, and lists the shared table
    `identities` under `tables`. That table alone does nothing: only an ingest matches a read with it.

  To offer **New filter** where the module shows one of them, draw `NamedFilterAction`
  (`web/src/filters/NamedFilterAction.tsx`) with its id and name.
- **Any other kind is drawn by the module:** `CONDITIONS` in `web/src/modules/<id>/conditions.tsx`.
- **Access comes from `userAccess`.** A reader who views some of the modules whose lists, people or things
  a shared filter names finds, and is told of, only those modules' matches. For one who may view none of
  them the condition finds nothing: the filter opens, and never says that there was anything to see. One
  that was deleted is shown only to those who may view every module that offers the kind, as nothing says
  whose it was. A module may also tie its lists and names to
  the event's camera (face recognition needs that camera's recordings): the notices, the feed, Search,
  the preview, the count and "Why is this here?" all ask that rule.
- **A match's break** is the list's own, then the setting named in `tier2.listCooldown`, then the
  camera's `notifications.break_time`.
