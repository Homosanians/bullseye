# The Events page: Search and the feed as one page

The events page plan, 2026-11-06 (E-R1 to E-R6), on a project decision (a filter is one entity: the feed, the timeline's marks, Search and notifications). It replaces the Alerts page and Search; their old rules point here. Words: [writing.md](../writing.md); the feed's own rows and filter sheet: [live-timeline.md](live-timeline.md).


- on the Alerts page at about 1750 px: "Space utilization is kinda such at this page. Wide rows and blank space on the right";
- he chose "List + player", then: "Maybe it could such be a search page with integrated filters editor";
- after the comparison with other VMSs: "Ok, one page sounds really good. Plan and build it".

## The page

- **One page, "Events",** at `#/events`, second in the rail (Lucide `ListVideo`): Live, Events, Recordings, Devices, Cases (Plates and Automations join when built, [layout.md](../layout.md)); Settings, Logs and System at the bottom (`areas.ts`). On a phone the bottom bar is Live, Events, Recordings, Devices and More: Devices took the place Search left.
- **Old addresses land on the same results** (E-R1; `legacyEventsHref`, `redirectOf` in `areas.ts`), put in place without a new history entry:
  - `#/search?…` is the same search: its list (`show`, All events when it named none) and its conditions, the last 24 hours when it named no range. The Footage tab was never built: `tab` and its own parts go.
  - `#/alerts` is the list chosen last, as the Alerts page opened; `#/alerts/rules…` is `#/events/rules…`, and so is the older `#/rules…` (`RENAMED_AREAS`). Alert rules and automations are never one page.
- **The address** (`eventsAddress.ts`): `?show=alerts|detections|all` or `?view=<id>` names the list; Search's conditions follow it (`range`, `camera`, `source`, `type`; a range not named is any time). `#/events` alone opens the list this user chose last on this browser.
- **Rules** (`#/events/rules`, the editor `/rules/<id|new>`) is a second capsule `Tabs` tab, for an administrator only, until F6b moves the rules into the filter editor (E-R6). Anyone else sees the events alone, no tab bar, whatever the address says.

## Three columns, two, one (E-R2)

The layout comes from `breakpoints.ts` (`useEventsLayout`), said in `data-layout`; the style sheet repeats no width. Each column scrolls alone.

| Width | Layout | Left | Middle | Right |
|---|---|---|---|---|
| 1024 px and up (`DESKTOP_QUERY`) | `wide` | the filter column (`--size-filter-sidebar`, folds): the lists, the time, cameras, event type | the results | the player pane, at least `--size-side-panel`, taking 2 parts of the room to the results' 3 |
| 600–1023 px (`TABLET_QUERY`) | `mid` | — (a sheet behind Filters) | the results, half | the player pane, half |
| under 600 px, and a screen that cannot say its width | `narrow` | — (a sheet) | the results, as rows | — (a result opens the player's sheet; a dialog where there is no phone) |

At 1750 px the page fills the width: lists and conditions, results, and an event playing, with no wide empty rows (the owner's walk).

## The left column: a list and an editor, not a select (E-R3)

- **The lists** first, as a list of buttons (`aria-current` on the one shown, `--color-surface-selected`, bold): Alerts, Detections, All events, then the user's views. On a mid width and a phone they are the feed's picker in the header (a `Select` "Show"; chips on a phone).
- **The conditions** under them: Time (`Select`: Any time, Search's ranges, Custom… with its words and Change), then Search's cameras and event types (`SearchFilters`, the tree under its group). "Clear filters" at its foot.
- **Choosing a list shows its rows**, as the feed lists them: any time, its own order (urgent alerts first), each row once by its id. **The list is the base and the conditions an unsaved search over it**: another list keeps them ("Person, Gate, Yesterday" stays from Alerts to Detections).
- **All events never lists a camera's status reports** (its CPU usage, a restart, a clock sync): they are in Logs, never in the feed. The owner: "cpu usage is not selected for detect nor keep but its in the all events". The box's own events (a camera offline, storage) stay in All events.
- **Changing a condition makes it a search** over the events-search route (`useLiveSearch`); setting them back shows the list as it is. A list under a filter the search cannot say (a view's, or the Filter sheet's zones, labels, rules and priority) stays the feed's, with the conditions over its filter (`conditionsFilter`).
- **The header** over the results: the list's name (wide) or the picker, then on a mid width and a phone Time and Filters (its count), then the list's own Filter (the feed's `FilterSheet`, "Filter, N set"), the view's "⋯" (`ViewMenu`: Save as view on Detections or a view, Save changes, Rename, Delete, and an administrator's "Make this an alert rule"), and the list | grid switch. "Save as view" keeps the filter the list and its conditions make, never the time; on Alerts and All events it is shown off, its reason under it ("Saving a search on this list comes with saved filters"). It becomes "Save as filter" on every list in E2.
- **E2 plugs in here:** the list source (`useFeedResults`), the editor's conditions (`SearchFilters`), and Save (`ViewMenu`).

## The results (E-R4)

`EventResults` as Search had them: the count, day headings, list | grid, live rows while the range reaches now (`fresh` arrivals), Alerts in the accent and Detections muted (`.days[data-show]`), urgent alerts first under "Urgent". On a phone they are rows. The result playing has `aria-current` and `--color-surface-selected`.

## The player pane (E-R5)

- **The selected result plays in the page**: `QuickPlayer` with `frame="pane"`, the same player as the dialog and the phone's sheet (`ClipPlayer`, [components.md](../components.md)): its clip window with pre- and post-roll, the scrub bar with elapsed / length beside it, one playback row (play, frames, speed; sound and quality on the right), and in the pane's header previous and next (`[` `]`), the clip's download and "Open in timeline" (the camera at that moment): [components.md › Player controls](../components.md#player-controls), its Do and Don't on the page.
- **Under it, the details and actions** (`EventDetails`, a `KeyValueList`): When, Length, What (kind · source), an alert's Rule ("Urgent · Front door people"), Label, Confidence; for an alert its "⋯" (Why is this here?, Mute this rule for 1 h, an administrator's Edit rule; `useAlertActions`, the feed's own). On a phone the sheet holds the alert's "⋯" under the player.
- **The selection** (`useSelection`): the first result shown (the urgent alert on Alerts, else the newest) is selected on open and for each new list or search; Up and Down move it, never while the focus is in a field, a slider, a menu or a list of its own, nor under a dialog; the row comes into view. A live update keeps the selection on its result while it is listed; when it goes, the first is selected.

## Rules (the administrator's tab)

- First an **Armed** card: the `ArmSwitch` (its row names it and holds the (i)), "On a schedule" a `Switch` opening a `WeekScheduleField` ("Armed hours"), saved with "Save hours" (Cancel beside it). Then "Alert rules" (a section title) with "New rule" (primary) on its line.
- **A rule is a row** (`RuleRow`), `--border-width` lines between rows: its on/off `Switch` (named "<rule> on"), then its words in a column: the name in bold as a link to the editor, the server's summary in words (`summary`, the same words as "Why is this here?"), and a small line of facts, "Normal · Pushes · 3 today" (priority, "Pushes", "Pushes while armed" or "No push", the matches today). A rule switched off has its name and summary in `--color-text-tertiary`.
- **Order matters** (the first push-on rule a person opted into pushes): the row's "⋯" (`MenuButton`) has Edit, Move up, Move down and Delete, the moves of the ranked list ([settings.md](settings.md)); drag to order is left for later (a touch path and a keyboard path come first).
- **The built-in rule** ("Camera events ticked Alert") is a row among the others: its facts end with an "Event types" link (`#/settings/events`) and an (i) saying it is the box's own; its "⋯" has no Delete. Its editor shows only what the server lets change (name, priority, push, the wait, only while armed), its conditions a link to Event types.

## The editor

- `#/events/rules/<id>` or `/new`, in the Rules tab, setting cards top to bottom (label left, control right, [settings.md](settings.md)):
  - the name (`TextInput`, 60 characters);
  - **Matches**: the filter sheet's own sections (`FilterFields`, the one component the sheet wraps; no Rules, Priority or Time: those are the feed's), each "Only these | Leave out";
  - **When**: Trigger `SegmentedControl` Enters | Stays (an (i) says what each does); Stays reveals "For at least" N s, 5 to 600, starting 30; Hours Always | Custom, Custom opening the week grid; "Least confidence" in %, empty is any; Priority Normal | Urgent;
  - **Push**: a `Switch`; on, "Wait between pushes" in s (empty: the camera's break, 0: none, its (i) says so) and "Only while armed"; "Alert on the whole picture while away from home" only while a chosen camera has PTZ;
  - **Preview**: the draft in words (`ruleWords`, the server's `SummaryOf` words), then "This rule would have matched 37 times in the last 24 h" ("about 37" from a sample), asked again 500 ms after a change and before any save, and its rows (time, camera, label; at most 50, scrolling in their box). The Stays caveat and the estimate are (i) tips, never text.
  - the actions: Delete (`linkDanger`, not for the built-in rule, confirmed) at the start, Cancel and Save at the end.
- A refusal is shown at its field (`trigger.staysSeconds`, `name`, …), the rest under the cards.
- **"Make this an alert rule"** (an administrator's, in the feed's view menu on Detections and on a view) opens `/new` filled in with the filter and the view's name.
- **Edit rule** (an administrator's) is in an alert row's "⋯" after "Mute this rule for 1 h".

## Armed

- **One switch, Armed or Disarmed**: `ArmSwitch`, a `Switch` labelled "Armed" with an (i): "Disarmed, the alert rules set to push only while armed are quiet …". In the top bar before the health indicator on a tablet and wider; on a phone in More, on its own row under the account (label at the start, the switch at the end). A tablet's bar is short of room: there it is the switch alone, its name a tooltip as the rail's are (`tipless`); More and the Rules tab keep its word and (i).
- Anyone who may watch a camera live switches it; anyone else sees it disabled, the (i) saying who may. The hours are an administrator's, on the Rules tab.

## Zones and the rules

- **An alert zone's labels and hours are its rule's** (15f): a saved alert zone with a rule shows, in place of "Look for" and the schedule, one row "Alerts": "Through the rule Gate", and for an administrator "Edit in Rules" (a link to the editor), its (i) saying why. A new alert zone keeps both until it is saved: they make its rule.
- Settings › Events: Bullseye's Alert column reads **"By rule"**, a link to the Rules tab for an administrator, words for anyone else.
- **Health items are warnings** (1d question 15: an alert is a rule's match): the Devices filter "Warnings", "With warnings", the badge "Warning" / "2 warnings" (its glyph alone, the words in its name, beside a docked panel and on a tablet, where the name column is short), the System cards' "With warnings", Settings › System's table "Warnings".
