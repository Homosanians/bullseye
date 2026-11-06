# Filters, subscriptions and rules

A project decision (2026-11-05), the filters rework plan (F6, R1 to R10) and the events page plan (E2). One **filter** is what the feed, the timeline's marks, Search and notifications all read; a **subscription** is "notify me about this filter"; a **rule** is an administrator's action on a public filter. Where a filter is shown and edited: [events.md](events.md). Words: [writing.md](../writing.md).

The model:
- "A list one can make and then use for viewing, for the feed, for notifications…";
- "keeping Detections and Alerts would block alarms and other larger features later without removing the basics";
- of a subscription: "So a subscription is a new thing, attached to a filter?" (yes);
- of the log: "Keep a log for pushes to see the truth";
- of Armed: "Without armed for now, decide later" and "Drop the feature for now and add it with armed";
- of a mute (2026-11-06): "only a": a mute pauses only that user's own subscription.

## One list everywhere

- **The list** (`useFilters`, `web/src/filters/`): All events and Detections first, then my filters, public and private: the pinned ones first, then in my order (`filters/places`). Hidden ones are kept out of every picker and listed apart on the Events page ("Hidden (2)"), where they are shown again. System filters (camera offline and the rest) are listed only in My subscriptions.
- **One reading, shared:** the Events page's left column, Live's Feed tab and the phone's chips (`FeedPicker`), and the grid timeline's View options ("Timeline events": Off, then the same list) read the same list in the same order (item 7). A write anywhere reads it again.
- **A choice** is `all`, `detections` or `filter:<id>`. A saved filter is every event under it (`feed?show=all&filter=`, Search's `filter=`, the timeline's marks with `filter=`). Older choices still land: `view:<id>` is that view's private filter (same id), `alerts` is Detections. Alerts is no fixed list any more: today's alert rules are public filters, placed for everyone.
- **Marks in the list:** a pin (`Pin`) on a pinned filter, `Users` on a public one, `Lock` on a private one, each with its word read out after the name (", public").
- **The "⋯" of my filters** (`MenuButton` `rowAction`): Pin to the top or Unpin, Move up, Move down, Hide from my lists; a hidden one has Show in my lists. The whole list is written each time (the route replaces it).
- **An administrator** also sees "Others' private filters", listed apart and read-only: a press shows their conditions in words (`conditionWords`), never their results, preview or Notify me.

## The editor

