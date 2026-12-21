import { useLayoutEffect, useRef, useState, type RefObject } from 'react';
import { measureFitBox } from './fitBox';

/** The room the grid fills: its width, the height it may take, and its scroll bar's width. */
export interface FitRoom {
  width: number;
  height: number;
  /** Taken from the width where the rows scroll; 0 (or left out) where scroll bars overlay. */
  scrollbar?: number;
}

/**
 * The measures after the first: the rows it gives may take or free a scroll bar's width. Two, as
 * a grid shown again runs the first of them on the room it had before; a count, so never a loop.
 */
const REMEASURES = 2;

/** The room measured now, as a state update: the same object where nothing changed. */
function roomOf(target: HTMLElement) {
  const box = measureFitBox(target);
  return (last: FitRoom | null): FitRoom | null =>
    box === null
      ? null
      : last?.width === box.width && last.height === box.height && last.scrollbar === box.scrollbar
        ? last
        : box;
}

/**
 * Measures the grid's room (`measureFitBox`) as it mounts, before the first paint, on every resize
 * of the grid, its column or what scrolls it, and whenever `layout` (what is drawn around the
 * grid: full screen, Playback, the cards) changes. As the grid mounts its rows are not set yet and may
 * give the page a scroll bar, which narrows it: it is measured once more with its rows in place,
 * still before the first paint. Null while not `enabled` and where there is
 * nothing to measure: the grid then lays itself out as it would anyway.
 */
export function useFitRoom(
  list: RefObject<HTMLElement | null>,
  enabled: boolean,
  layout: string,
): FitRoom | null {
  const [room, setRoom] = useState<FitRoom | null>(null);
  /** Measures left to take of the room as the rows change it. */
  const again = useRef(0);
  useLayoutEffect(() => {
    const target = list.current;
    if (!enabled || !target) return undefined;
    const measure = () => {
      setRoom(roomOf(target));
    };
    again.current = REMEASURES;
    measure();
    window.addEventListener('resize', measure);
    if (typeof ResizeObserver === 'undefined') {
      return () => {
        window.removeEventListener('resize', measure);
      };
    }
    const observer = new ResizeObserver(measure);
    // The grid (a scroll bar of its own), its column (its width, and anything above or under the
    // grid) and the page. The grid's height is the room's, so measuring again finds the same room.
    observer.observe(target);
    for (let at = target.parentElement; at !== null; at = at.parentElement) observer.observe(at);
    // What lies above the grid in its column (the cards, the alerts) moves its top.
    for (let at = target.previousElementSibling; at !== null; at = at.previousElementSibling) {
      observer.observe(at);
    }
    return () => {
      window.removeEventListener('resize', measure);
      observer.disconnect();
    };
  }, [list, enabled, layout]);
  useLayoutEffect(() => {
    const target = list.current;
    if (!enabled || !target || room === null || again.current === 0) return;
    again.current -= 1;
    setRoom(roomOf(target));
  }, [list, enabled, room]);
  return enabled ? room : null;
}
