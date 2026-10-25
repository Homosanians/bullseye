/*
 * The maths of the one-camera view's vertical time scroller, as plain functions: how much time
 * the scale shows at each zoom level, where a moment lies on it and which moment lies at a
 * point, and where its labels go. The newest moment is at the top, under the LIVE pill, and
 * time runs down the scale into the past.
 *
 * Positions are linear in real time (instants), so the scale never stretches. Labels come from
 * the wall clock of the zone (ZoneClock), so on the day the clocks go back 1 AM is labelled
 * twice, an hour apart, and on the day they go forward there is no 2 AM.
 */
import { tickStep, type ZoneClock } from './zoneClock';

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;

/** How much time the whole height of the scale shows, finest first. */
export const ZOOM_SPANS_MS = [
  5 * MINUTE,
  15 * MINUTE,
  30 * MINUTE,
  HOUR,
  3 * HOUR,
  6 * HOUR,
  12 * HOUR,
  24 * HOUR,
] as const;

/** One hour on the scale when the view opens. */
export const DEFAULT_ZOOM = 3;

/** Labels never come closer than this, in pixels. */
export const LABEL_MIN_PX = 40;

/** What the scale shows: from `topMs` (at the top) down `spanMs` into the past. */
export interface ScaleView {
  topMs: number;
  /** An index into ZOOM_SPANS_MS. */
  zoom: number;
}

export function spanOf(view: ScaleView): number {
  return ZOOM_SPANS_MS[clampZoom(view.zoom)] ?? HOUR;
}

export function clampZoom(zoom: number): number {
  return Math.max(0, Math.min(ZOOM_SPANS_MS.length - 1, Math.round(zoom)));
}

/** Pixels from the top of a scale `heightPx` high to the moment `timeMs`. */
export function positionOf(timeMs: number, view: ScaleView, heightPx: number): number {
  return ((view.topMs - timeMs) / spanOf(view)) * heightPx;
}

/** The moment at `y` pixels from the top; the inverse of `positionOf`. */
export function timeAt(y: number, view: ScaleView, heightPx: number): number {
  return view.topMs - (y / Math.max(1, heightPx)) * spanOf(view);
}

/** Labels along a horizontal scale are words side by side, so they need more room. */
export const LABEL_MIN_ALONG_PX = 76;

/**
 * The minutes between two labels: the finest step that leaves `minPx` between them (LABEL_MIN_PX
 * down a vertical scale; `LABEL_MIN_ALONG_PX` along a horizontal one).
 */
export function labelStepMinutes(
  view: ScaleView,
  heightPx: number,
  minPx: number = LABEL_MIN_PX,
): number {
  return tickStep(spanOf(view), Math.max(1, heightPx), minPx);
}

export interface ScaleLabel {
  timeMs: number;
  /** Pixels from the top. */
  y: number;
  text: string;
  /** The first moment of a day: labelled with the date instead of a time. */
  day: boolean;
}

/** The labels down the side of the scale, top first. */
export function scaleLabels(
  clock: ZoneClock,
  view: ScaleView,
  heightPx: number,
  minPx: number = LABEL_MIN_PX,
): ScaleLabel[] {
  const step = labelStepMinutes(view, heightPx, minPx);
  const bottom = view.topMs - spanOf(view);
  const ticks = clock.ticks(bottom, view.topMs, step);
  // Every day that begins on the view is labelled with its date, also where its first instant
  // is no label time (a day that begins at 1 AM, after a change of clocks at midnight).
  const days: number[] = [];
  for (let at = clock.startOfDay(view.topMs); at >= bottom; at = clock.startOfDay(at - 1)) {
    if (at <= view.topMs) days.push(at);
  }
  const y = (timeMs: number) => positionOf(timeMs, view, heightPx);
  const times = ticks.filter(
    (timeMs) => days.includes(timeMs) || days.every((day) => Math.abs(y(day) - y(timeMs)) >= minPx),
  );
  return [...new Set([...times, ...days])]
    .sort((a, b) => b - a)
    .map((timeMs) => {
      const day = days.includes(timeMs);
      return {
        timeMs,
        y: y(timeMs),
        // A day's first label says which day it is, at any zoom.
        text: day ? clock.tickLabel(timeMs, 1440) : clock.tickLabel(timeMs, step),
        day,
      };
    });
}

