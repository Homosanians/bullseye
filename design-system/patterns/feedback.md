# Feedback: saving, toasts, loading, empty and error

How the app answers an action. Quiet, where the eye already is, and gone when it has been seen.

## Saving

| Where the action is                                        | Confirmation                                                                                                                                                                                                                                                                                   | Never                                                      |
| ---------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------- |
| A settings layer (pages, a camera panel)                   | The sticky save bar (Save, off at rest and busy while saving, Discard after an edit; patterns/settings.md "Save model", README rule 23). On success Save goes off again and a hidden `Status` says "Settings saved"                                                                            | A line under the form; a toast that only says it was saved |
| A card with its own Save (mail server, notification rules) | The button: `Button confirmed` with `useConfirmation().confirm('Saved')` shows a check and "Saved" for `CONFIRMATION_MS`, then its label again                                                                                                                                                 | A "Saved." paragraph                                       |
| A one-shot action button (Sync now, Send test)             | The same `confirmed` word on its button ("Synced"); a result that carries information ("A test e-mail was sent to your address.") stays as one quiet line beside the actions                                                                                                                   |                                                            |
| A copy of shown text (a link, a fingerprint, a name)       | `CopyButton` / `NameChip`: the control itself shows a check and "Copied" for `CONFIRMATION_MS` at the same width, then its content again; without a clipboard, "Select and copy" there and the text selected (a separate "copied" line is worse than the button itself saying it for a moment) | A "Copied." line under the actions                         |
| A field saved on blur (case notes)                         | Nothing visible; a failure is said under the field and the typing stays                                                                                                                                                                                                                        |                                                            |

- Every confirmation is also said: a `Status` (polite live region). When the button or the toast shows it, the `Status` gets `className="sr-only"`.
- **An empty `Status` or `ErrorAlert` takes no room** (a card ended in 24 px of nothing). They stay mounted to be announced; `base.css` takes an empty `[role=status]` or `[role=alert]` out of the flow, so a column gives it no gap. Never reserve space for a message that is not there.
- A failure is always visible, next to what failed, with what to do ("Try again"), and takes the focus only if the person must act.
- A destructive action confirms first (`ConfirmAction` / `ConfirmDialog`), never after.

## Toasts

`ToastRegion` (always mounted) at the bottom right, over panels (`--z-toast`), above the bottom bar on a phone. A title in bold and rows; dismissed after 4 s for a plain confirmation, 8 s when it holds something to read or act on (a name, a link), held while pointed at or focused. For a result that happened away from where the person looks and tells something new: a camera added, a clip added to a case (with the way to it), a clip made. Never for a save that only took: Save's own state says that (README rule 23). Never for an error that needs an action, never more than one at a time per screen.

## Loading

- **First load of a list, table, grid or picture:** a skeleton in the shape of the content. Rules, verbatim:

### Skeleton (`.skeleton`, `Skeleton`, `SkeletonGroup`)

Skeletons, and in the design system. A skeleton stands where event data is on its way, in the shape of what will come, so the screen does not jump when it comes. Not measured from references (the reference shows no loading states).

- **A bone** (`Skeleton`, in `web/src/components/Skeleton.tsx`) is a block in `--color-skeleton` with `--radius-control`. A lighter band in `--color-skeleton-sheen` sweeps across it from left to right every `--motion-skeleton`. The shapes:
  - `line` stands for a line of text. It is as tall as 14 px type (`--font-size-md`), centred on its 20 px line, and as wide as it is given.
  - `block` stands for a picture or a box, at the size it is given.
  - `round` stands for a pill or a dot, with `--radius-round`.
