# System page

The System page: verdicts, hardware, per-camera figures and time charts. Components: `TimeChart` / `ChartCrosshair`, `Table`, `Card` ([components.md](../components.md)).

## Owner rulings

- **Separators**: "No "→" or "·" as separators". Use words, a comma or a new line.
- **Table cells**: "one line per table cell, regular weight, colour from a dot". A state's colour is a `StatusDot` before regular-weight words, never coloured or bold text.
- **Tags**: "no tag wrapping under its value". A tag stays on its value's line (`white-space: nowrap` on the pair).
- **Tables**: "tables fit their card or scroll in their own box". The page never scrolls sideways because of a table.

## Time charts

- **Left scale = areas.** The main measure is one or more filled areas on the left scale (`areas`); `stacked` when they are parts of one total (CPU by consumer), overlapping otherwise (read and write).
- **Right scale = one dashed line.** A second measure in other units (load average, IOPS, packets/s) is at most one dashed `line` on the right scale, and its legend entry carries the tag "right scale". Never a second line, never areas on the right.
- **One crosshair.** Every chart of the page sits in one `ChartCrosshair`: hovering or stepping through one chart shows the same moment on all of them, each with a tooltip naming every series and its value.
- **Not measured.** A null value is a gap: nothing is drawn across it, and the tooltip says "Not measured yet", never 0.
- **Scales** top out at 1, 2, 2.5 or 5 times a power of ten (`niceMax`); labels are max, half and 0 with the unit; the time axis shows start, middle and end in local HH:mm.
- **Size:** the chart fills its card's width; the plot is `--size-chart` tall. Colours: `--color-series-N` (a series keeps its colour on every chart), `--color-chart-grid`, `--color-chart-axis-text`.
- **Keyboard:** the chart is one tab stop named by its title; Left and Right move the crosshair a step (the first press lands on the newest moment), Escape clears it.
