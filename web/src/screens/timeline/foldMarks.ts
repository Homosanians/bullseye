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

const clamp = (value: number, least: number, most: number) =>
  Math.max(least, Math.min(most, value));

/**
 * The marks of `events` on a scale `heightPx` long: one per event whose time (its start to its end,
 * or to now) overlaps what the scale shows, at its start or at the edge when it began earlier, and
 * the events whose marks would be closer than `gapPx` folded into one that keeps them all (the
 * popover of a fold lists each event, so no source is lost behind a count).
 */
export function foldMarks(
  events: readonly BoxEventModel[],
  view: ScaleView,
  heightPx: number,
  nowMs: number,
  gapPx: number = FOLD_GAP_PX,
): FoldedMark[] {
  const fromMs = view.topMs - spanOf(view);
  const placed = events
    .map((event) => {
      const startMs = Date.parse(event.start);
      const endMs = Math.max(startMs, event.end === null ? nowMs : Date.parse(event.end));
      return { event, startMs, endMs };
    })
    .filter((item) => item.endMs >= fromMs && item.startMs <= view.topMs)
    .map(({ event, startMs, endMs }) => {
      const rawStart = positionOf(startMs, view, heightPx);
      return {
        event,
        startY: clamp(rawStart, 0, heightPx),
        endY: clamp(positionOf(endMs, view, heightPx), 0, heightPx),
        clipped: rawStart > heightPx,
      };
    })
    .sort((a, b) => a.startY - b.startY || a.event.id.localeCompare(b.event.id));

  const groups: (typeof placed)[] = [];
  for (const item of placed) {
    const group = groups[groups.length - 1];
    const anchor = group?.[0];
    if (group && anchor && item.startY - anchor.startY < gapPx) group.push(item);
    else groups.push([item]);
  }
  return groups.map((group) => {
    const first = group[0];
    if (!first) throw new Error('A group of marks is never empty.');
    return {
      key: group.length === 1 ? first.event.id : `fold:${first.event.id}`,
      events: group.map((item) => item.event),
      startY: first.startY,
      endY: first.endY,
      clipped: group.some((item) => item.clipped),
    };
  });
}
