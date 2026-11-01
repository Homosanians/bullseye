# System page

The System page: verdicts, hardware, per-camera figures and time charts. Components: `TimeChart` / `ChartCrosshair`, `PressureStrip`, `FlowPath`, `Table`, `Card` ([components.md](../components.md)).

## Owner rulings

- **Separators**: "No "→" or "·" as separators". Use words, a comma or a new line.
- **Table cells**: "one line per table cell, regular weight, colour from a dot". A state's colour is a `StatusDot` before regular-weight words, never coloured or bold text.
- **Tags**: "no tag wrapping under its value". A tag stays on its value's line (`white-space: nowrap` on the pair).
- **Tables**: "tables fit their card or scroll in their own box". The page never scrolls sideways because of a table.

## Time charts

- **Left scale = areas.** The main measure is one or more filled areas on the left scale (`areas`); `stacked` when they are parts of one total (CPU by consumer), overlapping otherwise (read and write).
- **Right scale = one dashed line.** A second measure in other units (load average, IOPS, packets/s) is at most one dashed `line` on the right scale, and its legend entry carries the tag "right scale". Never a second line, never areas on the right.
- **One crosshair.** Every chart of the page sits in one `ChartCrosshair`: hovering or stepping through one chart shows the same moment on all of them, each with a tooltip naming every series and its value.
- **Not measured.** A null value is a gap: nothing is drawn across it, and the tooltip says "Not measured yet", never 0. In a stacked chart a null in a lower series leaves a gap in every area above it at that moment (their tops are unknown); the tooltip still lists the values that were measured. A lone measured point between gaps is a dot. A negative reading is drawn on the floor (0).
- **Pointer and touch.** A mouse hovers; a finger dragged sideways scrubs the crosshair and dragged up or down scrolls the page. The crosshair clears when the mouse leaves, and after a finger on a tap outside the charts.
- **Tooltip** is placed beside the crosshair inside the chart's box, never past its edges; it is never wider than the chart (a long name wraps, a value never does).
- **Scales** top out at 1, 2, 2.5 or 5 times a power of ten (`niceMax`); labels are max, half and 0 with the unit (the right scale stays blank while its line has no measured value); the time axis shows start, middle and end in local HH:mm (one moment: its time alone).
- **Size:** the chart fills its card's width; the plot is `--size-chart` tall. Colours: `--color-series-N` (a series keeps its colour on every chart), `--color-chart-grid`, `--color-chart-axis-text`.
- **Keyboard:** the chart is one tab stop named by its title; Left and Right move the crosshair a step (the first press lands on the newest moment), Escape clears it.

## Pressure strips

- **What it says.** How much of the time work waited on one resource (CPU, memory, I/O), in percent, on the same 0 to 100 scale everywhere: the hottest strip is the bottleneck. One line: the name, the cells, then "34% waiting" (rounded), or "Not measured yet".
- **Cells.** One per reading, oldest first, filling the width at `--size-pressure-strip`. Below 8 % `--color-status-success`, from 8 to 25 % `--color-status-warning`, above 25 % `--color-status-danger` (`PRESSURE_SOME`, `PRESSURE_HIGH`); a null reading is `--color-status-neutral`, never success.
- **Words carry it.** The cells are hidden from assistive technology; the name and the share are read.

## Flow path

- **Stages.** One camera's frames: Camera, Received, then Recorded, or Decoded and Analysed. A column per stage: its status edge beside its words (success, warning, danger; `none` is `--color-status-neutral`), then name, figure and detail, one line each, regular weight. The figure is never coloured: the edge is.
- **The band is drawn,** never a "→": an SVG band under the columns, as tall as `rate / max` of `--size-flow-band`'s band, eased from one stage's height to the next. Nothing to scale (`max` 0, a rate not a number) is a hairline, never NaN.
- **Lost frames.** A stage with `lost` sends a branch down off the band in `--color-status-warning`, its label beside it on the band's last line (regular text; the branch is its colour). The label may run on into the next columns up to the next stage that loses frames.
- **Narrow box.** When its box is narrower than 600 px (a container query, not the screen: it sits in a table's open row), the stages stack in two columns, the band hides, and a lost label is a line under its stage after a warning dot. In those narrow columns a stage's name, detail and lost label wrap rather than lose their end.
- **Accessibility.** The stages are a list named by the title; the band is `aria-hidden`. A stage's edge colour is also a visually hidden word ("ok", "warning", "problem"; nothing for `none`), so its state is never colour alone.
