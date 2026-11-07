# Filters, subscriptions and rules

A project decision (2026-11-05), the filters rework plan (F6, R1 to R10), the events page plan (E2) and the owner's reviews of 2026-11-06. One **filter** is what the feed, the timeline's marks, Search and notifications all read; a **subscription** is "notify me about this filter"; a **rule** is an administrator's action on a public filter. Where a filter is shown and edited: [events.md](events.md). Words: [writing.md](../writing.md).

The model:
- "A list one can make and then use for viewing, for the feed, for notifications…";
- of a subscription: "So a subscription is a new thing, attached to a filter?" (yes); of the log: "Keep a log for pushes to see the truth";
- of Armed: "Without armed for now, decide later"; of a mute: "only a" (it pauses only that user's own subscription);
- of the editor: "is it OR or AND?", "Design sucks", "Zones is not intuitive, it should be incorporated to cameras. Either anything in the full frame or zones (OR). There should be explanations too.";
- of notifications: the Events page says what notifies me, Settings how it reaches me.

## One list everywhere

- **The list** (`useFilters`, `web/src/filters/`): All events and Detections first, then my filters, public and private: pinned first, then in my order (`filters/places`). Hidden ones are kept out of every picker and listed apart ("Hidden (2)"), where they are shown again. System filters (camera offline and the rest) are listed only on the Notifications tab.
- **One reading, shared:** the Events page's left column, Live's Feed tab and the phone's chips (`FeedPicker`), and View options' "Timeline events" read the same list in the same order. A write anywhere reads it again.
- **A choice** is `all`, `detections` or `filter:<id>`; a saved filter is every event under it (`feed?show=all&filter=`, Search's `filter=`, the marks' `filter=`). `view:<id>` is that view's private filter, `alerts` is Detections.
- **The list** holds All events and Detections like any filter: hidden and moved too (the owner's model). Pinned ones stay first; a drop that would put an unpinned one above them is refused visibly.
- **A row is one line, 32 px** (`GET filters/summary`, one read): an optional icon before the name (a bell, filled, when it notifies me; people when it notifies everyone, people added later included; the bell when both), the name on one line ending in "…" (the whole name as its title), and its count in the last 24 h at the right ("46", "999+"; read out "in the last 24 h", never "today"). No badges on rows: a filter's rules show in its editor. The highlight is inset with rounded corners and 2 px between rows, so a selected row and a hovered neighbour never touch.
- **A saved filter's results come urgent first** under "Urgent", as Alerts had them: the kept verdicts naming the filter, and from before the switch its rule's urgent matches.
- **A row** (`FilterColumn`): a press opens the filter; on a wide screen its pencil, in the count's place on hover, focus and the selected row, opens the editor in the middle column; elsewhere the editor is under it. All events and Detections first, then a separator, then my filters; "+ New filter" ends the list (a draft, on the box only once saved). **Edit list** (a sort icon in the list's head, closed by Done) is the only place for the grips (`SortableList`), pin and hide; there the hidden filters show greyed with an eye-off, and All events and Detections stay first (they may be hidden, not moved or pinned). No "⋯"; delete is in the editor, confirmed.
- **An administrator** also sees "Others' private filters", apart and read-only: a press shows their conditions in words, never their results.

## The editor: Conditions, Notify, Rules

**The editor is "When… Then…"**. Its head: the name, edited in place as its title, with no "Name" label (the title is the name) and a small labelled menu beside it, "Only me ▾" or "Everyone ▾" (Everyone an administrator's; a public filter stays public; others read the words alone), and under it the preview as one quiet line ("Would have matched 46 times in the last 24 h") with "See the matches", whose panel holds the result cards. **When and Then are each one bordered group** (the surface, a 1 px border, the card radius) with hairlines between its rows: the label at the left (secondary text), the value at the right, then a chevron on a row that opens a panel. **When:** under its heading one muted line, "All of these must match"; a row a condition ("Cameras: Gate, whole picture", "Objects: Person, 60% or more", "Schedule: 40 of 168 hours", each stateful condition, a zone condition from before as "Zone: Gate on camera Gate"); an OR group keeps "any of these" in its value; no AND between rows. "+ Add condition", a quiet link row right under the group, offers the kinds not used yet and opens the new one; nothing loose under it (what conditions mean together is said in their panels). **Then:** switch rows have the label, a short value and the switch at the right end: Notify me ("Push, important" when on, nothing when off; the value opens its panel: level, at most once every, pause, channels), Keep footage (what it does in its tooltip, no info icon on the row); panel rows: Notify others (an administrator's: "Everyone (including people added later)" or the names), Priority (an administrator's on a public filter: Normal or Urgent, and "Turn off for everyone…" in its panel). **On a phone** the editor is a full-screen sheet of its own (the filter's name its title, close at the top right, the foot held at the bottom), opened by "Edit <name>" in the Filters sheet; a row's panel opens inside it. **A row's panel** takes the editor's place under the head, with Back and Done (a full-screen sheet on a phone) and holds today's controls (`CameraPlaces`, `FilterFields`, the least confidence, `WeekScheduleField`, `DurationField`). A 422 at a condition opens its panel. **The foot**, held at the bottom, 16 px under Then, the rows' side gutters, no line above it: "Delete filter" (trash), a quiet secondary-text link, at the left, only where I may delete it (none on a built-in, none on a public filter but an administrator's); at the right "Save as copy" (copy), a quiet link, then after an edit "Discard" (secondary, puts the stored filter back), then "Save" (primary): off at rest, on after an edit, busy while saving, then off again (README rule 23). On a phone, beside Save and Discard, Save as copy waits until the edit is saved or put back; a built-in keeps it. Red only in the delete confirmation, whose button is busy until the box confirms.

