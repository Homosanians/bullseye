import { useLayoutEffect, useState, type RefObject } from 'react';
import { measureFitBox } from './fitBox';

/** The room the grid fills: its width, the height it may take, and its scroll bar's width. */
export interface FitRoom {
  width: number;
  height: number;
  /** Taken from the width where the rows scroll; 0 (or left out) where scroll bars overlay. */
  scrollbar?: number;
}

/**
 * Measures the grid's room (`measureFitBox`) as it mounts, before the first paint, on every resize
 * of the grid, its column or what scrolls it, and whenever `layout` (what is drawn around the
 * grid: full screen, Playback, the cards) changes. Null while not `enabled` and where there is
 * nothing to measure: the grid then lays itself out as it would anyway.
 */
export function useFitRoom(
  list: RefObject<HTMLElement | null>,
  enabled: boolean,
  layout: string,
): FitRoom | null {
  const [room, setRoom] = useState<FitRoom | null>(null);
  useLayoutEffect(() => {
    const target = list.current;
    if (!enabled || !target) return undefined;
    const measure = () => {
      const box = measureFitBox(target);
      setRoom((last) =>
        box === null
          ? null
          : last?.width === box.width &&
              last.height === box.height &&
              last.scrollbar === box.scrollbar
            ? last
            : box,
      );
    };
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
  return enabled ? room : null;
}
