import type { BoxEventModel } from '../../api/types';
import { positionOf, spanOf, type ScaleView } from '../timeScale';

/** The room between two pictures of the strip, along the scale. */
export const THUMB_GAP_PX = 4;

/** One picture of the strip: its event, where its middle is (pixels from the now end), and how many it hides. */
export interface PlacedThumb {
  event: BoxEventModel;
  /** Pixels from the top (the now end) of the scale to the middle of the picture, kept on the scale. */
  along: number;
  /**
   * Pixels from the top of the scale to the event's start, where its mark is: the connector runs
   * from here to the picture. It differs from `along` only near the ends, where the picture is
   * kept whole on the scale.
   */
  markAlong: number;
  /** The later events that would have overlapped this picture and are hidden behind its "+N". */
  hidden: number;
}

/**
 * The pictures of the strip under (or beside) the scale: one per event that starts in what the
 * scale shows, at its start, `thumbAlongPx` long along the scale. They never overlap: walked from
 * the earliest, an event whose picture would touch the last one shown is hidden, and that picture
 * counts it in its "+N". So at any zoom, and on a phone's short scale, the strip shows only what fits.
 */
export function placeThumbs(
  events: readonly BoxEventModel[],
  view: ScaleView,
  lengthPx: number,
  thumbAlongPx: number,
  gapPx: number = THUMB_GAP_PX,
): PlacedThumb[] {
  if (lengthPx < thumbAlongPx) return [];
  const fromMs = view.topMs - spanOf(view);
  const half = thumbAlongPx / 2;
  const items = events
    .map((event) => ({ event, startMs: Date.parse(event.start) }))
    .filter((item) => item.startMs >= fromMs && item.startMs <= view.topMs)
    .sort((a, b) => a.startMs - b.startMs || a.event.id.localeCompare(b.event.id));
  const placed: PlacedThumb[] = [];
  for (const { event, startMs } of items) {
    const markAlong = Math.min(lengthPx, Math.max(0, positionOf(startMs, view, lengthPx)));
    const along = Math.min(lengthPx - half, Math.max(half, markAlong));
    const last = placed[placed.length - 1];
    if (last && Math.abs(last.along - along) < thumbAlongPx + gapPx) {
      last.hidden += 1;
      continue;
    }
    placed.push({ event, along, markAlong, hidden: 0 });
  }
  return placed;
}
