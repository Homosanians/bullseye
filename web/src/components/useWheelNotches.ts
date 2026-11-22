import { useCallback, useEffect, useRef, type RefObject } from 'react';
import { FINE_POINTER_QUERY } from '../breakpoints';
import { useMediaQuery } from './useMediaQuery';

/** The pixels of one wheel notch (`deltaMode` 0): a trackpad's small deltas add up to this. */
export const NOTCH_PX = 100;
/** The lines of one notch (`deltaMode` 1): a mouse in Firefox reports 3 lines a notch. */
export const NOTCH_LINES = 3;
/** After the wheel rests this long, what was turned short of a notch is forgotten. */
export const NOTCH_REST_MS = 300;

/** A value the wheel changed is said aloud once the wheel has rested this long, not at each notch. */
export const WHEEL_SAY_MS = 400;

/**
 * Says the last of several quick changes once, after `WHEEL_SAY_MS`, through `say` (a view's polite
 * region): a screen reader hears where the wheel stopped, not every value on the way.
 */
export function useSettledSay(say: ((text: string) => void) | undefined): (text: string) => void {
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const latest = useRef(say);
  useEffect(() => {
    latest.current = say;
  });
  useEffect(
    () => () => {
      if (timer.current !== null) clearTimeout(timer.current);
    },
    [],
  );
  return useCallback((text: string) => {
    if (timer.current !== null) clearTimeout(timer.current);
    timer.current = setTimeout(() => {
      timer.current = null;
      latest.current?.(text);
    }, WHEEL_SAY_MS);
  }, []);
}

/** One wheel event in notches, a fraction while a trackpad has not turned a whole one. */
function notchesOf(event: WheelEvent): number {
  if (event.deltaMode === WheelEvent.DOM_DELTA_LINE) return event.deltaY / NOTCH_LINES;
  if (event.deltaMode === WheelEvent.DOM_DELTA_PAGE) return event.deltaY;
  return event.deltaY / NOTCH_PX;
}

/**
 * The mouse wheel over a player control changes that control: `onNotch`
 * gets +1 for each notch up and -1 for each notch down, while the pointer is over `target`.
 * The page does not scroll under it (a listener that is not passive, so the default can be
 * prevented), and nothing around it (the grid's paging, the picture's zoom) takes the wheel too.
 * A trackpad's small deltas add up to a whole notch first. With a precise pointer only; a touch
 * screen is unchanged. Ctrl+wheel is left to the browser. Without `onNotch` it does nothing.
 */
export function useWheelNotches(
  target: RefObject<HTMLElement | null>,
  onNotch: ((direction: 1 | -1) => void) | undefined,
): void {
  const fine = useMediaQuery(FINE_POINTER_QUERY);
  const latest = useRef(onNotch);
  useEffect(() => {
    latest.current = onNotch;
  });
  const on = fine && onNotch !== undefined;

  useEffect(() => {
    const node = target.current;
    if (!on || node === null) return;
    let turned = 0;
    let lastAt = -Infinity;
    const onWheel = (event: WheelEvent) => {
      if (event.ctrlKey || event.deltaY === 0) return;
      event.preventDefault();
      event.stopPropagation();
      const now = event.timeStamp;
      const notches = notchesOf(event);
      // A rest, or a turn the other way, starts the count again.
      if (now - lastAt > NOTCH_REST_MS || Math.sign(notches) !== Math.sign(turned)) turned = 0;
      lastAt = now;
      turned += notches;
      // Up (a negative delta) is +1. One event is one value at most: a wheel that the system
      // scrolls several lines a notch (166 px at 5 lines) still moves one place, never two.
      if (Math.abs(turned) >= 1 - 1e-9) {
        const direction = turned < 0 ? 1 : -1;
        turned = 0;
        latest.current?.(direction);
      }
    };
    node.addEventListener('wheel', onWheel, { passive: false });
    return () => {
      node.removeEventListener('wheel', onWheel);
    };
  }, [on, target]);
}
