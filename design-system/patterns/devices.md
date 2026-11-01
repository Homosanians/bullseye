# Devices

Owner rulings for the Devices screen and the camera panel, verbatim. Read before touching Devices, the camera panel or a dense table.

## Table

- Header 32 px, rows 32 px (raw 30.11 over 20 rows, shot 2). No header fill.
- A 1 px `#eeeeee` rule on top of every body row and under the last one. No vertical rules, no zebra.
- Cell padding 0 8 px, text left aligned, vertically centred, single line. Numbers are left aligned too (shot 3).
- Header: 14 px bold, secondary colour. Sortable headers have a 16 px arrow after the label (shot 3).
- Row under the pointer: `#fbfbfb` (shot 3, y 532..561). Selected row: `#e6f0ff`, text in primary (shot 2, y 288..316).
- Status column (first): 24 px wide; a 6 px dot (raw 7.0 incl. blur) whose centre is 14 px from the table edge (raw 12.9).
- Type column: 60 px wide; a 20 px device glyph at 8 px padding (centre raw 41 from the table edge). The product pictures are replaced by grey boxes.
- Text columns: the first one starts 92 px from the table edge (raw 86.4). In shot 2 the Name column is 180 px and the others 169 px each.
- Checkbox column (shot 3): 24 px wide, 16 px box at 4 px padding, before the status column. A checked row box takes the colour of its chart series.
- **A wide table scrolls inside its own box and never widens the page**; its scroll box is the containing block of anything a cell places absolutely (the words read out only), so those scroll with it.
- **A column's explanation is an (i) after its header** (`TableColumn` `info`), a sortable header's too (after its sort button): what a figure means, or what a choice costs. The header's words give way (ellipsis) before the tip does.
- **A setting in a cell** (the Intelligence page's cameras): one setting per cell, drawn as a settings row draws it, in one line: `SettingCell` in `web/src/screens/settings/fields.tsx` holds the accent mark when the camera has its own value, the control at its own size (`Switch`, `NumberField`, `Select`), and the reset to the global value ("Use the global value: …") after it; where the value comes from is read out with the control (`caption()`). A cell writes at once, with no save bar (`useSaveAtOnce`): a choice when it is made, a typed number half a second after typing stops; a refused value is sent once and stays marked. A state the server sends as a code is shown in words ("Receiving", not "open"). On a phone the table becomes a card per row, with the same settings as compact rows and the figures as a list under them.

## The screen

Rules for the Devices screen:

- **Table.** 32 px rows: status dot, type glyph, name (the row's button), status word in colour (a key glyph and "needs its login" for a camera whose login cannot be opened), model, address, last event as a relative time, recording mode, resolution in megapixels of the main stream, rounded as cameras are sold (2MP, 4MP, 8MP; one decimal under half a megapixel, 0.3MP; "–" until measured; the header reads "Recording resolution" to a screen reader). A camera without events shows "–", read as "No events yet". Every text column sorts; without a chosen column the list is by name, A to Z, and the Name header shows it. The table never squeezes Name under 140 px: beside a docked panel the last-event and resolution columns give way; on a phone it keeps dot, name and status; otherwise its box scrolls sideways.
- **Small text** (counts, the camera count, messages, the empty state) uses `--color-text-tertiary-small` (5.35:1 in light); `--color-text-tertiary` is for icons only.
- The search and the list | grid switch share one row at the top of the filter column.
- **Filters** count within the search and the other groups (a count says what checking the box shows). Within a group values widen the list, between groups they narrow it. The filters, the search, the view, the sort and the open camera are in the address (`#/devices/gate?status=online&model=Dome+2K&model=Bullet+4K&sort=name&dir=desc`: one key per value, encoded once; the default sort is not written); filters change it without a history entry, opening a camera adds one.
- **Panel.** Docked from 1230 px (the list ends before it); below 1426 px opening it folds the filter column, and closing it unfolds the column again unless the person folded or unfolded it meanwhile. Below 1230 px and on a phone it is modal. In the grid, the open camera's card is held ("Shown in the panel", accent outline), so one tile plays it. Another row swaps it; with unsaved settings it asks "Discard changes to Gate?" first. Escape and × return the focus to the row (or the grid's name); after Remove, to the row that took its place.
- **Overview.** The sub stream small (no switch), readings, "View recordings", a danger callout with "Replace login" when health says the login cannot be opened, a warning callout with the recorder's words when it does not run what was asked, the facts (never a login), and the text actions Rename \| Replace login \| Remove camera (red; it confirms and says the footage is kept, D19).
- **Audio card** (in the Overview): what each stream carries ("Audio", "Sub stream audio" only when it differs), then "Talk": how the camera is talked through and the codec it takes ("ONVIF backchannel, G.711 µ-law, 8 kHz"), "not supported", or "not checked". An editor gets "Check again", which reads both again from the camera. A camera with neither microphone nor speaker has no card (2026-10-31).
- **Events card** (in the Overview): how events reach the box ("Receiving by PullPoint", "Receiving by notification", "Reconnecting…") and the last event. Until the box has looked at the camera it says "Checking for events…"; "This camera sends no events" only once the camera confirmed it, with the reason under it. Unknown is never shown as none, and nothing warns of a camera without events before then. While checking it reads again every 10 s, and stops once settled. When the box itself cannot check (a login it cannot open, its camera limit, a camera that cannot reach the box to post its events) it says "Can't check for events" with the reason; that is never "none" either.
- **Live updates.** The list and health are read every 10 s while the tab shows and on focus; unchanged rows are not drawn again; a status change of the open camera is said in the screen's polite region.
