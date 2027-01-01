# Foundations

Which token for which job. Values are in `tokens.css`; the guard test refuses literals.

## Colour

Pick by role, never by look. Every role has a light and a dark value.

| Role                    | Tokens                                                                                                                                                                                                                                                                             | Use                                                 |
| ----------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------- |
| Surfaces, back to front | `surface-page` < `surface-raised` (cards, panels, popovers) < `surface-menu`                                                                                                                                                                                                       | One step per layer; never stack two of the same     |
| Bars and fills          | `surface-bar` (top bar, tracks, secondary button), `surface-control` (inputs), `surface-chip`, `surface-hover`, `surface-raised-hover` (a row on a raised card under the pointer: a setting's choice row, a panel row; `surface-hover` is too faint on a card), `surface-selected` |                                                     |
| Callouts                | `surface-warning`, `surface-danger`                                                                                                                                                                                                                                                | With an icon and words                              |
| Lines                   | `border` (cards, rows, dividers), `border-control` (the only edge of a checkbox or input)                                                                                                                                                                                          | Hairlines are `--border-width`                      |
| Text                    | `text-primary` (titles, values), `text-secondary` (body, cells), `text-tertiary-small` (small grey text), `text-placeholder`, `text-accent` (links, selected item)                                                                                                                 | `text-tertiary` is for icons only, never small text |
| Status                  | `status-*` for dots, icons and fills; `text-success/warning/danger` for words                                                                                                                                                                                                      | Never colour alone                                  |
| Accent                  | `accent` (checked controls, active icon, focus), `accent-fill` (primary button), `accent-subtle` (selection tint), `accent-line`                                                                                                                                                   | One primary button per view                         |
| Danger action           | `danger-fill`                                                                                                                                                                                                                                                                      | The confirm of a destructive dialog only            |
| Over a picture          | `thumb-overlay` behind `text-on-overlay`; `overlay-hover` for a control under the pointer; `scrim` behind dialogs                                                                                                                                                                  | Same in both themes                                 |
| Data                    | `series-1..5`, `camera-1..8` (storage bar), `quality-*`, `usage-*`, `chart-*`                                                                                                                                                                                                            | A series keeps its colour everywhere it appears     |

Contrast is tested (`tokens.test.ts`). A new text colour passes 4.5:1 on page, bar, control and selected; a new edge or dot 3:1 on the page.

- **A hairline is `--border-width`** (2026-12-02): every divider, rule and one-line edge; `designSystem.test.ts` refuses `1px solid`. **Do:** `border-top: var(--border-width) solid var(--color-border)`. **Don't:** `border-top: 1px solid var(--color-border)`.
- **Named cameras never share a colour** (2026-12-08): the storage bar names at most six cameras (`MAX_NAMED_CAMERAS`, fewer than the eight `camera-N` tokens); each takes the colour of its place among the named cameras sorted by id, so a colour changes only when the set of named cameras does. The rest are "Others". The bar, its legend and the hover table read the same colour (`cameraFootage`). **Do:** Gate in `camera-1`, Yard in `camera-2`. **Don't:** two named cameras in one colour (a colour by place among all cameras, so the 1st and the 9th match).
- **A zero takes no state colour** (2026-12-02): a count of cameras or problems in a state is coloured only while above zero (the Live card's states). **Do:** "2 Needs attention" in danger, "0 With warnings" plain. **Don't:** a red or amber "0".

## Type

Lato, two weights, tracking `--font-tracking`. Figures that change in place use `font-variant-numeric: tabular-nums`.

| Role                                            | Size / line                | Weight                                    | Colour                                    |
| ----------------------------------------------- | -------------------------- | ----------------------------------------- | ----------------------------------------- |
| Body, table cell, button, input                 | `md` / `md`                | regular                                   | secondary (primary for values and inputs) |
| Card, section, modal, toast title; table header | `md` / `md`                | bold                                      | primary (header: secondary)               |
| Settings section, side panel title              | `lg` / `lg`                | bold                                      | primary                                   |
| Label, helper, axis, breadcrumb, badge          | `sm` / `sm`                | regular (badge, filter group title: bold) | `text-tertiary-small`                     |
| Readout: a dashboard figure, a clock            | `readout` / `readout`      | bold                                      | primary                                   |
| Phone bottom-nav name                           | `nav` / `nav`              | bold                                      | as the nav item                           |
| Fingerprints, hashes                            | `--font-family-mono`, `sm` | regular                                   | secondary                                 |

One line, cut with an ellipsis (`Truncate`), for names in rows, tiles and chips. Body text never runs wider than about 70 characters.

- **A caret only where one can type** (a caret showed in settings, on plain text and even on Live's cameras). The page draws none (`caret-color: transparent` on `body`, `web/src/styles/base.css`); inputs, text areas and editable text draw their own. Even with the browser's caret browsing on, headings, labels and tiles show no blinking line.

## Spacing and grouping

4 px base: `--space-0-5` (2) … `--space-6` (24), then `--space-8` (32) between page sections and `--space-10` (40) around a single centred block. Semantic: `--space-row` inside a group, `--space-group` between groups. Page padding `--space-4`; card padding `--space-4` top and bottom, `--space-5` at the sides. Grouping rules: [patterns/settings.md](patterns/settings.md#grouping-and-spacing).

## Sizes

Controls, rows and buttons `--size-control` (32; 44 on touch), compact `--size-control-sm`, table rows `--size-row`, list rows `--size-list-row` / `-dense` (28 / 24; 36 on touch), a chip with a button `--size-chip-control` (24; 36 on touch), setting rows `--size-setting-row`, menu items `--size-menu-item`. Icons `--size-icon` (20), rail `--size-icon-rail` (24), touch targets `--size-touch`. Columns and panels: `--size-settings-*`, `--size-side-panel`, `--size-filter-sidebar`, `--size-modal` / `-wide`, `--size-tooltip`. A new fixed width gets a `--size-*` token.

- **A finger's target is `--size-touch-target`** (44 px, 2026-12-02): a target that is not a control (a chip's remove, a grip, a pad cell, a phone's menu row); a control grows by itself through `--size-control`. `designSystem.test.ts` refuses `44px` written out. **Do:** `min-height: var(--size-touch-target)`. **Don't:** `min-height: 44px`.
- **A shared component gives its own inner control that target, by itself, and a screen never stretches it from outside.** The control keeps its look and only its hit area grows (an `::after` past its box, on a coarse pointer), over words that are not a control and over air, never over another control. Room a target needs beside words is drawn, not left empty: a chip with a button is `--size-chip-control` high (24; 36 on touch) and holds the button's 44 px of width, so chips stand `--space-2` apart as with a mouse. Where another control stands nearer than a target reaches, that one place gives the room. `designSystem.test.ts` refuses a style sheet outside `components/` that sizes a bare inner `a`, `button`, `input`, `label`, `select`, tab or combobox with a touch token or `--size-control`. **Do:** `Chip` with `onRemove` in any list, nothing added by the screen. **Don't:** `.chips button { min-width: var(--size-touch) }` or `.scope [role='combobox'] { min-height: var(--size-touch) }` in a screen's sheet: the × hung over the camera's name and the select's words were cut. **Don't:** small chips with a target's room left empty around each: they look scattered.

## Radii

`--radius-control` (controls, tiles, thumbnails, chips), `--radius-card` (everything that groups or floats: setting groups, System cards, panels, modals, toasts, menus, popovers, callouts, sheets, capsule tracks), `--radius-round` (pills, dots, avatars). A radius is never bigger than its box's half-height.

- **One radius per surface kind** (2026-12-02): a surface that groups or floats is `--radius-card` (8 px), a control, tile, thumbnail or chip `--radius-control` (4 px); `designSystem.test.ts` lists the surface classes. **Do:** a modal or a System card with `border-radius: var(--radius-card)`. **Don't:** a card, modal or toast with `var(--radius-control)`.

## Elevation, blur, effects

- Cards are flat: a border on a raised surface, no shadow (`--shadow-card: none`).
- Shadows only on what floats: `--shadow-pill` (selected pill), `--shadow-popover` (tips, menus), `--shadow-toast`, `--shadow-panel`, `--shadow-modal`. A ring (`0 0 0 2px`) or an inset edge may be written out.
- Blur only on chrome over a picture (`--blur-chrome`, with `thumb-overlay`) or behind a dialog (`--blur-scrim`), inside `@supports (backdrop-filter: blur(1px))`. Never on a page surface: it costs frames over live video.
- No gradients, glows or pulses in the UI chrome.
- Scrollbars (thinner, no arrows, wider on hover, less contrast): a 4 px thumb (`--size-scrollbar-thumb`) in a `--size-scrollbar` room, `--color-scrollbar`, the full width and `--color-scrollbar-hover` under the pointer; no track, no arrows (`base.css`). Never style one scrollbar on its own.

## Layers

One ladder: `--z-sticky` < `--z-docked` < `--z-popup` < `--z-menu` < `--z-panel` < `--z-toast` < `--z-overlay` < `--z-float` < `--z-fullscreen`. A component's own stacking stays under 20.

## Motion

| Token                                                                                                               | For                                                        |
| ------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------- |
| `--motion-fast`                                                                                                     | A state change in place: switch knob, chevron, hover fill  |
| `--motion-base`                                                                                                     | Appearing or going in place: a fade, a popover             |
| `--motion-slow`                                                                                                     | Travelling: a panel or sheet sliding in                    |
| `--motion-spin`, `--motion-skeleton`, `--motion-attention`                                                          | Spinner turn, skeleton sweep, a new row's fading highlight |
| `--motion-switch-fade`, `--motion-arrive(-glow)`, `--motion-hover-grow`, `--motion-sheet`, `--motion-playhead-away` | The owner's named motions (live-timeline, feedback)        |

Easing `--ease-standard` by default, `--ease-out` for arrivals. Under `prefers-reduced-motion`: no travel and no sweep; fades may stay; a spinner turns four times slower.

## Icons and assets

- Lucide (`lucide-react`) through `Icon`, stroke `--icon-stroke`, `currentColor`, round caps. Box 20 (24 in the rail, 16 and 12 inline). An icon alone needs a name (`aria-label`) and a tooltip.
- One glyph per meaning across the app (event kinds: `EventGlyph`, `web/src/events`, a conventional pictogram per kind, [patterns/live-timeline.md](patterns/live-timeline.md)). Never draw an icon in CSS.
- No product pictures, logos or icons of other vendors. Device pictures are our own neutral glyphs.
- Fonts are self-hosted (`@fontsource/lato`, 400 and 700). No external requests at runtime.
