# Bullseye design system

Sleek, dense, quiet: a dark-first NVR interface with its own tokens, components and icons. Light matches dark.

**To look at it: open `index.html` in this folder** (a double click; no server). It shows every token and component, drawn by the app's own code, in light and dark. Rebuild it after changing a token or a component: `npm run ds:build` in `web/`.

**Read this page, then only the one file your change needs.** Values live only in `tokens.css`; these pages say which token to use and why, never its value.

## Where to look

| You are changing | Read |
|---|---|
| Any colour, type, spacing, size, radius, shadow, blur, motion, layer, icon | [foundations.md](foundations.md) |
| Anything that must work on a phone, tablet, laptop, desktop or TV | [layout.md](layout.md) |
| Which component to use, or adding one | [components.md](components.md) |
| Settings, forms, dialogs, side panels, grouping, options panels, card footers | [patterns/settings.md](patterns/settings.md) |
| Saving, toasts, loading, skeletons, empty and error states | [patterns/feedback.md](patterns/feedback.md) |
| Live, Playback, the timeline, the stage bar, PTZ, phone Live | [patterns/live-timeline.md](patterns/live-timeline.md) (long: search it for the rule you need) |
| Devices, the camera panel, dense tables | [patterns/devices.md](patterns/devices.md) |
| The System page, time charts, figures in tables | [patterns/system.md](patterns/system.md) |
| The Events page (Search and the feed), its three columns, its player pane | [patterns/events.md](patterns/events.md) |
| Cases: a case's clips, their line and grid | [patterns/cases.md](patterns/cases.md) |
| Filters, the filter editor (Conditions, Notify, Rules), the Notifications tab, the notices sent, Do and Don't | [patterns/filters.md](patterns/filters.md) |
| Words on screen: labels, buttons, messages | [writing.md](writing.md) |

## The rules that are never broken