/** The top of the scale can never be later than now: the future has no footage. */
export function clampTop(topMs: number, nowMs: number): number {
  return Math.min(topMs, nowMs);
}

/**
 * One zoom level finer (`-1`) or coarser (`+1`), keeping `anchorMs` (the playhead) where it is
 * on the scale; the top stays at or before now.
 */
export function zoomBy(
  view: ScaleView,
  direction: -1 | 1,
  anchorMs: number,
  nowMs: number,
): ScaleView {
  const zoom = clampZoom(view.zoom + direction);
  if (zoom === clampZoom(view.zoom)) return view;
  const fraction = (view.topMs - anchorMs) / spanOf(view);
  const span = ZOOM_SPANS_MS[zoom] ?? HOUR;
  return { zoom, topMs: clampTop(anchorMs + fraction * span, nowMs) };
}

/** Moves the view so that `timeMs` is on it, with a little room; a moment on it moves nothing. */
export function showMoment(view: ScaleView, timeMs: number, nowMs: number): ScaleView {
  const span = spanOf(view);
  const margin = span / 10;
  if (timeMs > view.topMs - margin) {
    return { ...view, topMs: clampTop(timeMs + margin, nowMs) };
  }
  if (timeMs < view.topMs - span + margin) return { ...view, topMs: timeMs + span - margin };
  return view;
}

/** How far one arrow key moves the playhead: one label step. Page Up and Down move ten of them. */
export function keyStepMs(view: ScaleView, heightPx: number, minPx: number = LABEL_MIN_PX): number {
  return labelStepMinutes(view, heightPx, minPx) * MINUTE;
}

const SECOND = 1000;

/**
 * The gap between two minor ticks for labels `labelStep` minutes apart: 1 minute between labels
 * every 10 minutes, 5 between every 30, 15 between every hour. It always divides the label step.
 */
export function minorStepMs(labelStep: number): number {
  if (labelStep <= 1) return 10 * SECOND;
  if (labelStep <= 2) return 30 * SECOND;
  if (labelStep <= 10) return MINUTE;
  if (labelStep <= 30) return 5 * MINUTE;
  if (labelStep <= 60) return 15 * MINUTE;
  if (labelStep <= 180) return 30 * MINUTE;
  if (labelStep <= 360) return HOUR;
  if (labelStep <= 720) return 2 * HOUR;
  return 6 * HOUR;
}

/** Minor ticks closer than this, in pixels, are a blur and are not drawn. */
export const MINOR_TICK_MIN_PX = 3;

export interface MinorTick {
  timeMs: number;
  /** Pixels from the top. */
  y: number;
}

/**
 * The short ticks between the labels, for the range on view only (so a long scale costs no more
 * than a short one). The step follows the labels, so the ticks follow the zoom. A moment that
 * has a label has no minor tick: the label's own tick is the longer one. Top first.
 */
export function minorTicks(
  clock: ZoneClock,
  view: ScaleView,
  heightPx: number,
  minPx: number = LABEL_MIN_PX,
): MinorTick[] {
  const labelStep = labelStepMinutes(view, heightPx, minPx);
  const step = minorStepMs(labelStep);
  const span = spanOf(view);
  if ((step / span) * heightPx < MINOR_TICK_MIN_PX) return [];
  const bottom = view.topMs - span;
  // The labels drawn: a label the overlap with a day's label took away keeps its minor tick.
  const labelled = new Set(scaleLabels(clock, view, heightPx, minPx).map((label) => label.timeMs));
  const out: MinorTick[] = [];
  const keep = (timeMs: number) => {
    if (!labelled.has(timeMs)) out.push({ timeMs, y: positionOf(timeMs, view, heightPx) });
  };
  if (step < MINUTE) {
    // Whole minutes are the same on every zone's wall clock, so seconds can be had from the epoch.
    for (let at = Math.floor(view.topMs / step) * step; at >= bottom; at -= step) keep(at);
    return out;
  }
  const times = clock.ticks(bottom, view.topMs, step / MINUTE);
  for (let index = times.length - 1; index >= 0; index--) keep(times[index] ?? 0);
  return out;
}
