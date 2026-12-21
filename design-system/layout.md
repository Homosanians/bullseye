# Layout and adaptivity

The numbers live in `web/src/breakpoints.ts`; a style sheet repeats them by hand and `breakpoints.test.ts` refuses any other width in a media query. Prefer a container that fits its room (`flex-wrap`, `minmax()`, `SettingRow`'s own measuring) over a new query.

## Five tiers, three layouts

| Tier | Width | Layout | Navigation | What changes |
|---|---|---|---|---|
| Phone | < 600 (`PHONE_QUERY`) | One column | Bottom bar (`BottomNav`), `--shell-bottom` | Sheets instead of popovers and side panels; settings menu is its own page; tables become cards or keep dot, name, status; Live/Playback per [live-timeline](patterns/live-timeline.md#phone-layouts-of-live-and-playback) |
| Tablet | 600–1023 | Desktop pages, narrower | Icon rail, names as tooltips | Side panels are modal; settings rows compact (control at the line's end); filter column folds |
| Laptop | 1024–1439 | Desktop | Rail | Side panels dock from 1230 (`PANEL_DOCK_MIN_PX`, `usePanelDocks`: Devices, Settings, Events › Notifications), modal below it; content columns keep their max widths; to 1300 (`THUMBS_BOTTOM_MAX_PX`) one camera's other cameras lie under the picture ([live-timeline](patterns/live-timeline.md)) |
| Desktop | 1440–1919 | Desktop | Rail | The reference size; nothing grows past `--size-settings-content` in settings |
| TV / wall | ≥ 1920 (`WIDE_MIN_PX`), 4K ≥ 2560 (`XWIDE_MIN_PX`) | Desktop | Rail | The Live grid's Auto columns: 1 / 2 / 3 / 4 / 5 by tier (`autoClassColumns`); chrome stays its size, the pictures take the room |

Orientation and pointer are separate axes:
- `PHONE_UPRIGHT_QUERY`, `PHONE_LANDSCAPE_QUERY` (a phone held sideways: picture full screen, controls and the standing scroller on a tap), `STACKED_QUERY` (one camera stacks on a phone and an upright tablet: picture, standing scroller, strip). The time scroller always stands, at every width ([live-timeline](patterns/live-timeline.md), "The time scroller always stands").
- `pointer: coarse` grows every control and row to 44 px through the tokens, except list rows of ticks and radios (`--size-list-row`, `-dense`): 36 px, the whole row the target, so a list still reads as one list (lower on a phone). The list row token is for those rows only: a button beside or above them (a fold chevron, a panel's close) is a control, `--size-control`. A row's own action in a narrow list (`MenuButton` with `rowAction`, a feed row's "⋯") is drawn small, at `--size-chip`, so it never takes a control's column from the row's words; on touch its target still reaches 44 px by overlapping the row toward its words, never past the row's end. Hover-only things (a volume slider, a revealed switch) have a touch path or are left out on touch.

**Safe areas** (the home indicator overlapped the bottom bar; the strip above the header should match it). The page covers the whole screen (`viewport-fit=cover` in `index.html`), so every inset is ours to keep: a bottom sheet and a phone dialog pad themselves with `env(safe-area-inset-bottom)`; `#root` keeps clear of the notch sideways (`base.css`). A home-screen iPhone app is drawn under the status bar (`black-translucent`): `#root` pads `safe-area-inset-top` and paints that strip `--color-surface-status`, the dark top bar colour in both themes, since iOS draws its clock white there (it still showed dark grey). A layer fixed under the top bar starts at `--shell-top` (inset + bar), never `--size-topbar`; a phone dialog starts below the inset. The bottom bar pads `--inset-bottom-nav`, the inset less 20 px, sitting on the home indicator's strip as a native tab bar does (the full inset sat too high, and less 12 px still a little high). Android and desktop browsers take `--color-surface-bar` from the `theme-color` metas (`syncThemeColor` in `theme.ts`). A new edge-to-edge surface pads with the inset of its edge.

## Navigation

The rail, the bottom bar and More come from one list (`areas.ts`): Live, Events, Recordings, Devices, Cases at the top; Settings, Logs and System at the bottom. **An area joins the list only when its screen is built** (on a "Plates: This area is not built yet" page): no placeholder page is ever shown, and an unbuilt area's address opens Live as any unknown one. Plates (its module's) and Automations join in their places when built. A phone's bottom bar is Live, Events, Recordings, Devices and More, which holds the rest in that order (Devices took the place Search left) ([patterns/events.md](patterns/events.md)).

## Grids

- **Shell:** top bar `--size-topbar`, rail `--size-rail` (0 on a phone), content scrolls under the top bar. Page padding `--space-4` at every tier.
- **Settings:** menu `--size-settings-menu` (from 820 px; below it the menu is a page of its own, as on a phone) | content up to `--size-settings-content`, rows with a `--size-settings-label` label column (compact below 1024 and in side panels: the label left and one `--size-setting-control` right column for every control). A camera's panel is `--size-camera-panel` (560 px) and docks only where the page column beside it keeps 600 px (Devices from 1390, where its docked table keeps its 700 px, Settings › Cameras from 1506; `breakpoints.ts`), over the page below that; every other side panel is `--size-side-panel` and docks from 1230.
- **List with filters:** `--size-filter-sidebar` column | list | optional `--size-side-panel` panel. The Events page's player pane is that panel, growing with the width ([patterns/events.md](patterns/events.md)).
- **Cards and tiles:** `repeat(auto-fill, minmax(<least width>, 1fr))` with `--space-2` gaps; the least width is a `--size-*` token (a grid tile: `--size-strip-tile`).
- **Live grid:** columns by `autoColumns` (choice or Auto's tier, capped by the count and by the least tile width), 16:9 tiles.
- **Dashboard rows:** equal flexible cards, `--space-2` apart, wrapping to one column on a phone.

## TV and 10-foot use

A wall or TV shows Live in full screen (`useWallFullscreen`): no chrome but the exit. Text on a picture uses `text-on-overlay` on `thumb-overlay`. Do not scale the whole UI up; a person who sits far away sets the browser or OS zoom, which the layout follows because every size is a token and every query a width.

## Words and their containers

The layout must hold the longest camera name, a model number and a language a third longer than English, not only the demo's words.

- **Nothing is drawn past its container.** A control short of room gives up its side room, then wraps or opens as a sheet (`SegmentedControl` `wrap`, a setting row's sheet, `ModalActions`). Only strips, tab bars, scales and wide tables scroll sideways, in their own box. **Don't:** a fixed width with no `max-width: 100%`; a row that only fits its English words.
- **Nothing is cut without its words.** A name or a figure that may not fit ends in an ellipsis and carries the whole as its `title`: `Truncate`, and what `Table`, `CellStack`, `Select` and `ShellStrip` do by themselves with plain text. The ellipsis goes on the box that holds the text: a flex box cuts its words with none. **Don't:** `overflow: hidden` alone on text.
- **A sentence is never cut**: an alert, a reason or a refusal takes the lines it needs (`CellStack` `whole`), since touch has no tooltip. **Don't:** "The login of this ca…".
- **A short fact does not give way to buttons** (a clip's "1 min" was squeezed to 7 px by its actions): it moves to the line above.
- **Words keep their container's padding at both sides**, at least `--space-1` from a drawn edge, also when a part beside them is hidden on touch (a number's unit stood against its field's edge once the steppers were gone).
- **Do and Don't:** [index.html › Content fits its container](index.html#content-fits).

`web/e2e/flawSweep.spec.ts` measures these on every screen it lists, at five widths, in both themes, and again with long names and the stretched pseudo-locale. A new screen, dialog or panel tab joins its list (`e2e/layout.ts`, or `EXTRA` in the sweep) in the change that adds it. By hand: the app in a mock build with `?varied=1&lang=qps-ploc`.

## Checks

At 360 (narrowest phone), 768, 1280 and 1920 px, both themes: no sideways scroll except strips, the scale and wide tables in their own box; no text cut without its full text as a title (the sweep above finds these); nothing under the bottom bar or a safe-area inset.
