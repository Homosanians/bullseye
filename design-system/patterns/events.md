# The Events page: Search and the feed as one page

The events page plan, 2026-11-06 (E-R1 to E-R6), on a project decision (a filter is one entity: the feed, the timeline's marks, Search and notifications). It replaces the Alerts page and Search; their old rules point here. The filters themselves, the editor's conditions, Notify me, Rules and My subscriptions: [filters.md](filters.md). Words: [writing.md](../writing.md); the feed's own rows and filter sheet: [live-timeline.md](live-timeline.md).


- on the Alerts page at about 1750 px: "Space utilization is kinda such at this page. Wide rows and blank space on the right";
- he chose "List + player", then: "Maybe it could such be a search page with integrated filters editor";
- after the comparison with other VMSs: "Ok, one page sounds really good. Plan and build it".

## The page

- **One page, "Events",** at `#/events`, second in the rail (Lucide `ListVideo`): Live, Events, Recordings, Devices, Cases (Plates and Automations join when built, [layout.md](../layout.md)); Settings, Logs and System at the bottom (`areas.ts`). On a phone the bottom bar is Live, Events, Recordings, Devices and More: Devices took the place Search left.
- **Old addresses land on the same results** (E-R1; `legacyEventsHref`, `redirectOf` in `areas.ts`), put in place without a new history entry:
  - `#/search?…` is the same search: its list (`show`, All events when it named none) and its conditions, the last 24 hours when it named no range. The Footage tab was never built: `tab` and its own parts go.
  - `#/alerts` is the list chosen last, as the Alerts page opened; `#/alerts/rules…` and the older `#/rules…` (`RENAMED_AREAS`) are `#/events/rules…`, the old Rules tab's addresses: `rules/<id>` opens that rule's filter (same id), `rules` and `rules/new` the list chosen last. Alert rules and automations are never one page.
- **The address** (`eventsAddress.ts`): `?show=detections|all` or `?filter=<id>` names the list; Search's conditions follow it (`range`, `camera`, `source`, `type`; a range not named is any time). `#/events` alone opens the list this user chose last on this browser. An older `?view=<id>` is that view's filter, `?show=alerts` is Detections.
- **Two tabs:** Events, and Notifications (`#/events/notifications`: everything that can notify me, grouped, and the notices sent; [The Notifications tab](#the-notifications-tab)). The administrator's Rules are a part of a public filter's editor.

## Three columns, two, one (E-R2)

The layout comes from `breakpoints.ts` (`useEventsLayout`), said in `data-layout`; the style sheet repeats no width. Each column scrolls alone.

| Width | Layout | Left | Middle | Right |
|---|---|---|---|---|
| 1024 px and up (`DESKTOP_QUERY`) | `wide` | the filter column (`--size-filter-sidebar`, folds): the filters with the selected one's editor, the time, cameras, event type | the results | the player pane, at least `--size-side-panel`, taking 2 parts of the room to the results' 3 |
| 600–1023 px (`TABLET_QUERY`) | `mid` | — (a sheet behind Filters) | the results, half | the player pane, half |
| under 600 px, and a screen that cannot say its width | `narrow` | — (a sheet) | the results, as rows | — (a result opens the player's sheet; a dialog where there is no phone) |

At 1750 px the page fills the width: lists and conditions, results, and an event playing, with no wide empty rows (the owner's walk).

## The left column: a list and an editor, not a select (E-R3)

- **The filters** first (`FilterColumn`, `web/src/filters/`; [filters.md](filters.md)): All events, Detections, then "My filters", public and private, pinned first and in my order, each a button (`aria-current` on the one shown, `--color-surface-selected`, bold) with its "⋯" (pin, move, hide); "Hidden (N)" apart; for an administrator "Others' private filters", read-only. On a mid width and a phone they are the feed's picker in the header (a `Select` "Show"; chips on a phone), the same list.
- **The selected filter's editor** sits under it (on a mid width and a phone, at the top of the Filters sheet; folded on a built-in until asked), as "When… Then…": the name and the preview's quiet line, When (a row a condition), Then (Notify me, Notify others, Priority, Keep footage), each row's panel a press away, and Delete, Save as copy and Save in its foot ([filters.md](filters.md)).
- **The search** under them: Time (`TimeMenu`, below), then Search's cameras and event types (`SearchFilters`, the tree under its group). "Clear filters" at its foot.
- **Choosing a filter shows its rows**, as the feed lists them under it: any time, newest first, each row once by its id. **The filter is the base and the search an unsaved narrowing of it**: another filter keeps the search ("Person, Gate, Yesterday" stays from one to the next).
- **All events never lists a camera's status reports** (its CPU usage, a restart, a clock sync): they are in Logs, never in the feed. The owner: "cpu usage is not selected for detect nor keep but its in the all events". The box's own events (a camera offline, storage) stay in All events.
- **Changing a search condition makes it a search** over the events-search route under the filter (`useLiveSearch`, `filter=`); setting them back shows the filter as it is.
- **An edit of the filter not saved is a draft:** its preview follows it, the results stay the filter's as saved, and the foot's Discard and Save say it is not saved (no line of its own); no route lists events for conditions not saved.
- **The time menu** (`TimeMenu`, `screens/search`): everything in it is in **the box's zone** (`time.zone`, through `useBoxFormat`), never the browser's: Today, the days, their edges and the words. The Time field is a `SelectField` with the range in short words ("Last 24 hours", "5 to 10 Nov", "5 Nov, 20:00 to 10 Nov, 02:30", both years when it crosses one: "29 Dec 2026 to 2 Jan 2027"; the whole in its title), and it opens a `Popover` (a dialog, `onTabOut`), a `BottomSheet` on a phone (`PHONE_QUERY`, as `DatePickerPopover`). **Days come first**: "Days", a `SegmentedControl` "From 5 Nov | To 10 Nov" over one inline `DatePicker` named for the end it sets ("Pick the first day", "Pick the last day"), the days between the ends marked (`span`, "in the range" read out). It opens with the focus on the first day; picking it moves on to the last day with the focus still in the grid (the grid is never remounted: `focusRequest`). Then the optional Start time and End time, typed on the box's clock ("20:00" or "8:00 PM", its example as the placeholder; empty is the whole day), and "Show these days" (`primary`), which applies and closes. It stays off while the pick is no range, and the field at fault says why: a time that is no time, a time the clocks skip that day, or "The end must be after the start." on the end. A days-only range runs from the first day's start to the start of the day after the last, in the box's zone, and reads back as days. **Quick ranges** stay under it as a `Select` in the menu (one of seven: Any time, Last hour, Last 24 hours, Today, Yesterday, Last 7 days, Last 30 days) that applies at once and closes the menu; with days chosen it shows "The days above" as its muted `placeholder`, never as a disabled option. **Don't:** days behind a "Custom…" option of a `Select` and a modal (the owner did not find it); a calendar that loses the focus when the first day is picked.
- **The header** over the results: the filter's name (wide) or the picker, then on a mid width and a phone Time and Filters (its count), and the list | grid switch. The feed's own Filter sheet and "Save as view" are retired here: the editor holds those conditions, and **Save as copy** keeps a search from any list.

## The results (E-R4)

`EventResults` as Search had them: the count, day headings, list | grid, live rows while the range reaches now (`fresh` arrivals), Alerts in the accent and Detections muted (`.days[data-show]`), urgent alerts first under "Urgent". On a phone they are rows. The result playing has `aria-current` and `--color-surface-selected`.

- **More results come by Load more, never a cap**: a secondary "Load more" button under the results, as in Logs and Notifications sent, `waiting` while its page is on the way (busy past the delay, its words kept); the next page also loads as the end of the list comes into view. Each page is asked by the server's cursor (the last result's id as `before`, the range fixed by the first page), so no result shows twice and none is skipped, however many pages are loaded. **Don't:** "Showing the first 500 results. Narrow the time range or filters" in place of the button.

## The player pane (E-R5)

- **The selected result plays in the page**: `QuickPlayer` with `frame="pane"`, the same player as the dialog and the phone's sheet (`ClipPlayer`, [components.md](../components.md)): its clip window with the camera's pre- and post-roll round the whole event, played from the lead-in before it, the scrub bar with elapsed / length beside it, one playback row (play, frames, speed; sound and quality on the right), and in the pane's header previous and next (`[` `]`), the clip's download and "Open in timeline" (the camera at that moment): [components.md › Player controls](../components.md#player-controls), its Do and Don't on the page.
- **Under it, the details and actions** (`EventDetails`, a `KeyValueList`): When, Length, What (kind, source), an alert's Rule ("Critical, Front door people"), Label, Confidence; for an alert row of an older release its "⋯" (Why is this here?, Mute this rule for 1 h, an administrator's Edit its filter; `useAlertActions`, the feed's own). On a phone the sheet holds the alert's "⋯" under the player.
- **Why is this here?** (nothing more kept per event; the panel, the approved mockup of 2026-11-08): under a result of a saved filter, one quiet disclosure link with its chevron (`Collapsible` `variant="link"`); closed, it is all the pane shows of it. Opened, the server works the event out (`GET events/{id}/explain`) and the section shows, from `explainPanel`:
  - one muted line, "Matches Dune", with ", checked against it as it is now" when the filter changed after the event;
  - **Conditions**: a bordered group of rows (`FactList` and `FactRow`, components.md, drawn as the filter editor's groups, not a third row style): an icon, the condition on the left, what the event had on the right in secondary text ("Camera" "Dune", "Person, vehicle or animal" "89%", "In its zone" "Dune", "Moving" "Counted at the time"). A tick (success) for matched, a cross (danger) for not matched, a clock (muted) for a stateful condition (stays, moving, first step, count, line) counted at the time, never guessed; each icon is named for a screen reader. A camera I may not see is counted ("1 camera you can't see"), never named; a filter this release cannot read, or one with no conditions, is one note in the group;
  - **What happened**: the same rows for each notice I may read (an admin: everyone's, by name: "Push to you", "E-mail to vic"; a channel this release does not know is "Notice to you") with a bell, or a bell off for one that did not go, and how it went in plain words (`noticeReason`: Sent; On its way; Not sent yet: it did not get through, it will be tried again; Not sent: it did not get through and will not be tried again; with the delivery settings' word first: Not sent: paused, Not sent: quiet hours, Sent silently: quiet hours), never a result code. A held-back notice says what held it, with the numbers the box stored then (`heldWords`): "Not sent: a push about this camera went 3 min ago (break between pushes)", the filter's own break, "the same kind of push about this camera went 3 min ago (at most one every 5 min)", "Not sent: the hourly limit of 60 notices was reached", "Not sent: no longer wanted when it was tried again"; "Not sent: held back" only for a row with no reason. A notice that reached no one is its person alone, "You" or "inna", and "Not sent: no way to reach you (no phone or e-mail set up)" or "(every channel is off for normal notices)". "Notices" "None sent" when there were none; "Urgency" "Critical" when it was critical in this filter; "Footage" "Kept as event footage" with a save icon when it keeps footage. A delivery or reason this release does not know is "Not sent", never its code. **Don't:** an id or code in a row ("No_channel to inna", "Email" from `push`/`email` capitalised); a number this app made up rather than the box's; a row with a name and no value ("FootageKept" when copied);
  - **"Pause notifications for 1 h"**, its last line, a quiet link with a bell off, when the filter notifies me ("Notifications paused until 18:00" once paused). It is the panel's, never the pane's.

  While the answer comes the chevron turns into the busy spinner past `--motion-busy-delay` (README rule 24): no status line. An error is one quiet line. No middle dots.
  **Do:** a row per condition with its tick, cross or clock; a row per notice with its plain reason. **Don't:** bare paragraphs ("Camera Dune: yes." one under another), nor "Matches Gate: camera Gate, person, in its zone." (one sentence of the filter that cannot say what did not match), nor "Working it out…".
- **The player waits on its control**: switching event, quality or position keeps the last frame on screen (`usePictureHold`, and across events the frame the pane keeps, `holdFirstPicture`), and past `--motion-busy-delay` the shared busy spinner shows over that frame (`usePictureBusy`, the picture `aria-busy`) until the picture plays or is ready; the play button never waits: Pause and Play always answer; caught up with an event still going on, its picture is up: no spinner and no line. No "Loading…" nor "Waiting for footage…"; no footage and a recording that cannot play are said as before: they are not loading.
  **Do:** the last frame, and the spinner over it. **Don't:** "Loading…" under the picture; a busy play button that refuses Pause.
- **The selection** (`useSelection`): the first result shown (the newest; urgent first where the feed orders so) is selected on open and for each new list or search; Up and Down move it, never while the focus is in a field, a slider, a menu or a list of its own, nor under a dialog; the row comes into view. A live update keeps the selection on its result while it is listed; when it goes, the first is selected.

## The Notifications tab

On the flat "What notifies me" list: "looks terrible". The approved design (`screens/events/NotificationsTab.tsx`, `notificationRows.ts`):

- **The head:** the title "Notifications"; at its right a search icon button, shown only past ten rows (it opens a `SearchField` under the head), and a `SegmentedControl` "Filters | Cameras".
- **Groups,** each a small secondary heading over one bordered list with hairlines between its rows: "The box" (the box's own notices: camera offline, back online, the recorder not answering, Bullseye offline, storage) first, then the filter groups as every filter list draws them (`filters/filterGroups` `filterSections`: the box's `group` and `groups`, System, Mine, Shared, Other people's and any a module adds). Someone else's private filter can never notify me, so it is not listed. An empty group is left out.
- **"Cameras":** the same rows under each camera's name, everything that can notify from it (a filter with no camera condition under every camera); the box-wide notices (recorder, Bullseye, storage) stay in "The box" at the top.
- **A row** is `SwitchRow`'s list form (52 px; 64 on touch):
  - an `IconTile` before the name for the box's own notices only; a user's filter never has an icon;
  - the name in plain words, never a raw id;
  - System lists All events and Detections only. A system filter of one event kind (on a box after Camera alarms, our detector's old `server_analytics.<label>` rows) is not in the design: it is listed only while I am subscribed to it, then by its kind and source, "Person (Bullseye detections)", so two sources never read alike;
  - under it the urgency in secondary text, then the channels only when the subscription has its own ("Normal, e-mail only"), then a pause; "Off" with none;
  - at the right the last time it fired, small and muted ("22:14" today, "12 d" before, nothing when never), then the switch (subscribed or not; on is Normal by the level's channels in Settings);
  - a row that is off is quieter: its name secondary, its tile grey.
- **A press on a row opens its `SidePanel`:** docked on a wide screen, the whole screen on a phone. (`screens/events/NotificationPanel.tsx`)
  - the name as its title, "3 today, last at 14:02" under it ("Nothing sent yet" when none);
  - one bordered group of calm label and value rows (`SwitchRow` "Notify me", then `PanelRow`s): Urgency, Channels ("As in Settings (Push, E-mail)" or "Custom: E-mail"), At most once every ("1 min, the camera's" or its own). A press on a row edits it in place under it (the segmented control, the "Custom for this filter" switch and channel ticks, a `DurationField` that shows its value), and each change saves itself as a settings row does: no Save button; a refused save marks its control (`useSaveFailures`);
  - then "Send a test" (`POST subscriptions/{id}/test`, to me only, marked as a test) and "Pause 1 h" ("Resume" while paused): two equal secondary buttons side by side, text only, their state on the button itself (busy, "Sent", a refused one's ring and reason);
  - last a plain link "Edit the filter", no "›".
  **Don't:** the whole subscription form with its own Save, a "Level" label, a duration field cut to "The came…", or the two actions as faint text links.
- **No status text:** nothing while the list is read, no "Loading…"; an empty list is the `EmptyState`.
- "Notifications sent" and, for an administrator, "Subscriptions of others" follow the list as before.
  - "Subscriptions of others": "User" and "Subscribe them to" are settings rows (`SettingRow` with a `Select`), the label left and the select right, as in Settings. **Don't:** a select across the whole card with its label above it.

**Do:** groups, plain names, the urgency under the name, a muted time and a switch at the right. **Don't:** one flat list under "What notifies me" with raw names (`server_analytics.person`), "Push, normal" on every row and "Change" or "Notify me" links.

## Rules and the editor

- **The old Rules tab and its rule editor are gone** (E2): a rule is a public filter's Rules section (priority, keep footage, on or off for everyone with an end), and the conditions are the filter editor's ([filters.md](filters.md)). "Make this an alert rule" went with them; Edit rule in an alert row's "⋯" is "Edit its filter".
- **Armed was removed**; filters and their rules do its job. No switch in the top bar, More or this page, and no "only while armed".

## Zones and the rules

- **An alert zone's labels and hours are its rule's** (15f): a saved alert zone with a rule shows, in place of "Look for" and the schedule, one row "Alerts": "Through the rule Gate", and for an administrator "Edit its filter" (a link to the rule's filter on this page), its (i) saying why. A new alert zone keeps both until it is saved: they make its rule.
- Settings › Events: Bullseye's Alert column reads **"By rule"**, a link to this page for an administrator, words for anyone else.
- **Health items are warnings** (1d question 15: an alert is a rule's match): the Devices filter "Warnings", "With warnings", the badge "Warning" / "2 warnings" (its glyph alone, the words in its name, beside a docked panel and on a tablet, where the name column is short), the System cards' "With warnings", Settings › System's table "Warnings".
