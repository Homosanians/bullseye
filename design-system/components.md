# Components

All in `web/src/components` unless a path is given. The props are documented in each `.tsx`; the gallery (`#/gallery`) shows them. Use these before writing markup; extend with a prop, never restyle from outside.

## Atoms

| Component | Use for | Not for |
|---|---|---|
| `Button` | Actions. `primary` (one per view), `secondary` (always shows its edge), `text` (quiet), `link`, `linkDanger`, `destructive` (a dialog's confirm). `confirmed` + `useConfirmation` for "✓ Saved" after success. `icon`: a `--size-control` square around one `Icon` (with `aria-label` and `title`); a quiet `text` one fills `--color-surface-chip` on hover | Navigation (use a link) |
| `Icon` | Every Lucide glyph, at the icon sizes | Pictures |
| `TextInput`, `SearchField` | Text; search with the magnifier | Numbers |
| `NumberField` | A number with its unit and steppers | A duration: `DurationSetting` (`screens/settings/fields.tsx`) |
| `Select` | One of many, more than four | Two to four short choices: `SegmentedControl` |
| `Select` `multiple` | Some of a few, where a row of checkboxes does not fit (a table cell) | A settings row with room: `ChecklistSetting`; many with an "all": `CheckboxTree` |
| `Checkbox`, `Radio` / `RadioGroup`, `Switch` | A checkbox in a list or form; one of a few with words; on/off that acts at once or in settings | |
| `Slider` | A value along a range, with its value shown | |
| `Badge`, `Chip` / `ChipField`, `StatusDot`, `Severity` | A short tag ("Labs", a count); a removable value; a state dot; four-step severity | Status in words: `StatusText` |
| `Skeleton` / `SkeletonGroup` | The first load of a list, table, card or picture | A refresh, a failure |
| `Truncate` | One line cut with an ellipsis, full text as title | |
| `InfoTip` | The (i): every explanation | Values or warnings |
| `Status` | A polite live region for short progress words | Visible messages |
| `Breadcrumb`, `ThemeToggle` | | |

## Molecules

| Component | Use for |
|---|---|
| `SegmentedControl` | Two to four choices in a track; the selected pill is raised |
| `Tabs` / `TabPanel` | `capsule` tabs over content; `icons` in a side panel |
| `TileTabs` | A choice of large tiles (the rule builder) |
| `ChipInput` | A list of typed values |
| `DatePicker` / `DatePickerPopover` | A day |
| `SplitControl` | One total split in two parts (retention) |
| `ListMenu` | A menu of commands or values |
| `Popover` | Any popup from a button: placed, flipped, kept on screen |
| `Callout` | `info` / `warning` / `danger` box: icon, one sentence, an inline link |
| `Toast` / `ToastRegion` / `ToastRow` | A result that happened away from where the person looks (patterns/feedback.md) |
| `ActionLinks`, `StatusText` | "Create new \| Manage"; a state in words and colour |
| `Readings`, `SoftLink` | Reading chips; a full-width soft action |
| `UsageBar` | A segmented share with its legend; a segment may be `hatched` (kept free), striped as `events` (high or low quality event footage), or drawn as `parts` under one legend entry with a `note` ([patterns/settings.md](patterns/settings.md)) |
| `Collapsible` | "Advanced" sections and cards |
| `CheckboxTree` | A multi-select with a parent ("All cameras"), optional extra columns; with `nameHeading` a table of one header row (name first, every box in a one-target column, a column's `short` header word, the fold chevron after the name), a column's `disabled` boxes that follow another, a `cell` of words instead of a box, and `headAfter` for a setting's mark and reset |
| `SettingRow`, `SettingGroup`, `SettingSubheading`, `SettingResetButton` | Every setting: label left, control right, reset on the label line; `SettingGroup footer` for a card's own actions |
| `KeyValueList` | Facts in a panel |
| `ConfirmDialog`, `ConfirmAction` | A destructive action that asks first, Cancel focused |

## Organisms

| Component | Use for |
|---|---|
| `Card` | A titled block on a dashboard or page; `status`, `href` (title links on) |
| `Table` | Dense data: 32 px rows, sortable headers, selection, and rows that open (`expansion`: a chevron button in the first column, 44 px target, `aria-expanded`; the open row is followed by one full-width details row that scrolls in its own box, or with `fitVisible` stays as wide as the table's visible box and does not scroll sideways with a wide table), and column groups (`group` on a column: neighbouring columns of one group share a regular-weight header over theirs); never a hand-made `<table>` |
| `TimeChart` / `ChartCrosshair` | Measures over time: areas on the left scale (`stacked` for parts of one total), at most one dashed `line` on a right scale with its own unit; fills its width at `--size-chart`. Wrap a page's charts in one `ChartCrosshair` so they share one crosshair ([patterns/system.md](patterns/system.md)); a series with no measured value stays in the legend with "Not measured yet" |
| `PressureStrip` | How much of the time work waited on one resource: its name, one cell per reading (success below 8 %, warning to 25 %, danger above, a gap in the neutral "not measured" colour) at `--size-pressure-strip`, and "34% waiting" ([patterns/system.md](patterns/system.md#pressure-strips)); every name takes `--size-pressure-label`, so strips in neighbouring cards line up |
| `FlowPath` / `FlowStage` | One camera's frames from stage to stage: a column per stage (status edge, name, figure, detail) over a band as tall as the rate, a warning branch with its label where frames are lost; two columns and no band when its box is narrower than 600 px ([patterns/system.md](patterns/system.md#flow-path)) |
| `Modal` / `ModalActions` | A short task that blocks: `--size-modal`, or `wide` for a picture |
| `BottomSheet` | A phone's popup, menu or panel |
| `SidePanel` | Details or edit of one item: `docked` beside the list, `modal` on narrow screens and for create forms |
| `FilterColumn`, `FilterGroup`, `CameraFilterGroup` | The filters of a list |
| `SettingsLayout`, `SettingsMenu` | The settings area |
| `Groups` / `Section` / `Group` (`Grouping.tsx`) | The vertical rhythm of any form or dialog |
| `TopBar` / `TopBarSlot`, `IconRail`, `BottomNav` | The shell |
| `ErrorBoundary` | A screen that failed: message and Try again |

Shared outside `components/`: `EventGlyph` (`events/`), `StillImage` (one picture loader), `LiveTile`, `CameraPanel` (`screens/settings`), `ZoomSlider`, `DetectionList` (`screens/timeline`), `SpeakerButton`, `TalkButton` (`audio/`), `DurationSetting` and the other `*Setting` fields (`screens/settings/fields.tsx`).

## Adding a component

1. Check this list and the gallery; extend an existing one if it is the same job.
2. Build it from tokens only, with its states: hover, focus-visible, pressed, disabled, invalid, loading, empty; light and dark; touch.
3. Accessible name, role and keyboard; a test next to it.
4. Add it to `web/src/designSystem/DesignSystemPage.tsx` and one line here (atom, molecule or organism), then `npm run ds:build`.

## Review checklist

A new or changed screen is in line when:

- [ ] Every value is a token; the guard test passes.
- [ ] It uses the components above; nothing restyles one from outside.
- [ ] Groups are `--space-row` inside and `--space-group` apart; no margins between controls.
- [ ] Labels left, controls right; explanations in (i) tips; one line of state at most.
- [ ] One primary button; destructive actions confirm; actions say what they do ("Save", "Remove camera").
- [ ] Type is body 14 / small 12, regular or bold; titles don't shout; numbers that change use tabular figures.
- [ ] Loading is a skeleton the shape of the content (first load) or a busy button; failure shows its error and Try again; empty says what is missing in one line.
- [ ] Saving follows patterns/feedback.md: no lingering "Saved." text.
- [ ] Works at 360, 768, 1280, 1920 px; touch targets 44 px; no sideways scroll.
- [ ] Both themes; text 4.5:1, edges and dots 3:1.
- [ ] Keyboard, focus ring, Escape; names for icon buttons; motion has a reduced form.
- [ ] Words follow writing.md.
