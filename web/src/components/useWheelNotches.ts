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

/** A control takes the wheel only once the page has not scrolled for this long. */
export const SCROLL_QUIET_MS = 300;

/** Not shown: the control or a box around it is fully transparent (a tile's speaker until hovered). */
function hidden(node: Element): boolean {
  for (let at: Element | null = node; at !== null; at = at.parentElement) {
    if (getComputedStyle(at).opacity === '0') return true;
  }
  return false;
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
 * It claims the wheel only after the pointer itself has moved onto the control, with no scroll
 * of the page in the last `SCROLL_QUIET_MS`, and never while the control is not shown: a control
 * that scrolls under a still pointer does not stop the page.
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
    /** The pointer itself moved onto the control: not a control scrolled under a still pointer. */
    let arrived = false;
    /** When the page or a list on it last scrolled, or took a wheel that was not this control's. */
    let scrolledAt = -Infinity;
    const onScroll = () => {
      scrolledAt = performance.now();
    };
    const onPageWheel = (event: WheelEvent) => {
      if (!(event.target instanceof Node) || !node.contains(event.target)) onScroll();
    };
    const onMove = (event: PointerEvent) => {
      if (event.pointerType !== 'touch') arrived = true;
    };
    const onLeave = () => {
      arrived = false;
      turned = 0;
    };
    const onWheel = (event: WheelEvent) => {
      if (event.ctrlKey || event.deltaY === 0) return;
      const now = performance.now();
      // A scroll under way (a tile's corner passing under the pointer) goes on, and a control
      // that is not shown (a tile's speaker until the tile is pointed at) takes nothing.
      if (!arrived || now - scrolledAt < SCROLL_QUIET_MS || hidden(node)) return;
      event.preventDefault();
      event.stopPropagation();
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
    node.addEventListener('pointermove', onMove);
    node.addEventListener('pointerleave', onLeave);
    // Scroll does not bubble: caught on the way down, it is any scroll on the page.
    document.addEventListener('scroll', onScroll, { capture: true, passive: true });
    // A wheel that reaches the document on the way up was nobody's: a control that claims one
    // stops it, so the step buttons side by side never count each other's wheel as a scroll.
    document.addEventListener('wheel', onPageWheel, { passive: true });
    return () => {
      node.removeEventListener('wheel', onWheel);
      node.removeEventListener('pointermove', onMove);
      node.removeEventListener('pointerleave', onLeave);
      document.removeEventListener('scroll', onScroll, { capture: true });
      document.removeEventListener('wheel', onPageWheel);
    };
  }, [on, target]);
}
