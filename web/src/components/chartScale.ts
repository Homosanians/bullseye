/*
 * The arithmetic of a time chart (TimeChart.tsx): the top of a scale and the curve through the
 * points. Kept apart from the component so it is tested on its own.
 */

const STEPS = [1, 2, 2.5, 5, 10] as const;

/**
 * The top of a scale that holds `max`: the least of 1, 2, 2.5 or 5 times a power of ten that is
 * not below it. Nothing to show (0, a negative, not a number) gives 1, so the scale still reads.
 */
export function niceMax(max: number): number {
  if (!Number.isFinite(max) || max <= 0) return 1;
  // log10 can land a hair off a decade (log10(1000) < 3 on some inputs); start one below and climb.
  const decade = 10 ** (Math.floor(Math.log10(max)) - 1);
  for (let power = decade; ; power *= 10) {
    for (const step of STEPS) {
      const top = Number((step * power).toPrecision(12));
      if (top >= max) return top;
    }
  }
}

function coordinate(value: number): string {
  return String(Math.round(value * 100) / 100);
}

function point([x, y]: readonly [number, number]): string {
  return `${coordinate(x)},${coordinate(y)}`;
}

/**
 * An SVG path through the points: each pair joined by a cubic whose handles sit at the pair's
 * middle x, so the curve stays level at every point and never overshoots the values.
 */
export function smoothPath(points: readonly [number, number][]): string {
  const first = points[0];
  if (!first) return '';
  const parts = [`M${point(first)}`];
  for (let i = 1; i < points.length; i++) {
    const from = points[i - 1];
    const to = points[i];
    if (!from || !to) continue;
    const middle = coordinate((from[0] + to[0]) / 2);
    parts.push(`C${middle},${coordinate(from[1])} ${middle},${coordinate(to[1])} ${point(to)}`);
  }
  return parts.join(' ');
}

/** The runs of points between gaps: a null y is not measured, and nothing is drawn across it. */
export function runsBetweenGaps(
  points: readonly (readonly [number, number | null])[],
): [number, number][][] {
  const runs: [number, number][][] = [];
  let run: [number, number][] = [];
  for (const [x, y] of points) {
    if (y === null || !Number.isFinite(y)) {
      if (run.length > 0) runs.push(run);
      run = [];
    } else {
      run.push([x, y]);
    }
  }
  if (run.length > 0) runs.push(run);
  return runs;
}

/** `smoothPath` with gaps: one subpath per run of measured points. */
export function smoothPathWithGaps(points: readonly (readonly [number, number | null])[]): string {
  return runsBetweenGaps(points).map(smoothPath).join(' ');
}

/** The room between a crosshair and its tooltip: `--space-2`. */
const TOOLTIP_GAP = 8;

/**
 * Where a tooltip `tipWidth` wide starts, beside a crosshair at `x` in a box `boxWidth` wide:
 * right of the line when it fits, else left of it, else centred on the line and pushed inside
 * the box. It never starts before the box; one wider than the box starts at its left edge.
 */
export function tooltipLeft(x: number, tipWidth: number, boxWidth: number): number {
  if (x + TOOLTIP_GAP + tipWidth <= boxWidth) return x + TOOLTIP_GAP;
  if (x - TOOLTIP_GAP - tipWidth >= 0) return x - TOOLTIP_GAP - tipWidth;
  return Math.max(0, Math.min(boxWidth - tipWidth, x - tipWidth / 2));
}
