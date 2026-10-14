/*
 * The stretch of time the timeline shows, and how zoom and pan change it. Pure arithmetic on
 * milliseconds: the bar is linear in real time, so a day of 25 hours is 25 hours wide.
 */

export interface View {
  fromMs: number;
  toMs: number;
}

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

/** The closest the bar zooms in: five minutes across. */
export const MIN_SPAN_MS = 5 * MINUTE;
/** The furthest it zooms out: a week across. */
export const MAX_SPAN_MS = 7 * DAY;
/** The API refuses ranges that start before the year 2000. */
export const EARLIEST_MS = Date.UTC(2000, 0, 1);

/**
 * Keeps a view within what can be shown: a span between the limits, nothing before the year
 * 2000 and nothing after `latestMs` (the screen passes the end of the local day of now, so
 * today can be shown whole, its future empty).
 */
export function clampView(view: View, latestMs: number): View {
  const span = Math.min(MAX_SPAN_MS, Math.max(MIN_SPAN_MS, view.toMs - view.fromMs));
  const centre = (view.fromMs + view.toMs) / 2;
  let fromMs = centre - span / 2;
  if (fromMs + span > latestMs) fromMs = latestMs - span;
  if (fromMs < EARLIEST_MS) fromMs = EARLIEST_MS;
  return { fromMs: Math.round(fromMs), toMs: Math.round(fromMs + span) };
}

/** Zooms by `factor` (below 1 is in) around `anchorMs`, which stays where it is on the bar. */
export function zoomView(view: View, factor: number, anchorMs: number, latestMs: number): View {
  const span = view.toMs - view.fromMs;
  const next = Math.min(MAX_SPAN_MS, Math.max(MIN_SPAN_MS, span * factor));
  const anchor = Math.min(view.toMs, Math.max(view.fromMs, anchorMs));
  const share = span > 0 ? (anchor - view.fromMs) / span : 0.5;
  const fromMs = anchor - share * next;
  return clampView({ fromMs, toMs: fromMs + next }, latestMs);
}

/** Moves the view by `deltaMs`, later when positive. */
export function panView(view: View, deltaMs: number, latestMs: number): View {
  return clampView({ fromMs: view.fromMs + deltaMs, toMs: view.toMs + deltaMs }, latestMs);
}

/** The view moved just enough to show `timeMs`, centred on it when it was outside. */
export function showing(view: View, timeMs: number, latestMs: number): View {
  if (timeMs >= view.fromMs && timeMs <= view.toMs) return view;
  const half = (view.toMs - view.fromMs) / 2;
  return clampView({ fromMs: timeMs - half, toMs: timeMs + half }, latestMs);
}