Under the selected filter (a built-in's folds until "Conditions, Save as copy, Notify me" is pressed; on a mid width and a phone, at the top of the Filters sheet), in a card on `--color-surface-raised`:

- **Name** and, for an administrator, **Who sees it**: Only me | Everyone. A public filter stays public. A built-in has neither, and says how to make one of your own.
- **Conditions,** with how they combine said everywhere (owner: "is it OR or AND?"):
  - "Every part must pass; inside a part, any of its ticks." under the title; **AND** between parts; each list of ticks says **Any** (nothing ticked: it limits nothing), **Any of these** (Only) or **None of these** (All except); each list has **All** and **None**.
  - **Cameras** (`CameraPlaces`): "Pick cameras. For each, the whole picture or only some zones. An event on any picked camera counts." Each camera a checkbox; ticked, **Whole picture** (the default) or **In zones** and its zones ("any of"). A camera with no zones is the whole picture, with "Draw zones" for an administrator. Across cameras it is OR: "Fence, whole picture or Dune, in the Dune zone". Stored with the own conditions (`places.ts`): whole-picture cameras alone are one `camera` condition; with zones, one `any_of` of a group per camera. No separate Zones section, no "By name": an older filter's separate zone condition is shown as it is, "Edited elsewhere, shown as a condition: kept as it is", with "Pick these zones per camera" where it converts (zones by id: the same events); zones by name or left out stay read-only. It is never lost.
  - **A zone condition from before** (a filter written before zones were per camera) is said plainly in the Cameras panel: "This filter also has a zone condition from before: Gate, zone Gate. It's kept.", with "Move it into the camera list" when each zone has its camera.
  - **Objects** (the labels; "Detected objects only" keeps an object condition with none named: any detected object), its **Least score**: The camera's | Own ("At least" N %, its (i): a filter only raises it). **Event types**, **Sources**: "Only" | "All except".
  - **Schedule** (a `Switch` opening the week): only events at these times count.
  - **Add condition**: Stays in a zone ("Stays at least", a `DurationField`), Moving in a zone, First confirmed step, Count in a zone, Crosses a line. Each says **"Counted from when it was created."**: its facts are written as tracks go, so a zone or line knows them only from when it was made, and the past before that is not counted. Remove on each.
  - **Kept as it is:** an OR group of another shape, a second condition of one kind: named, saved unchanged. (`counted`, the retired built-in camera events rule's, is read the same way on a filter that still holds it; the camera alarms conversion wrote every built-in's as explicit sources and kinds.)
  - **Under the conditions:** the filter in one plain line ("Fence; Walkway zone; person, vehicle or animal"); "The same object must be in the zone and have the label." when both are set; "Walkway is on Fence, so the camera tick adds nothing" when a ticked camera is implied by a ticked zone; hidden cameras ("Cameras: + 2 cameras you can't see. They are kept.").
- **The preview** (`PreviewStrip`): the count as a headline, "Would have matched 46 times in the last 24 h" ("once", "1,000+"), over the newest matches as the Events results' cards (`ResultCard`: picture, time chip, camera); a card opens the player. A skeleton while counted; "No matches in the last 24 h"; a busy box (429) said calmly, "The box is counting other previews; trying again in 2 s.", the last count kept. The draft's (`POST filters/preview`) 500 ms after a change, the saved filter's own otherwise.
- **Conditions this screen can't read** (another version or kind): "This filter uses conditions this screen can't edit."; a save sends the name only and the server keeps them; no Save as. A save that changed no condition leaves them out too.
- **Save as is refused on a filter cut to what I may see** ("A copy can't take the cameras you can't see: ask an administrator."): a copy would widen to any camera.
- **A draft is not the results:** the results stay the filter as saved; Discard and Save in the foot say there are changes, with no line of their own.
- **Actions:** Save, Save as copy (any list: the draft with the page's search added), Discard changes, Delete (confirmed). 422s at their fields. Until the switch-over (F5b) a filter still a rule or a view: "**Editing comes with the switch-over.**", a status.
- **Notify** (`NotifyMe`): "Notify me" on or off; on, its words ("Push, critical, set by admin") and the one subscription editor (`SubscriptionForm`): **Level** Normal | Important | Critical ("Critical arrives as important in the browser."), **At most once every** (a `DurationField`; empty: the camera's), **Pause**, and under **More** the channels (Push, E-mail: an override of Settings' channels per level). No quiet hours here: they are the user's, in Settings. One an administrator set may be left when its policy is `may_leave`; otherwise the switch is off and says so. **An administrator** on a public filter also has **Notify others**: "Notify everyone" stores the audience on the box ("Everyone (including people added later)": a user made later is given it, one who left stays out), or users ticked and "Save who is notified" ("Chosen: Ann, Ben"; ticking every name by hand is still chosen): subscriptions set by admin, `may_leave`.
- **Rules** (administrators, public filters; `FilterRules`): Priority (Normal | Urgent) and Keep footage, each "Add", or its `Switch` (its (i) says what it does), its state ("Off for everyone until 6 Nov 2026, 18:00"), **Turn off for everyone** with an end, Remove. Audited.

## The Notifications tab (`#/events/notifications`)

- **What notifies me:** "System" first (Camera offline, Camera back online, Recorder unreachable, Storage problem, Bullseye offline), then my filters' subscriptions, each a link to its filter and editable in place with the same `SubscriptionForm`.
- **Subscriptions of others** (administrators): a user, their subscriptions each "Their own" or "Set by admin", "Subscribe them to" a public filter. A change keeps who set it and its policy (the server's own rule).
- **A result of a saved filter** says why in one plain sentence, commas only: "Matches Gate: camera Gate, person, in its zone." (never a chain of semicolons), and offers "Pause notifications 1 h" when the filter notifies me.
- **Notices sent:** mine, everyone's for an administrator ("To"): Sent, Filter, Revision, Channel, Level, Result.

## Settings › Notifications: how notices reach me

This device and my devices (remove; test push), my e-mail address, and for an administrator the box's pushes, offline time and mail server. Nothing that decides what notifies stays in Settings. Channels per level, quiet hours and "Pause all until" wait for their server store.

## Armed

Armed was removed; filters and their rules do its job. There is no switch, no arming schedule and no "only while armed": a rule that pushed only while armed now always notifies, and quiet hours, a pause and a filter's time conditions stand in for it.

## Do and Don't

The page draws each pair on the shared `DoDont` (Patterns › "Filters: Do and Don't"); a Don't is a failing test (README rule 19).

- **A row's actions.** **Do:** pin and hide in Edit list; delete in the editor. **Don't:** a "⋯" on the row ("Design sucks": a row opens on a press).
- **What a row says.** **Do:** the bell or people, the name, the count. **Don't:** "Normal · Pushes · 0 today" (middle-dot meta lines say nothing).
- **Order.** **Do:** a grip, dragged (`SortableList`), in Edit list. **Don't:** Move up / Move down in a menu.
- **A list of ticks.** **Do:** All, None; Any / Any of these. **Don't:** ticks alone ("is it OR or AND?").
- **A duration.** **Do:** `DurationField` (sec, min, hours). **Don't:** a bare seconds input.
- **The preview.** **Do:** a headline count over result cards. **Don't:** one line of text ("ugly typography with no pictures").
- **Words.** **Do:** Schedule, Objects, Event types, Only / All except. **Don't:** Hours, Labels, Kinds, Only these / Leave out, Matches (strange labels).
- **Event types.** **Do:** a pictogram on every kind. **Don't:** grey bullet dots.
- **Where.** **Do:** each camera: whole picture or some zones. **Don't:** a separate Zones section ("Zones is not intuitive, it should be incorporated to cameras").

- **Room to edit.** **Do:** a wide screen edits in the middle column, in place of the results ("Back to the results"), its parts in two columns from 1280 px; the left column keeps the list, the row marked "Editing". **Don't:** the editor squeezed into the left column, its switches cut off (the owner's look at 1750 px).
- **Zones by name.** **Do:** "Dune on Dune". **Don't:** a zone's id ("zone-gate").
- **A picture's own words.** **Do:** the mock's picture words at the top, clear of the card's kind chip. **Don't:** words under the chip, read as "Person 14Z".
- **A drop the list refuses.** **Do:** the row dashed in the danger colour, "Pinned filters stay first" said, then put back. **Don't:** a row that snaps back unexplained.

- **A row on one line.** **Do:** the icon, the name ending in "…", the count; the pencil in the count's place on hover, focus and the selected row. **Don't:** the count on its own line, a badge and "0" on a second, "Hide the conditions" or "Editing" under the row.
- **Icons over a row's end.** **Do:** one slot at the right: the count, or the pencil in its place. **Don't:** icons laid over half a badge ("Keeps f…", the owner's look at 1750 px).
- **A squeezed name.** **Do:** one line, the name taking the room the count leaves, ending in "…". **Don't:** the name cut to a few letters beside its badges ("Obj ec…").
- **The column while editing.** **Do:** the same left column (`SearchFilters`' column: its width, inset and edge) whether a filter is edited or not; the rows stand where they stood. **Don't:** a bare column sized by its rows, the selected row bleeding past its edge.
- **Search while editing.** **Do:** the list, then "+ New filter"; the search's Time, Cameras and Event type put away while a filter is edited. **Don't:** two camera lists on screen at once.
- **When… Then….** **Do:** one row a condition or action, in a bordered group with hairlines, its value on the row and a chevron, its panel a press away. **Don't:** every condition's fields at once, a long form; rows with heavy AND dividers and loose notes ("camera Gate, person, in the Gate zone", "The same object must be…") under "+ Add condition".
- **Plain sentences.** **Do:** "Matches Gate: camera Gate, person, in its zone."; "This filter also has a zone condition from before: Gate, zone Gate. It's kept." **Don't:** "Gate: Gate; person; its zone"; "Zones: Gate on Gate. Edited elsewhere, shown as a condition: kept as it is."
- **Highlights apart.** **Do:** inset, rounded highlights 2 px apart. **Don't:** a selected row and a hovered neighbour merged into one block.
- **Edit list.** **Do:** grips, pin and hide only in Edit list, from the list's head, closed by Done. **Don't:** grips, pin and hide on every row at rest.
- **AND.** **Do:** inside a panel's lists, one thin rule with AND at its middle, between two parts; between When's rows, hairlines only ("All of these must match" said once). **Don't:** AND trailing a list or leading another.
- **Rules.** **Do:** Priority one Normal | Urgent (normal is no rule); Keep footage one switch; one "Turn off for everyone…" that opens its end. **Don't:** a switch, "On.", a segmented control and "Remove the rule" for one choice.
- **Least confidence.** **Do:** "Only events with a detected object", then "Least confidence: Camera's default | Custom", the value only for Custom. **Don't:** "The camera's | Own".
- **Actions and preview.** **Do:** the preview's quiet line under the name; the foot at rest Delete filter, Save as copy and a disabled Save; after an edit Discard and Save; Save busy while saving. **Don't:** a line over the foot, "No changes" or "Not saved: …", a red Delete on the foot; Save in the middle of the form.
- **Counts say their window.** **Do:** "46" with "in the last 24 h". **Don't:** "today" (the server counts the last 24 h).
- **No locked built-in among my filters** (F8 item 7). **Do:** "Camera alarms", an ordinary public filter: its sources and kinds as When rows, Delete filter for an administrator only, its Notify and Keep footage under Then. **Don't:** "Camera events ticked Alert" in the list with "Kept as it is: Counted by the camera events rule" and a Delete filter that answers "A built-in filter cannot be changed or deleted" as a red line.
- **A refusal.** **Do:** a refused save or delete marks its button (`Button` `saveFailure`: the danger ring, the reason on its tooltip and in its description, said once in a hidden region); a delete the box refuses for good (403, 409) loses its link once the mark's time is over. **Don't:** a red text line in the foot; a Delete link offered where I may not delete.

## Audit words (`screens/logLabels.ts`)

`filter_changed` "Changed a filter", `subscription_changed` "Changed someone's subscription", `filter_rule_changed` "Changed a filter's rule". The old routes' writes keep `alert_rule_changed`.