- **Neutral, never the accent.** A skeleton can't be taken for footage, a mark or a selection. The time scroller's coverage skeleton follows the same rule.
- **Reduced motion:** under `prefers-reduced-motion` a bone is a still block in `--color-skeleton`, with no sweep.
- **A group** (`SkeletonGroup`) holds the bones of one place: a table, a list, a grid of cards. It is a group named by the place ("Events", "Results", "Presets") and `aria-busy`, which is all a screen reader hears of the wait (README rule 24); its bones are hidden from screen readers. No loading words, not even hidden ones.
- **Laid out as the content.** The bones sit in the rows, cards or lanes of what will come, at their sizes, and about a screen's worth of them (8 rows or cards):
  - The Logs table and its phone cards.
  - The Events page's results (Search's), as rows or as cards depending on the view.
  - The Detections tab of one camera's time panel: rows of a picture and two lines, as its rows (`DetectionList`).
  - A result's picture (`StillImage`): the whole 16:9 slot is a skeleton while its picture is on its way, **including while its recording is still being written** (Bullseye's 409, as for a new event from the socket; new events in Search showed nothing, not even a skeleton): the slot asks again every 10 s while on screen (`STILL_NOT_YET_RETRY_MS`) until the picture is there. A moment with no recording shows the picture kept of its object, where the list names one; every other slot with no picture (none kept, busy, failed) is the dark empty slot ([components.md](../components.md), `StillImage`).
  - A card of settings read from a camera (`SettingRowsSkeleton`: a stream's card, its audio card and the wanted camera settings in the Streams tab): the card with its title and its buttons, off, and a label and a value for each row to come, on the rows' own grid, with a bar for each line of text over them. **Do:** a skeleton in each card. **Don't:** empty cards under a `Refresh` that turns with no one having pressed it.
  - The timeline's marks: a lane `--size-mark-pill-width` wide (`--size-mark-pill` high on a scale on its side), in the marks' place, over the part of the view whose events have not come yet.
  - Only the first load of a list is a skeleton. A new search keeps the last results dimmed and busy, and "Load more" says so on its button.
- **Not after a failure.** A failed load shows its error and Try again, never a skeleton that waits for ever.

### On screen first (the Events page's results)

Search is the Events page now ([events.md](events.md)); this holds for its results.

In Search, the pictures in view load and draw first, then the rest.

- **Pictures.** Every result's picture is asked for, and none is cancelled by scrolling:
  - first those whose picture shows on the screen, from the top of the screen down;
  - then the rest, from the top of the list down, at most `STILLS_IN_FLIGHT` (3) at a time.
  - Scrolling only changes a picture's turn.
  - At most `STILLS_AHEAD` (100) pictures off the screen are fetched ahead of being looked at, so they never push what was just seen out of the 200 the browser keeps (`STILL_URLS_KEPT`).
  - A request stops only when its result leaves the page, for example after a new search.
- **Drawing.** Where a mouse scrolls the list (`hover: hover` and `pointer: fine`), a result far off the screen is not laid out or painted until it nears it (`content-visibility: auto`), and holds about a result's height meanwhile: 80 px for a row, 140 px for a card.
  - A touch screen draws every result: a phone kept skipping results that had scrolled onto the screen, and a row showed only its background. Its pictures still load on screen first.
  - A result under the pointer, with the focus or its menu, or just arrived is always drawn in full, so its grown picture or menu is never clipped.
  - **Do:** skip drawing off-screen results only inside the fine-pointer media query. **Don't:** `content-visibility: auto` on a list a phone scrolls.
  - Pictures decode off the main thread (`decoding="async"`).

## Busy

A wait lives on the control that started it: [README rule 24](../README.md). Its label stays, it ignores a second press from the first moment (`Button` `waiting` drops its clicks: no guard in the screen), and past `--motion-busy-delay` it turns busy. A player's wait is the exception: its spinner is over the last frame (`usePictureBusy`), and play/pause always answers. A first load nobody started shows nothing, or its skeleton. A whole-screen spinner is never used.

- **A late answer never replaces a control in use.** A page draws its settings as soon as they are read, and other answers (the updater's state, the cameras, the AI host) come after. Such an answer may add to the page and change a control's state, but the control itself stays the same one, with its focus and what is typed. A choice that depends on an answer not in yet is disabled until it is. **Do:** the Updates card's settings, the same fields before and after the updater answers. **Don't:** a half-typed number and its focus lost because the cameras were read; "Install" offered for a moment on a server with no updater.
- **Today's buttons that wait**: Load more (Logs, the Events page's results, the Feed, System's health History, Intelligence's re-analysis runs), Export video (the clip bar), Find, Scan my network, Trust this certificate, Proceed and Start recording (adding a camera), Trust the new certificate (a camera's overview), Turn on audio, Apply and Apply and continue (stream and audio tuning), Refresh (a camera's reads, once it is pressed; the first read is the cards' skeletons), Check connections (Network), Run the test (the PTZ self-test: its consent dialog stays, Cancel off, until the result), a found camera's row while its certificate is checked (adding a camera), Measure response (a camera's Autotrack: its confirm closes on Start and the button waits for the figures), and Go home and take the picture (Zones: how long it can take, up to 90 s, is on its tooltip and in its name, never a line).
- **Today's pictures that wait** (`usePictureBusy`): the event player's and the shared case's, the spinner over the last frame.
- **Today's waits that show nothing:** the Events page's player pane, a case and the cases, a shared case, Recordings opening a camera, the session gate, an invite, a scope's settings (in the Streams tab its card's skeleton), the network facts, the Live and Devices first loads, the filter preview's first count (later counts keep the last one), the stats overlay, the PTZ presets menu's first read (only All presets…), the zone picture, the cameras found when adding a camera (their rows' skeleton), a camera's Events card until Bullseye has checked the camera (its skeleton, `aria-busy`), and Intelligence's camera settings and AI host status.
- **Not waits** (states that can last, said in words): a live picture's badge (Connecting, Catching up, Reconnecting, Waiting for camera), a camera's event path once found (Reconnecting) and its login, a camera's detection state, a batch adoption's per-camera step, a PTZ calibration's step, and "Not estimated yet" for retention (only while a camera's streams are not arriving: a camera just added gets an early estimate at once, drawn like any other, and the timeline's one polite line says "Early estimate: it firms up after an hour of recording." **Don't:** keep a just-added camera at "Not estimated yet" for its first hour, or add a badge, a spinner or a second line for the early estimate).
- **Do:** Load more keeps its words and turns busy. **Don't:** "Loading…" in its place.

## Empty

A list with nothing in it is an `EmptyState`: a muted icon, one plain line naming what is empty, built from the filter or the camera and the time the list reads ("Nothing from Dune yet"; "Nothing from Dune yet today" where the list keeps to today), and at most one action that leads to something ("Show all events", left out on All events). No full stop, no paragraph, no "Loading…" (a list still loading is its skeleton; a wait lives on its control).

- **Do:** "Nothing from Dune yet" with Show all events. **Don't:** the bare "No events yet." line: which list, since when, and what now?
- **A section heading names the place, never a result** (the heading "Found" over "No new cameras were found." felt strange). A heading over a list that can be empty says where the list is, so its empty state never contradicts it; a line that tells how to use the list waits until the list has something in it; a field's label that already names its section takes no heading of its own. **Do:** Add camera's "On your network" with "No new cameras found" under it, then the "Add by address" field. **Don't:** "Found" over "No new cameras were found.", "Choose a camera found on your network…" over the empty list, or a "By address" heading over a field labelled "Add by address".
- Today's `EmptyState`s: Live's Feed tab and the timeline column's list (`FeedList`); Logs (Clear filters where the filters emptied it); Live's phone Alerts (`compact`, inside the strip's fixed height); Live with no cameras and Settings, Cameras (Add a camera); Intelligence's cameras; Users; Storage per camera; System's cameras (Show every camera under a verdict); PTZ presets; a case's clips (Open Recordings); Settings, Notifications' devices; a filter's zone picker (`compact`); a Person condition with no people to show (`compact`); Faces' Recent sightings; Add camera's list on your network (no action: the address field and the scan are under it). Bare lines still to move: the Notifications tab (its own work, 2026-11-08).
- **`compact`** is for a row of a fixed height or a small picker: the same icon, line and action with less room around them.
- A picture's words ("No picture recorded yet. Refresh in a minute.", "No footage") are not an empty list: they say why a picture is missing, as an error does.

## Connection

While Bullseye cannot be reached (a restart after a deploy or an update, the network going), the app says so once, calmly, and tries again by itself. One connection state for the whole app (`api/connection.ts`): set when a call gets no answer, or when the events socket drops; a gateway's 502/503/504 with no answer of Bullseye behind it sets it only when the light probe (the health) fails right after, so one slow request a proxy timed out stays that request's own error (an ErrorBlock). Cleared by the first answer. It tries again 1, 2, 5 and 10 s apart, then every 10 s; when Bullseye answers, every screen reads its data again.

- **One place says the connection is lost** (the pill and the top bar's "Reconnecting" said the same thing twice). From 600 px up the top bar's health says "Reconnecting" with a muted dot, never "unknown", and there is no pill. On a phone (`PHONE_QUERY`, up to 599 px) the health's words give way to its icon, so a muted strip under the top bar says it instead (`ConnectionBar`): a spinner and "Reconnecting to Bullseye…"; never a status colour. Both follow the same query, so at every width exactly one shows.
- **A strip under the top bar, never a notice over the screen** (on an iPhone the update pill wrapped onto three lines in the middle of a live camera). The strip is a row of the shell's own, between the top bar and the screen, across the rail too, and empty (no height) while all is well. The screen starts under it, so it pushes the page down and covers nothing, live video least of all. One line at every width: muted words on the raised surface, a bottom edge, `--size-control` high; the words truncate before the Reload button does.
- **Do:** at 390 px, "Bullseye updated" with Reload in the strip, the camera tiles starting under it. **Don't:** a notice over live video (a pill floating on the picture, however calm).
- **Said once to a screen reader:** the strip is no live region. One hidden live region in the shell (`ConnectionAnnouncer`) says "Reconnecting to Bullseye…" when Bullseye is lost, "Connected to Bullseye again." when it answers, and the update line; nothing at startup.
- **Do:** at 1440 px, the top bar's "Reconnecting" alone; at 390 px, the strip under the top bar's icon. **Don't:** the strip and the top bar's "Reconnecting" shown together.
- **What a screen holds stays** on screen, stale, with no message of its own. A part that sits beside it ("Load more", marks on the scroller, a strip) says nothing while the bar is up (`LoadFailure quiet`).
- **A screen with nothing yet** shows the centred `EmptyState` in its content area (`LoadFailure`): a cloud icon, "Can't reach Bullseye", the muted line "Bullseye is starting or the network is down. Trying again on its own.", and a quiet "Try now".
- **Back on another version:** "Bullseye was updated. Reload to get the new version." with Reload in the strip, from 600 px up; on a phone the one line "Bullseye updated" with Reload, so it never wraps (the live region still says the whole sentence). At every width; the top bar does not say it. Never a reload by itself: the user may be typing.
- **A real error** (a 4xx, a refused action, a bad request) keeps its own message ([Error](#error)).
- **The event log off** (a 503 `logs-off`: Bullseye refused `logs.sqlite` at the start and keeps it as it is; review of PR 571): faces, events and smart search show one centred `EmptyState` (`LoadFailure`, `LogsOff`), a database icon and "Event log unavailable", the reason in its (i); no Try again, since it holds until the next start, and System, Health says how to fix it. Nothing where data is shown beside it (`quiet`). **Don't:** each screen's own red error ("Service Unavailable", "The people could not be loaded") while the event log is off.
- **Do:** one connection indicator and the centred "Can't reach Bullseye", which goes away by itself. **Don't:** red "The devices could not be loaded. The server could not be reached." with a Try again button on each screen while Bullseye restarts.

## Error

What happened in plain words, then what to do ("Try again", "Replace login"). Never a code alone, never red text without words. One of four shapes, never raw red text (Add camera's "By address" failure was two red lines and a one-item list, each with its own indent; red text under the timeline looked bad):

| Where                                                         | Shape                                                                     | What it is                                                                                                                                                                                              |
| ------------------------------------------------------------- | ------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| A field                                                       | The field's own `error` under it (`TextInput`, `ChipInput`, `SettingRow`) | The field marked, its words under it                                                                                                                                                                    |
| A form, a dialog, a finder                                    | **Block error**: `ErrorBlock` (`role="alert"`)                            | A danger icon and **one** short title in `--color-text-danger`; under the title's words, the reason and the hint in `--color-text-secondary`. One hint is a sentence; a list only for two or more steps |
| A card or a panel that could not load or act, with one way on | `Callout tone="danger"`                                                   | Its sentence and an inline link ("Try again")                                                                                                                                                           |
| Under a timeline, in a player or a bar                        | **Status line**: `StatusLine` (`role="status"`)                           | One muted line with a 12 px warning mark (`Info` for a state that is no failure, the recordings still being indexed). `tone="danger"` only when the person must act there                               |

- **Do:** "No camera answered at that address" in red with its icon, then "Nothing answered on port 8080." and the hint as plain text under it. **Don't:** two red lines in a row; a bulleted list of one item; raw red text under a player ("The footage could not be loaded. Trying again." retries by itself, so it is a muted status line).
- **A missing model is named, never said as a worker away** (2026-11-27: on a fresh install every Smart search said "the AI worker that reads it is away" while the AI host was up and only lacked its text model). Bullseye tells the two apart (`textNotRead` `model_missing` with `missingFamily`; a module's `missingModels`): "away" is only for an AI host it could not reach, which comes back by itself. A missing model never comes back by itself, so it is one `Callout tone="warning"` that names it ("Smart search needs its text model.") with an `ActionLinks` link as its `action`, "Install it in the model library", to the Models tab at that family (`modelLibraryHref`). A module's switch says the same under its **Needs models** badge, with the download's own button. Nothing is downloaded unless an administrator was shown its size first ([settings.md](settings.md), Needs models). **Do:** that warning and its link. **Don't:** "Your description could not be read: the AI worker that reads it is away." when the worker answered and a model is not installed: it blames something that is fine and gives no way on.
- "Can't reach Bullseye" is its own shared reconnect state, not one of these.
- Today's `ErrorBlock`s: every failure of adding a camera (`Problem`, `AdoptProblem`, "Recording cannot start yet"), and through `Problem` a camera's audio, clock and overview cards, and the Talk settings' microphone refusal. Today's `StatusLine`s: the time scroller's notes (marks failed, too many to mark, footage retrying, recordings indexing). Raw red lines still to move are listed in their areas' work.
