import type { BoxEventModel } from '../../api/types';
import { positionOf, spanOf, type ScaleView } from '../timeScale';

/** Marks closer than this along the scale (pixels) fold into one: the least size of a target. */
export const FOLD_GAP_PX = 44;

/** One thing drawn on the scale: a single event, or several folded together. */
export interface FoldedMark {
  key: string;
  /** Newest first. */
  events: BoxEventModel[];
  /** Pixels from the top (the now end) of the scale to the glyph: the start, kept on the scale. */
  startY: number;
  /** Pixels to the end of the length line (an event with no end yet runs to now), kept on the scale. */
  endY: number;
  /** An event's start is before what the scale shows: the glyph waits at the edge, the words keep the real start. */
  clipped: boolean;
}

/** Events folded into one mark, before the view places it: its newest event's start is the mark's. */
export interface Fold {
  key: string;
  /** Newest first. */
  events: BoxEventModel[];
  /** The newest event's start: where the mark's glyph is. */
  startMs: number;
}

const clamp = (value: number, least: number, most: number) =>
  Math.max(least, Math.min(most, value));

const keyOf = (events: readonly BoxEventModel[]) => {
  const first = events[0];
  if (!first) throw new Error('A group of marks is never empty.');
  return events.length === 1 ? first.id : `fold:${first.id}`;
};

/**
 * Which events fold into one mark at a zoom that shows `spanMs` on `heightPx`: walked from the
 * newest, an event that starts less than `gapPx` before the newest of the fold joins it. Made from
 * the events and the zoom alone, never from where the view is scrolled, so a pan never refolds
 * them, and the strip's pictures, which
 * lie level with these marks, never regroup either.
 */
export function foldEvents(
  events: readonly BoxEventModel[],
  spanMs: number,
  heightPx: number,
  gapPx: number = FOLD_GAP_PX,
): Fold[] {
  if (heightPx <= 0 || spanMs <= 0) return [];
  const gapMs = (gapPx * spanMs) / heightPx;
  const items = events
    .map((event) => ({ event, startMs: Date.parse(event.start) }))
    .filter((item) => Number.isFinite(item.startMs))
    .sort((a, b) => b.startMs - a.startMs || a.event.id.localeCompare(b.event.id));
  const folds: { startMs: number; events: BoxEventModel[] }[] = [];
  for (const { event, startMs } of items) {
    const fold = folds[folds.length - 1];
    if (fold && fold.startMs - startMs < gapMs) fold.events.push(event);
    else folds.push({ startMs, events: [event] });
  }
  return folds.map((fold) => ({ ...fold, key: keyOf(fold.events) }));
}

/**
 * The marks of `events` on a scale `heightPx` long: one per fold (`foldEvents`) with an event whose
 * time (its start to its end, or to now) overlaps what the scale shows, at its newest start, or at
 * an edge when that is past it. Events that began before what the scale shows wait at its foot in
 * one mark, folded into the last mark above when that is closer than `gapPx` (the popover of a
 * fold lists each event, so no source is lost behind a count).
 */
export function foldMarks(
  events: readonly BoxEventModel[],
  view: ScaleView,
  heightPx: number,
  nowMs: number,
  gapPx: number = FOLD_GAP_PX,
): FoldedMark[] {
  const fromMs = view.topMs - spanOf(view);
  const endOf = (event: BoxEventModel, startMs: number) =>
    Math.max(startMs, event.end === null ? nowMs : Date.parse(event.end));
  const shows = (event: BoxEventModel) => {
    const startMs = Date.parse(event.start);
    return endOf(event, startMs) >= fromMs && startMs <= view.topMs;
  };
  const marks: FoldedMark[] = [];
  /** The events of folds that began before the view: one mark at its foot. */
  const atFoot: BoxEventModel[] = [];
  for (const fold of foldEvents(events, spanOf(view), heightPx, gapPx)) {
    if (!fold.events.some(shows)) continue;
    if (fold.startMs < fromMs) {
      atFoot.push(...fold.events);
      continue;
    }
    marks.push(markOf(fold.events, fold.key, view, heightPx, nowMs));
  }
  if (atFoot.length > 0) {
    const last = marks[marks.length - 1];
    if (last && heightPx - last.startY < gapPx) {
      const merged = [...last.events, ...atFoot];
      marks[marks.length - 1] = markOf(merged, keyOf(merged), view, heightPx, nowMs);
    } else marks.push(markOf(atFoot, keyOf(atFoot), view, heightPx, nowMs));
  }
  return marks;
}

function markOf(
  events: BoxEventModel[],
  key: string,
  view: ScaleView,
  heightPx: number,
  nowMs: number,
): FoldedMark {
  const first = events[0];
  if (!first) throw new Error('A group of marks is never empty.');
  const startOf = (event: BoxEventModel) => positionOf(Date.parse(event.start), view, heightPx);
  const startMs = Date.parse(first.start);
  const endMs = Math.max(startMs, first.end === null ? nowMs : Date.parse(first.end));
  return {
    key,
    events,
    startY: clamp(startOf(first), 0, heightPx),
    endY: clamp(positionOf(endMs, view, heightPx), 0, heightPx),
    clipped: events.some((event) => startOf(event) > heightPx),
  };
}
