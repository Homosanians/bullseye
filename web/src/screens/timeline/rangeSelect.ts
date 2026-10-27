/*
 * The clip range on the time scale (a case's clip, or later an export), as plain functions: the
 * span a range starts with, a handle or the whole span moved, the I and O keys, the limits of a
 * clip, and the parts of the span with no footage. The layer (RangeLayer.tsx) and the session
 * (useRangeSelect.ts) only draw and keep what these return.
 */
import { subtract, type Span } from '../../video/playbackSchedule';
import { ZOOM_SPANS_MS } from '../timeScale';

const SECOND = 1000;
const MINUTE = 60 * SECOND;
const HOUR = 60 * MINUTE;

/**
 * The server's limits of one clip: a second to six hours (`ClipTooLong`, CasesApi.cs). The handle
 * stops at them while it is dragged, so that the server is never asked for a clip it refuses.
 */
export const MIN_CLIP_MS = SECOND;
export const MAX_CLIP_MS = 6 * HOUR;

/** A range opens this long before the playhead and ends this long after it. */
export const AROUND_MS = 30 * SECOND;

/** One clip: from `startMs` to `endMs`, whole seconds (the dialog's fields hold seconds). */
export interface ClipRange {
  startMs: number;
  endMs: number;
}

export type RangeEdge = 'start' | 'end';

/** Which limit a move stopped at, if any: the shortest clip, the longest, or now. */
export type RangeLimit = 'min' | 'max' | 'now' | null;

/** What a move of the range answers: where it is, and whether it stopped at a limit. */
export interface RangeMove {
  range: ClipRange;
  limited: RangeLimit;
}

/** What bounds a range: nothing later than now. */
export interface RangeBounds {
  nowMs: number;
}

const toSecond = (ms: number): number => Math.round(ms / SECOND) * SECOND;
const floorSecond = (ms: number): number => Math.floor(ms / SECOND) * SECOND;

/** The latest a range may end: now, in whole seconds. */
function latest(bounds: RangeBounds): number {
  return floorSecond(bounds.nowMs);
}

/**
 * The range a selection starts with: from the playhead −30 s to +30 s, clamped to the footage
 * around the playhead (a recording that starts or ends inside it) and to now.
 */
export function defaultRange(
  playheadMs: number,
  bounds: RangeBounds,
  footage: readonly Span[] = [],
): ClipRange {
  let start = toSecond(playheadMs) - AROUND_MS;
  let end = toSecond(playheadMs) + AROUND_MS;
  const around = footage.find((span) => span.startMs <= playheadMs && span.endMs > playheadMs);
  if (around) {
    start = Math.max(start, around.startMs);
    end = Math.min(end, around.endMs);
  }
  end = Math.min(floorSecond(end), latest(bounds));
  start = Math.max(0, toSecond(start));
  if (end - start < MIN_CLIP_MS) start = end - MIN_CLIP_MS;
  return { startMs: start, endMs: end };
}

/**
 * One handle moved to `timeMs`: it stops a second short of the other end, six hours from it, and
 * at now. The other end stays where it is.
 */
export function moveEdge(
  range: ClipRange,
  edge: RangeEdge,
  timeMs: number,
  bounds: RangeBounds,
): RangeMove {
  const wanted = toSecond(timeMs);
  if (edge === 'start') {
    let start = wanted;
    let limited: RangeLimit = null;
    if (start > range.endMs - MIN_CLIP_MS) {
      start = range.endMs - MIN_CLIP_MS;
      limited = 'min';
    } else if (range.endMs - start > MAX_CLIP_MS) {
      start = range.endMs - MAX_CLIP_MS;
      limited = 'max';
    }
    return { range: { startMs: start, endMs: range.endMs }, limited };
  }
  let end = wanted;
  let limited: RangeLimit = null;
  if (end > latest(bounds)) {
    end = latest(bounds);
    limited = 'now';
  }
  if (end < range.startMs + MIN_CLIP_MS) {
    end = range.startMs + MIN_CLIP_MS;
    limited = 'min';
  } else if (end - range.startMs > MAX_CLIP_MS) {
    end = range.startMs + MAX_CLIP_MS;
    limited = 'max';
  }
  return { range: { startMs: range.startMs, endMs: end }, limited };
}

