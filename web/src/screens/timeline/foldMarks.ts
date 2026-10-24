import type { BoxEventModel } from '../../api/types';
import { positionOf, type ScaleView } from '../timeScale';

/** Marks closer than this along the scale (pixels) fold into one: the least size of a target. */
export const FOLD_GAP_PX = 44;

/** One thing drawn on the scale: a single event, or several folded together. */
export interface FoldedMark {
  key: string;
  /** Newest first. */
  events: BoxEventModel[];
  /** Pixels from the top (the now end) of the scale to the start of the first event. */
  startY: number;
  /** Pixels to the end of a single event (its start when it has no end yet is `now`). */
  endY: number;
}

/**
 * The marks of `events` on a scale `heightPx` long: one per event at its start, and the events
 * whose marks would be closer than `gapPx` folded into one that keeps them all (the popover of a
 * fold lists each event, so no source is lost behind a count).
 */
export function foldMarks(
  events: readonly BoxEventModel[],
  view: ScaleView,
  heightPx: number,
  nowMs: number,
  gapPx: number = FOLD_GAP_PX,
): FoldedMark[] {
  const placed = events
    .map((event) => {
      const startMs = Date.parse(event.start);
      const endMs = event.end === null ? nowMs : Date.parse(event.end);
      return {
        event,
        startY: positionOf(startMs, view, heightPx),
        endY: positionOf(Math.max(startMs, endMs), view, heightPx),
      };
    })
    .filter((item) => item.startY >= -gapPx / 2 && item.startY <= heightPx + gapPx / 2)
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
    };
  });
}
