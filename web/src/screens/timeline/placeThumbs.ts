import type { BoxEventModel } from '../../api/types';
import { kindLook } from '../../events/eventKinds';
import { positionOf, spanOf, type ScaleView } from '../timeScale';
import { FOLD_GAP_PX, foldEvents } from './foldMarks';

/** The room between two pictures of the strip, along the scale. */
export const THUMB_GAP_PX = 4;

/** Events that share one picture: the earliest, where the picture is, and how many later ones it hides. */
export interface ThumbGroup {
  event: BoxEventModel;
  /** Where the picture's mark is: the start of the newest event of the earliest mark. */
  startMs: number;
  /** The later events that would have overlapped this picture and are counted in its "+N". */
  hidden: number;
  /** Every event the picture shows or counts (`hidden` + 1): a phone's card says how many, and their kinds. */
  events: BoxEventModel[];
  /**
   * The picture carries its kind's badge: its events are of more than one kind (by their
   * pictogram), or some of them fold into one count pill on the scale, which shows a number, not
   * the kind. Where the scale shows the kind's mark, none.
   */
  badge: boolean;
}

/** The pictogram an event's kind is drawn with: two events with the same one are of one kind here. */
const iconOf = (event: BoxEventModel): string => kindLook(event.source, event.kind).icon;

/** One picture of the strip: its event, where its middle is (pixels from the now end), and how many it hides. */
export interface PlacedThumb {
  event: BoxEventModel;
  /**
   * Pixels from the top (the now end) of the scale to the middle of the picture: always its mark
   * (`markAlong`), so the line from the mark to the picture is straight across.
   * Near an end it may lie partly past the scale, and the strip's edge cuts it.
   */
  along: number;
  /** Pixels from the top of the scale to the event's start, where its mark is. */
  markAlong: number;
  /** The later events that would have overlapped this picture and are hidden behind its "+N". */
  hidden: number;
  /** Every event the picture shows or counts (`ThumbGroup.events`). */
  events: BoxEventModel[];
  /** The picture shows its own event's kind (`ThumbGroup.badge`). */
  badge: boolean;
}

/**
 * Which events share a picture at a zoom that shows `spanMs` on `lengthPx`. A picture belongs to
 * the marks (`foldEvents`), so its line always ends on a pill: walked from the earliest mark, a mark
 * less than a picture and a gap after the first mark of the last picture joins it (its "+N"); any
 * other starts a picture of its own, level with that mark. The picture plays the earliest of its
 * events. Made from the events and the zoom alone, never from where the view is scrolled, so a pan
 * never regroups them.
 */
export function groupThumbs(
  events: readonly BoxEventModel[],
  spanMs: number,
  lengthPx: number,
  thumbAlongPx: number,
  gapPx: number = THUMB_GAP_PX,
  foldGapPx: number = FOLD_GAP_PX,
): ThumbGroup[] {
  if (lengthPx <= 0 || spanMs <= 0) return [];
  const apartMs = ((thumbAlongPx + gapPx) * spanMs) / lengthPx;
  const folds = foldEvents(events, spanMs, lengthPx, foldGapPx).reverse();
  const groups: ThumbGroup[] = [];
  for (const fold of folds) {
    const last = groups[groups.length - 1];
    if (last && fold.startMs - last.startMs < apartMs) {
      last.hidden += fold.events.length;
      last.events.push(...fold.events);
      const icon = iconOf(last.event);
      if (!last.badge)
        last.badge = fold.events.length > 1 || fold.events.some((one) => iconOf(one) !== icon);
      continue;
    }
    // A fold lists its events newest first: the picture plays its earliest.
    const earliest = fold.events[fold.events.length - 1];
    if (!earliest) continue;
    const icon = iconOf(earliest);
    groups.push({
      event: earliest,
      startMs: fold.startMs,
      hidden: fold.events.length - 1,
      events: [...fold.events],
      // A count pill (a fold of several) or kinds mixed in it.
      badge: fold.events.length > 1 || fold.events.some((one) => iconOf(one) !== icon),
    });
  }
  return groups;
}

/**
 * Where the pictures of `groups` lie on a view `lengthPx` long: each at its event's mark, and only
 * those whose box reaches into the strip (the scale and `insetPx` past either end of it), so that
 * near an end a picture scrolls out with the content, cut by the strip's edge, rather than vanishing.
 */
export function placeGroups(
  groups: readonly ThumbGroup[],
  view: ScaleView,
  lengthPx: number,
  thumbAlongPx: number,
  insetPx: number,
): PlacedThumb[] {
  if (lengthPx < thumbAlongPx) return [];
  const half = thumbAlongPx / 2;
  const placed: PlacedThumb[] = [];
  for (const { event, startMs, hidden, events, badge } of groups) {
    const markAlong = positionOf(startMs, view, lengthPx);
    if (markAlong + half <= -insetPx || markAlong - half >= lengthPx + insetPx) continue;
    placed.push({ event, along: markAlong, markAlong, hidden, events, badge });
  }
  return placed;
}

/**
 * The pictures of the strip under (or beside) the scale: one per group of marks (`groupThumbs`),
 * level with its earliest mark, `thumbAlongPx` long along the scale, never overlapping. So at any
 * zoom, and on a phone's short scale, the strip shows only what fits, and a pan only moves it.
 */
export function placeThumbs(
  events: readonly BoxEventModel[],
  view: ScaleView,
  lengthPx: number,
  thumbAlongPx: number,
  gapPx: number = THUMB_GAP_PX,
  insetPx = 0,
): PlacedThumb[] {
  const groups = groupThumbs(events, spanOf(view), lengthPx, thumbAlongPx, gapPx);
  return placeGroups(groups, view, lengthPx, thumbAlongPx, insetPx);
}