/** The whole span moved by `deltaMs`, its length kept; it stops at now. */
export function moveSpan(range: ClipRange, deltaMs: number, bounds: RangeBounds): RangeMove {
  const length = range.endMs - range.startMs;
  let start = toSecond(range.startMs + deltaMs);
  let limited: RangeLimit = null;
  if (start + length > latest(bounds)) {
    start = latest(bounds) - length;
    limited = 'now';
  }
  return { range: { startMs: start, endMs: start + length }, limited };
}

/**
 * The I key: the start at the playhead. A playhead at or past the end takes the end along, to the
 * default length after it (clamped to now); the six hours hold either way.
 */
export function startAt(range: ClipRange, timeMs: number, bounds: RangeBounds): RangeMove {
  const start = Math.min(toSecond(timeMs), latest(bounds) - MIN_CLIP_MS);
  if (start <= range.endMs - MIN_CLIP_MS) {
    if (range.endMs - start <= MAX_CLIP_MS) {
      return { range: { startMs: start, endMs: range.endMs }, limited: null };
    }
    return { range: { startMs: start, endMs: start + MAX_CLIP_MS }, limited: 'max' };
  }
  const end = Math.min(start + 2 * AROUND_MS, latest(bounds));
  return { range: { startMs: start, endMs: end }, limited: null };
}

/** The O key: the end at the playhead. A playhead at or before the start takes the start along. */
export function endAt(range: ClipRange, timeMs: number, bounds: RangeBounds): RangeMove {
  const end = Math.min(toSecond(timeMs), latest(bounds));
  const limited: RangeLimit = toSecond(timeMs) > latest(bounds) ? 'now' : null;
  if (end >= range.startMs + MIN_CLIP_MS) {
    if (end - range.startMs <= MAX_CLIP_MS) {
      return { range: { startMs: range.startMs, endMs: end }, limited };
    }
    return { range: { startMs: end - MAX_CLIP_MS, endMs: end }, limited: 'max' };
  }
  return { range: { startMs: end - 2 * AROUND_MS, endMs: end }, limited };
}

/** A handle nudged by `deltaMs` (an arrow key): the same stops as a drag. */
export function nudgeEdge(
  range: ClipRange,
  edge: RangeEdge,
  deltaMs: number,
  bounds: RangeBounds,
): RangeMove {
  return moveEdge(range, edge, (edge === 'start' ? range.startMs : range.endMs) + deltaMs, bounds);
}

/**
 * How far a handle can go with the other end where it is: the start from six hours before the end
 * to a second before it; the end from a second after the start to six hours after it, or now.
 */
export function edgeBounds(
  range: ClipRange,
  edge: RangeEdge,
  bounds: RangeBounds,
): { minMs: number; maxMs: number } {
  if (edge === 'start') {
    return { minMs: range.endMs - MAX_CLIP_MS, maxMs: range.endMs - MIN_CLIP_MS };
  }
  return {
    minMs: range.startMs + MIN_CLIP_MS,
    maxMs: Math.max(
      range.startMs + MIN_CLIP_MS,
      Math.min(range.startMs + MAX_CLIP_MS, latest(bounds)),
    ),
  };
}

/** An arrow key moves a handle a second; with Shift, ten. */
export const NUDGE_MS = SECOND;
export const NUDGE_LARGE_MS = 10 * SECOND;

/**
 * The parts of the range with no footage, as far as the coverage held can say: only inside the
 * window it was asked for (`known`), since past it nothing is known, which is not a gap.
 */
export function gapsIn(
  range: ClipRange,
  footage: readonly Span[],
  known: { fromMs: number; toMs: number } | null,
): Span[] {
  if (known === null) return [];
  const from = Math.max(range.startMs, known.fromMs);
  const to = Math.min(range.endMs, known.toMs);
  if (to <= from) return [];
  return subtract([{ startMs: from, endMs: to }], footage);
}

/**
 * The zoom a range opens at: the closest at which the span is at most a third of the scale, so
 * that its handles are apart; never further out than the zoom it was at.
 */
export function zoomFor(range: ClipRange, zoom: number): number {
  const length = range.endMs - range.startMs;
  const fit = ZOOM_SPANS_MS.findIndex((span) => span >= 3 * length);
  return fit >= 0 && fit < zoom ? fit : zoom;
}

/** What the note under a stopped handle says. */
export function limitWords(limited: RangeLimit): string | null {
  switch (limited) {
    case 'max':
      return 'A clip is at most 6 hours.';
    case 'min':
      return 'A clip is at least 1 second.';
    case 'now':
      return 'A clip can’t end in the future.';
    default:
      return null;
  }
}
