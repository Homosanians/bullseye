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
- **Not measured.** A null value is a gap: nothing is drawn across it, and the tooltip says "Not measured yet", never 0. A series with no measured value in the range stays in the legend, followed by "Not measured yet" (CPU "Detection" until the AI host reports its CPU); it is never hidden. In a stacked chart a null in a lower series leaves a gap in every area above it at that moment (their tops are unknown); the tooltip still lists the values that were measured. A lone measured point between gaps is a dot. A negative reading is drawn on the floor (0).
- **Pointer and touch.** A mouse hovers; a finger dragged sideways scrubs the crosshair and dragged up or down scrolls the page. The crosshair clears when the mouse leaves, and after a finger on a tap outside the charts.
- **Tooltip** is placed beside the crosshair inside the chart's box, never past its edges; it is never wider than the chart (a long name wraps, a value never does).
- **Scales** top out at 1, 2, 2.5 or 5 times a power of ten (`niceMax`); labels are max, half and 0 with the unit (the right scale stays blank while its line has no measured value); the time axis shows start, middle and end in local HH:mm (one moment: its time alone).
- **Size:** the chart fills its card's width; the plot is `--size-chart` tall. Colours: `--color-series-N` (a series keeps its colour on every chart), `--color-chart-grid`, `--color-chart-axis-text`.
- **Keyboard:** the chart is one tab stop named by its title; Left and Right move the crosshair a step (the first press lands on the newest moment), Escape clears it.

## Pressure strips

- **What it says.** How much of the time work waited on one resource (CPU, memory, I/O), in percent, on the same 0 to 100 scale everywhere: the hottest strip is the bottleneck. One line: the name, the cells, then "34% waiting" (rounded), or "Not measured yet".
- **Lining up.** Every strip's name takes `--size-pressure-label` (wider names push their own cells), so the CPU, Memory and I/O strips of neighbouring chart cards start at the same place.
- **Cells.** One per reading, oldest first, filling the width at `--size-pressure-strip`. Below 8 % `--color-status-success`, from 8 to 25 % `--color-status-warning`, above 25 % `--color-status-danger` (`PRESSURE_SOME`, `PRESSURE_HIGH`); a null reading is `--color-status-neutral`, never success.
- **Words carry it.** The cells are hidden from assistive technology; the name and the share are read.

## Flow path

- **Stages.** One camera's frames: Camera, Received, then Recorded, or Decoded and Analysed. A column per stage: its status edge beside its words (success, warning, danger; `none` is `--color-status-neutral`), then name, figure and detail, one line each, regular weight. The figure is never coloured: the edge is.
- **The band is drawn,** never a "→": an SVG band under the columns, as tall as `rate / max` of `--size-flow-band`'s band, eased from one stage's height to the next. Nothing to scale (`max` 0, a rate not a number) is a hairline, never NaN.
- **Lost frames.** A stage with `lost` sends a branch down off the band in `--color-status-warning`, its label beside it on the band's last line (regular text; the branch is its colour). The label may run on into the next columns up to the next stage that loses frames.
- **Narrow box.** When its box is narrower than 600 px (a container query, not the screen: it sits in a table's open row), the stages stack in two columns, the band hides, and a lost label is a line under its stage after a warning dot. In those narrow columns a stage's name, detail and lost label wrap rather than lose their end.
- **Accessibility.** The stages are a list named by the title; the band is `aria-hidden`. A stage's edge colour is also a visually hidden word ("ok", "warning", "problem"; nothing for `none`), so its state is never colour alone.

## System page

The admin-only page under the rail's footer (after Logs; under More on a phone), `web/src/screens/System.tsx`. It reads top to bottom: what is wrong, where, the evidence, what hardware. Its figures come from one call polled every 5 s (`useSystemMetrics`: the whole range first, then only newer points, joined by time and trimmed to the range; a failed call keeps the figures and says so in a danger line; nothing is asked while the tab is hidden); a poll that brings nothing new changes nothing, so the page does not draw again.

- **Toolbar.** At the page's right end: a `StatusDot` and "Live" ("Not updating" with a neutral dot after a failed call), then the range as a `track` `SegmentedControl` (1 h, 6 h, 24 h, 7 d). The page title is the top bar's.
- **Verdicts.** Two `Card`s, Recording and Detection: the state as a `StatusDot` after the title (its word for assistive technology), the server's sentence in bold, its evidence line in small secondary text, then buttons. "Show the cameras" (when the verdict names cameras) scrolls the screen's own box to the Cameras card, never the shell, and filters the table to the verdict's cameras, read again from every answer; a `Chip` in the Cameras card's header ("Detection: 1 camera") clears the filter. While the filter matches no camera, the table says "No camera matches this verdict now." with a "Show every camera" link. "Intelligence settings" (Detection) is a link to `#/settings/intelligence`; the page never copies its controls.
- **Chart cards.** CPU, Memory, Disk, Network, Detector, Lost frames, all in one `ChartCrosshair` (the open camera's small charts too). A card: its title, then its figures (each value at `--font-size-readout` over a small tertiary label; an unmeasured one is "Not measured yet" in regular small words, never a big 0; Network's errors and drops only when not 0), the `TimeChart`, then the `PressureStrip` (CPU, Memory, Disk). Figures sit under the title, not in the header row: the card header is one text line high.
- **Cameras.** A `Card` holding a `Table` with the column groups Recording (In, Received, Written, Lost) and Detection (Decoded, Analysed, Detect, Skipped). A loss cell is one line: `StatusDot`, the share, the cause in tertiary words ("6.5%  disk too slow", "18%  detector busy"); recording losses are danger, skipped frames warning (danger past half). A camera without detection reads "off" in its Detection cells. Skipped has an (i) tip with the spec's words. A row opens (`expansion`, named by the camera, `fitVisible` so it stays in view while a wide table scrolls) onto its two `FlowPath`s (Recording: Camera, Received, Recorded; Detection: Camera, Decoded, Analysed; "Detection is off for this camera." without detection) and three small charts: bitrate in, analysed of decoded, skipped frames.
- **Hardware.** Box and Acceleration as `KeyValueList`s, one fact a row; a state (GPU for detection) is a dot and words on one line in its row, never a tag; unknown is "Not measured yet". Codecs is a `Table` (Codec, Records, Box decodes, Browser decodes; the browser's answer from `navigator.mediaCapabilities`) whose cells are one word ("Unknown" in the quiet colour for not measured yet), and it fits its card from 768 px: the three cards share a row only from a 1140 px box (a container query); below that Box and Acceleration share a row and Codecs takes the next whole; on a phone the table may scroll in its own box.
- **Per width.** Desktop (1024 px and up): verdicts side by side, chart cards two a row, three once each can be 440 px wide and never more (two at 1024 and 1280, three at 1920 and 2560), hardware cards side by side. Tablet (600 to 1023): verdicts side by side, two charts a row, the table keeps Camera, Received, Lost, Analysed and Skipped first and the rest (In, Written, Decoded, Detect) scroll sideways in its box; out of their order the columns have no group headers (groups show only where their columns stand together). Phone (under 600): verdicts, then charts one a row, then the cameras as `Card`s (name and worst loss on a button that opens the camera's flow paths stacked under its In, Analysed and Detect); hardware cards one a row.
