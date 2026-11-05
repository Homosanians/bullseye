/*
 * What the time scroller's track says while coverage is still being fetched, and how the hover
 * pill keeps clear of the playhead: plain functions, drawn by TimeScroller. Beside
 * scrollerTrack.ts, which says what the loaded coverage holds.
 */
import type { Span } from '../video/playbackSchedule';
import { shadeSpans, type Qualities, type TrackBar } from './scrollerTrack';
import { positionOf, spanOf, type ScaleView } from './timeScale';

/**
 * What the track draws for each state, in pixels and opacity. The stylesheet draws the same
 * (`.scrollerTrackBar`) and a test reads it back. Thickness says it as well as shade does, so
 * that the difference does not rest on colour alone.
 */
export const TRACK_LOOK = {
  /** Both qualities: the full bar. */
  full: { thicknessPx: 6, opacity: 1 },
  /** Low quality only: thinner, on the same axis, and softer. */
  low: { thicknessPx: 3, opacity: 0.55 },
  /** Nothing recorded: no bar. */
  nothing: { thicknessPx: 0, opacity: 0 },
} as const;

const within = (spans: readonly Span[], ms: number) =>
  spans.some((span) => ms >= span.startMs && ms < span.endMs);

/** What the track draws at a moment: one of the three looks above. */
export function trackStateAt(q: Qualities, ms: number): keyof typeof TRACK_LOOK {
  const { full, low } = shadeSpans(q);
  if (within(full, ms)) return 'full';
  if (within(low, ms)) return 'low';
  return 'nothing';
}

const MINUTE_MS = 60_000;

/** A stretch of time. */
export interface Window {
  fromMs: number;
  toMs: number;
}

/**
 * The window of coverage to ask for: the view's own range and one view's length more above and
 * below it (so that scrolling on by a screen rarely meets a part that is not loaded), in whole
 * minutes, never later than the minute after now and never wider than `maxMs` (what the box
 * answers: the view's own range is kept first, then the margin above it).
 */
export function prefetchWindow(view: ScaleView, nowMs: number, maxMs: number): Window {
  const span = spanOf(view);
  const visibleFrom = Math.floor((view.topMs - span) / MINUTE_MS) * MINUTE_MS;
  const visibleTo = Math.ceil(view.topMs / MINUTE_MS) * MINUTE_MS;
  const latest = Math.ceil(nowMs / MINUTE_MS) * MINUTE_MS;
  const to = Math.max(
    visibleTo,
    Math.min(Math.ceil((view.topMs + span) / MINUTE_MS) * MINUTE_MS, latest),
  );
  let from = Math.floor((view.topMs - 2 * span) / MINUTE_MS) * MINUTE_MS;
  if (to - from <= maxMs) return { fromMs: from, toMs: to };
  // Too wide: the view's own range first, then the margin above it, and the margin below last.
  const room = Math.max(0, maxMs - (visibleTo - visibleFrom));
  from = Math.max(from, visibleFrom - room);
  return { fromMs: from, toMs: Math.min(to, from + maxMs) };
}

/**
 * The parts of what the view shows (its range, up to now) that the loaded coverage does not hold:
 * where the skeleton is drawn. The loaded coverage is one window, or the blocks held (they may
 * leave holes, where a block is not drawn); none: all of it.
 */
export function unloadedSpans(
  view: ScaleView,
  loaded: Window | readonly Window[] | null,
  nowMs: number,
): Span[] {
  const from = view.topMs - spanOf(view);
  const to = Math.min(view.topMs, nowMs);
  if (to <= from) return [];
  const windows = loaded === null ? [] : 'fromMs' in loaded ? [loaded] : loaded;
  // A window asked for within the last minutes reaches to now: what happened since is not a gap.
  const reach = (window: Window) =>
    window.toMs >= nowMs - 2 * MINUTE_MS ? Math.max(window.toMs, nowMs) : window.toMs;
  const held = windows
    .map((window) => ({ fromMs: window.fromMs, toMs: reach(window) }))
    .sort((a, b) => a.fromMs - b.fromMs);
  const spans: Span[] = [];
  let at = from;
  for (const window of held) {
    if (window.toMs <= at) continue;
    if (window.fromMs >= to) break;
    if (window.fromMs > at) spans.push({ startMs: at, endMs: window.fromMs });
    at = Math.max(at, window.toMs);
  }
  if (at < to) spans.push({ startMs: at, endMs: to });
  return spans.filter((span) => span.endMs > span.startMs);
}

export interface SkeletonBar {
  /** Pixels from the top of the scale. */
  top: number;
  height: number;
}

/** The skeleton's bars on the view, top first. */
export function skeletonBars(
  spans: readonly Span[],
  view: ScaleView,
  heightPx: number,
): SkeletonBar[] {
  const bottom = view.topMs - spanOf(view);
  return spans
    .map((span) => {
      const top = positionOf(Math.min(span.endMs, view.topMs), view, heightPx);
      const end = positionOf(Math.max(span.startMs, bottom), view, heightPx);
      return { top, height: Math.max(1, end - top) };
    })
    .sort((a, b) => a.top - b.top);
}

/** Whether `ms` lies in a span that is still loading. */
export function loadingAt(spans: readonly Span[], ms: number): boolean {
  return within(spans, ms);
}

/** The run of one state that a moment is in: the bar under the pointer. */
export function barAt(bars: readonly TrackBar[], ms: number): TrackBar | null {
  return bars.find((bar) => ms >= bar.fromMs && ms < bar.toMs) ?? null;
}

/**
 * Which side of the hover line the hover pill sits on, so that it never covers the playhead's
 * pill and stays inside the scale: `before` (smaller along the scale: above a vertical scale's
 * line) when that is clear, else `after`; where both leave the scale, the one with more room;
 * `hidden` when the playhead is in the way on both sides (the pointer is on it). Sizes are in
 * pixels along the scale; the playhead's pill is centred on its line; `bounds` is the scale's
 * extent along itself.
 */
export function pillSide(
  pointerAlong: number,
  playheadAlong: number | null,
  pillSize: number,
  playheadSize: number,
  bounds: { from: number; to: number } | null = null,
): 'before' | 'after' | 'hidden' {
  const lo = playheadAlong === null ? 0 : playheadAlong - playheadSize / 2;
  const hiEdge = playheadAlong === null ? 0 : playheadAlong + playheadSize / 2;
  const meets = (from: number, to: number) => playheadAlong !== null && from < hiEdge && to > lo;
  const outside = (from: number, to: number) =>
    bounds === null ? 0 : Math.max(0, bounds.from - from) + Math.max(0, to - bounds.to);
  const sides = [
    { side: 'before' as const, from: pointerAlong - pillSize, to: pointerAlong },
    { side: 'after' as const, from: pointerAlong, to: pointerAlong + pillSize },
  ].filter((candidate) => !meets(candidate.from, candidate.to));
  if (sides.length === 0) return 'hidden';
  // The first that stays inside the scale; else the one that leaves it least.
  const best = sides.reduce((a, b) => (outside(b.from, b.to) < outside(a.from, a.to) ? b : a));
  return best.side;
}
