# The Alerts page, the alert rules and Armed

A project decision. Words: [writing.md](../writing.md); the feed's own rows, picker and filter sheet: [live-timeline.md](live-timeline.md).

## The page

- **Second in the navigation:** Live, Alerts, Recordings, Search, Devices, Cases (Plates, its module's, and Automations join when built, [layout.md](../layout.md)); Settings, Logs and System at the bottom (`areas.ts`; the order is the spec's). Lucide `Bell`. On a phone the bottom bar is Live, Alerts, Recordings, Search and More; Devices is in More with the rest.
- **Automations** (Phase 3's rules that make the system do things) is not in the rail until it is built. The old `#/rules` opens the Alerts page, whose Rules tab holds the alert rules, and the address says so (`RENAMED_AREAS`). Alert rules and automations are never one page.
- `#/alerts` is the **Feed** tab: `FeedPanel` over every camera the user sees (the picker, the filter sheet, the views and the list, as beside the timeline), the page's own height, its list scrolling alone, up to `--size-settings-content` wide. A row plays its camera from its start less the pre-roll (`liveHref`). Task 17's catch-up review joins it here.
- **Rules** (`#/alerts/rules`) is a second capsule `Tabs` tab, for an administrator only: anyone else sees the feed alone, no tab bar, whatever the address says.

## The rules list

- First an **Armed** card: the `ArmSwitch` (its row names it and holds the (i)), "On a schedule" a `Switch` opening a `WeekScheduleField` ("Armed hours"), saved with "Save hours" (Cancel beside it). Then "Alert rules" (a section title) with "New rule" (primary) on its line.
- **A rule is a row** (`RuleRow`), `--border-width` lines between rows: its on/off `Switch` (named "<rule> on"), then its words in a column: the name in bold as a link to the editor, the server's summary in words (`summary`, the same words as "Why is this here?"), and a small line of facts, "Normal · Pushes · 3 today" (priority, "Pushes", "Pushes while armed" or "No push", the matches today). A rule switched off has its name and summary in `--color-text-tertiary`.
- **Order matters** (the first push-on rule a person opted into pushes): the row's "⋯" (`MenuButton`) has Edit, Move up, Move down and Delete, the moves of the ranked list ([settings.md](settings.md)); drag to order is left for later (a touch path and a keyboard path come first).
- **The built-in rule** ("Camera events ticked Alert") is a row among the others: its facts end with an "Event types" link (`#/settings/events`) and an (i) saying it is the box's own; its "⋯" has no Delete. Its editor shows only what the server lets change (name, priority, push, the wait, only while armed), its conditions a link to Event types.

## The editor

- `#/alerts/rules/<id>` or `/new`, in the Rules tab, setting cards top to bottom (label left, control right, [settings.md](settings.md)):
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