Under the selected filter in the left column (a sheet's top on a mid width and a phone), in a card on `--color-surface-raised`, `--radius-card`:

- **Name** (`TextInput`, 60 characters) and, for an administrator, **Who sees it**: Only me | Everyone (`SegmentedControl`). A public filter stays public (its (i) and the server's 422 say so). A built-in has neither: "A built-in list: it cannot be changed or deleted. Change the conditions and save them as a filter of your own."
- **Conditions,** each kind with its own two-way fields (the stored list is edited in place, so what the editor does not show goes back as it came):
  - **Cameras, Zones, Labels, Sources, Kinds:** `FilterFields`, the feed sheet's own sections, "Only these | Leave out";
  - **Detected objects only** (a `Checkbox`): with no label named it is any detected object, what Detections is; then **Least score**: The camera's | Own, Own opening "At least" N % (a filter only raises it; its (i) says so);
  - **Only at some hours** (`Switch`) opening the `WeekScheduleField`;
  - **Add condition** (`Select`): Stays in a zone (zones, "For at least" N s), Moving in a zone (zones), First confirmed step, Count in a zone (zones, "At least" N), Crosses a line (lines by name, Either way | A to B | B to A). Each is a card with Remove, and says **"Counted from when it was created."** (a stateful fact is known only from when its zone or line was made);
  - list, face and plate kinds come only when the server lists them;
  - **Kept as it is:** an OR group, the camera events rule's `counted`, a second condition of one kind: named, never edited here, saved unchanged.
- **Hidden cameras:** a condition holding cameras or zones I may not see says "Cameras: + 2 cameras you can't see. They are kept." The server keeps them.
- **The preview** (`useFilterPreview`), one line under the conditions: "Would have matched 12 times in the last 24 hours" ("12+ times" past the cap, "once"). The saved filter's own while the editor holds what is saved; the draft's (`POST filters/preview`) 500 ms after the last change. A busy box (429) is said calmly, the last count kept: "The box is counting other previews; trying again in 2 s.", asked again after `Retry-After`.
- **A draft is not the results:** "Not saved: the results show the filter as saved." (accent). The results follow the saved filter and the search over it.
- **Actions:** Save (primary; my private filter, or a public one as an administrator), Save as filter (any list, built-ins included: the draft with the page's search cameras, sources and kinds added; a name, and Who sees it for an administrator), Discard changes (`link`), Delete (`linkDanger`, confirmed: "The filter goes, with its subscriptions and rules. The events stay."). Built-ins have no Save and no Delete.
- **Refusals at their fields:** a 422's `name` under the name, `visibility` under Who sees it, `conditions.all[i]…` in that condition's card, `conditions` under the conditions.
- **Until the switch-over** (F5b), a filter that is still an alert rule or a view answers 409 `filter-in-use`: "**Editing comes with the switch-over.** This filter is still an alert rule or a view of the last release…", a status, never an error.

## Notify me

A section under the editor, on any filter I can read (`NotifyMe`, `filters/`): its bell heading, "You are notified: Push, critical." or "You are not notified about this filter.", and Notify me or Change, opening the subscription's fields (`SubscriptionForm`, shared with My subscriptions):

- **Channels:** Push, E-mail (checkboxes; at least one).
- **Level:** Normal | Important | Critical. Critical says "Critical arrives as important in the browser." (the owner's model: it sounds through silent mode only in the native app).
- **Break between notices** in s (empty: the camera's), **Quiet hours** (`Switch` and the week; the hours marked are quiet), **Pause** (Not paused, For 1 hour, 8 hours, 24 hours, 7 days; "Paused until …" while one runs). A mute is this pause, mine only: rules and urgent marks never stop because someone muted.
- **Stop notifying me** leaves it; one an administrator set says "Set by an administrator." and may be left when its policy is `may_leave`, otherwise the button is off: "An administrator set this subscription and it may not be left."

## Rules (administrators, public filters)

A section after Notify me (`FilterRules`): Priority (Normal | Urgent) and Keep footage, each "Add" when absent, or a card with its on/off `Switch` (its (i) says what it does), its state ("On", "Off for everyone until 6 Nov 2026, 18:00"), **Turn off for everyone** (`Select`: until turned on again, for 1 hour, 24 hours, 7 days, then Turn off: the owner's explicit switch) and Remove the rule. A change of level sends the end it has. Every change is audited (`filter_rule_changed`). The old Rules tab is gone: `#/events/rules/<id>` opens the rule's filter (same id).

## My subscriptions (Settings › Notifications)

- **My subscriptions** (`MySubscriptionsCard`): "System" first (Camera offline, Camera back online, Recorder unreachable, Storage problem, Bullseye offline: each "Off" or its words, with Notify me or Change in place), then "My filters": each filter I am subscribed to, its name a link to it on the Events page, its words ("E-mail, important · set by an administrator") and Change in place.
- **Subscriptions of others** (administrators, `OthersSubscriptionsCard`): a user (`Select`), their subscriptions with Change and Remove, and "Subscribe them to" a public filter with the same fields (no pause: that is theirs). Audited (`subscription_changed`).
- **Notices sent** (`NoticeLogCard`): mine, everyone's for an administrator (then a "To" column), newest first: Sent, Filter, Revision, Channel, Level, Result; "Older notices" pages back.
- The old matrix ("What to notify") is gone.

## Armed

Hidden everywhere until the owner decides it: no switch in the top bar, More or the Events page, no "only while armed" in any subscription. The server keeps its state and schedule.

## Audit words (`screens/logLabels.ts`)

`filter_changed` "Changed a filter", `subscription_changed` "Changed someone's subscription", `filter_rule_changed` "Changed a filter's rule". The old routes' writes keep `alert_rule_changed`.