1. **Tokens only.** No colour, font size, weight, duration, soft shadow, layer or radius is written out in a style sheet; `designSystem.test.ts` refuses it. A value without a token gets a token first (in `tokens.css`, with a comment saying what it is for), then `npm run tokens:sync` in `web/`.
2. **Components first.** Use the component in `web/src/components` before writing markup. Never restyle one from outside; extend it with a prop.
3. **Space says what belongs together.** `--space-row` inside a group, `--space-group` between groups; screens set no margins between controls ([patterns/settings.md](patterns/settings.md)).
4. **Two sizes, two weights.** Body 14, small 12; regular and bold. `--font-size-lg` only for a section or panel title, `--font-size-readout` only for a figure read at a glance.
5. **Label left, control right.** At every width, until it cannot fit.
6. **Explanations go behind an (i) tip,** never as text under a control. Visible text is a value, a state or a warning, one short line.
7. **Feedback where the action was, and quiet.** Saving is shown by the button and the save bar, never by a lingering "Saved." line ([patterns/feedback.md](patterns/feedback.md)).
8. **Colour carries meaning, always with a word.** Accent for the one primary action, the selection and links; status colours only for status.
9. **Popups never leave the screen:** `Popover` / `InfoTip` (Floating UI, portal), never `position: absolute` from a button.
10. **Touch gets 44 px.** On a coarse pointer every control and row grows (the tokens do it; list rows of ticks to 36 px); never fix a height in px. A control never shrinks below its height in a short column.
11. **Motion is short and optional.** Every animation has a reduced-motion form; hover feedback scales, never pulses.
12. **Both themes, AA contrast.** Text 4.5:1, control edges and dots 3:1; check light and dark.
14. **Content keeps its container's padding.** The first and last thing in a card, panel or dialog sit the container's padding from its edges; spacing comes from the container (`gap`, padding), never from a child's margin.
15. **Nothing is wider than its container.** Text wraps, a head's actions go under its title, a note wraps inside its panel; only strips and tables scroll sideways.
16. **The same element looks and behaves the same everywhere.** One component, one look, one set of parts; a variant is a prop, never a screen's copy.
17. **No words that repeat the control.** Drop captions, end labels and times the control, its value or a picture already shows; what is left lines up with what it labels.
18. **Whole or not at all.** A tile, picture or row on screen is whole at rest, or not drawn; no fraction of one.
19. **A counter-example is a failing test**: every UI fix puts the wrong version beside the right one as a Don't (`DoDont` on the page, `{ example, why }` for each side; a "**Do:** … **Don't:** …" line under the rule in the markdown; one format everywhere).
19. **Colours follow the theme.** Only the video area and what lies over it keep the dark colours.
20. **A state always ends.** Every loading, waiting or pending state ends in a result or says why it cannot.
21. **Owner decisions win.** A dated "(owner, …)" rule in a pattern file overrides anything general here.
22. **No middle-dot separators**. Two facts are a comma ("Cameras: Gate, whole picture"), a muted second span, or a label and its value; never "·" between them. **Do:** "Person, Bullseye detections". **Don't:** "Person · Bullseye detections". The filters and Events screens have a test (`noMiddleDot.test.ts`); the rest of the app follows in its own sweep.
23. **Save states live on the button** (everywhere, since status text shifts the layout): Save is off with nothing to save, on after an edit, busy (`Button` `busy`) while saving until Bullseye confirms, then off again; a dialog closes on success. Never a status line ("Saving…", "Saved", "Not saved: …"). **Do:** a disabled Save at rest, a busy Save while saving. **Don't:** "Not saved: the results show the filter as saved." over the footer. A settings page's or panel's Save bar is there at rest with Save off; Discard comes after an edit; the count of unsaved changes is only read out, with Save. A control that saves on its own (no Save: View options, a PTZ axis switch) and fails goes back to its old value and takes its `saveFailure` (`useSaveFailures`, on `Switch`, `SegmentedControl`, `Select`): its error ring for `--motion-save-failed` or until its next save takes, the reason on its tooltip and in its description, said once in a hidden polite region. **Don't:** "The change could not be saved." as a line under the controls. **Don't:** a "Settings saved" toast after a save that took: a toast stays only when it tells something new (a camera added, a clip added to a case).
24. **Loading lives on the control** (no loading text, ever; the control changes instead, as the Save button does): keep what is on screen (a player's last frame, the rows as they were); past `--motion-busy-delay` (about 0.5 s) a busy spinner on the control that started the wait (`Button` `waiting`, `Collapsible` `waiting`: the shared spinner, the control's width kept, `aria-busy`), gone with the answer; a quicker answer flickers nothing. A waiting `Button` ignores its clicks from the first moment, so a screen needs no guard of its own. A player is the exception: a playback toggle always answers, so its wait is the shared spinner over the last frame (`usePictureBusy`, the picture `aria-busy`), never on play/pause. Never "Loading…", "Working it out…" or "Waiting for footage…". A screen reader hears it through `aria-busy` only. An error is not loading: it is said as before. **Do:** the event player's spinner over the last frame, its play button still answering; "Why is this here?" with the spinner in its chevron's place; Load more busy with its words kept. **Don't:** "Loading…" under a player's picture; "Exporting…" in a button's place; a busy play button that refuses Pause. The places today, and the states that are not waits: [feedback.md, Busy](patterns/feedback.md#busy). Two guards keep it: `loadingTextGuard.test.ts` ("Loading", "Waiting for", an -ing word before "…" or "...") and `emptyStateGuard.test.ts` (a "No … yet" line, with or without a full stop); each allows a few named states by file and exact words, never by count.
25. **A text link ends with its words**: no "›" or ">" after a link's text; the words say where it goes ("Module settings", "Detection settings"). A breadcrumb's "›" between places stays ("Intelligence › Detection"). **Do:** "Module settings". **Don't:** "Module settings ›".
26. **A component only for what its components.md row says**. Check the "Use for" column before using one; a value that does not fit it gets the component that does, or a new one proposed. **Do:** "Woken by" as Always or "When woken by" with the sources ticked under it (`AloneOrSome`). **Don't:** an exclusive option ("Always") inside a multi-select (`Select` `multiple`) among values that combine.
27. **A shortcut is the keycap's character first, the key's place only for a non-Latin layout** (the Playback keys did nothing on the Russian layout). Match a letter or sign with `shortcutKey(event)`: `event.key` when it is one ASCII character (a German "+", a French ",", a Dvorak letter mean what the keycap shows); only a non-ASCII character (Russian "д") falls back to `event.code`, read as on a US keyboard. A named key (Insert, a dead key) is no shortcut. Space, Enter, Escape and the arrows stay on `event.key`; a text field still keeps its keys. **Do:** `shortcutKey(event) === ','`: the French "," (on the M key) and the Russian "б" both step a frame. **Don't:** `event.code === 'Comma'`: on French AZERTY the "," key does nothing and the ";" key steps a frame.
28. **Content fits its container**: nothing past its edge, nothing cut without a way to read it, words at least 4 px from a drawn edge, with the longest name and a language a third longer ([layout.md](layout.md#words-and-their-containers)). **Do:** five choices on two lines on a phone. **Don't:** "Custom" hanging over the card's edge.

## Checks before a UI change is done

- `npx vitest run src/styles` (tokens in sync, the guard, contrast) and the touched components' tests.
- A token or a component changed: `npm run ds:build`, and look at `index.html`.
- `npm run e2e:build`, then `npx playwright test flawSweep designSystemPage --project=desktop`: no flaw on any screen; a new screen is added to its list.
- Look at it in both themes at 360, 768, 1280 and 1920 px wide (layout.md); nothing scrolls sideways but strips and tables.
- Keyboard: every control reachable, a visible focus ring, Escape closes the innermost layer.
- Review against the list in [components.md](components.md#review-checklist).

## Keeping this up to date

- **Fix the pattern, not only the screen.** When the owner flags a flaw, ask which rule above it breaks. If one does, fix every place that breaks it, not only the one flagged. If none does and the flaw could recur elsewhere, add or sharpen a rule above (one line) in the same PR.
- When the owner states a rule for one screen or area, add it to the pattern file of its area, dated and quoted, with its token or component, in the same PR.
- One rule lives in one place. Link to it; do not copy it.
- Keep these pages short: a rule is a line, its reason a clause.

## Files

- `index.html` and `page/`: the built page (from `web/src/designSystem/`; never edit by hand).
- `tokens.css`: the source of every value; the app's `web/src/styles/tokens.css` is a copy.
