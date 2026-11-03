import { useEffect, type RefObject } from 'react';

/** The wheel distance of one step: a mouse wheel's notch, or this much of a touchpad's swipe. */
const NOTCH_PX = 100;
/** The longest one step's animated move takes; a new gesture waits for it. */
const STEP_MS = 300;
/** A free scroll (a finger, the scroll bar) that has been still this long settles on the nearest stop. */
const SETTLE_MS = 140;

/** The nearest stop to `top`: a multiple of `stop`, kept between 0 and `max`. */
export function nearestStop(top: number, stop: number, max: number): number {
  if (stop <= 0) return Math.max(0, Math.min(max, top));
  const near = Math.max(0, Math.min(max, Math.round(top / stop) * stop));
  // The very end is a stop too, so the last row can always be reached.
  return Math.abs(max - top) < Math.abs(near - top) ? max : near;
}

/** Where a step of `size` px from `top` lands: the next or the previous stop of `size`, kept in 0..`max`. */
export function stepFrom(top: number, size: number, max: number, by: 1 | -1): number {
  const at = Math.round(top / size);
  return Math.max(0, Math.min(max, (at + by) * size));
}

/**
 * True unless the key is for the grid: the focus on the page itself or in the grid, not in a
 * field, and no dialog open. Another scroller with the focus (a time scale) keeps its own keys.
 */
function keyIsElsewhere(event: KeyboardEvent, grid: HTMLElement): boolean {
  const target = event.target;
  const page = target === document.body || target === document.documentElement;
  if (!page && !(target instanceof Node && grid.contains(target))) return true;
  if (
    target instanceof HTMLElement &&
    target.closest('input, textarea, select, [contenteditable]:not([contenteditable="false"])')
  ) {
    return true;
  }
  return document.querySelector('[aria-modal="true"]') !== null;
}

/**
 * How the Live grid scrolls: its stops are every half row (`rowPitch` / 2,
 * a row being a tile and its gap). Each wheel notch (or `NOTCH_PX` of a touchpad's swipe) moves one
 * half row, animated, a fast spin chaining them; PageDown and PageUp, with the focus on the page or in the grid, move one screen
 * (`screenPitch`); a free scroll (a finger, the scroll bar) settles on the nearest half row once it
 * stops. Off while `rowPitch` is 0.
 */
export function useScreenSteps(
  list: RefObject<HTMLElement | null>,
  rowPitch: number,
  screenPitch: number,
): void {
  useEffect(() => {
    const grid = list.current;
    if (grid === null || rowPitch <= 0) return undefined;
    const half = rowPitch / 2;
    const max = () => Math.max(0, grid.scrollHeight - grid.clientHeight);
    let wheel = 0;
    let busyUntil = -Infinity;
    let target: number | null = null;
    let settle: ReturnType<typeof setTimeout> | null = null;
    const still = () =>
      typeof window.matchMedia === 'function' &&
      window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    const go = (top: number) => {
      target = top;
      busyUntil = performance.now() + STEP_MS;
      grid.scrollTo({ top, behavior: still() ? 'auto' : 'smooth' });
    };
    const step = (size: number, by: 1 | -1) => {
      // Pressed again while moving: on from where it is going.
      const from = performance.now() < busyUntil && target !== null ? target : grid.scrollTop;
      go(stepFrom(from, size, max(), by));
    };
    const onWheel = (event: WheelEvent) => {
      if (event.ctrlKey || event.deltaY === 0) return;
      if (Math.abs(event.deltaY) <= Math.abs(event.deltaX)) return;
      event.preventDefault();
      // Lines or pages of a wheel in another mode are a notch each.
      const by = event.deltaMode === 0 ? event.deltaY : Math.sign(event.deltaY) * NOTCH_PX;
      // A turn the other way starts afresh.
      wheel = Math.sign(wheel) === Math.sign(by) ? wheel + by : by;
      while (Math.abs(wheel) >= NOTCH_PX) {
        const dir = wheel > 0 ? 1 : -1;
        wheel -= dir * NOTCH_PX;
        step(half, dir);
      }
    };
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'PageDown' && event.key !== 'PageUp') return;
      if (event.defaultPrevented || event.ctrlKey || event.metaKey || event.altKey) return;
      if (keyIsElsewhere(event, grid) || screenPitch <= 0) return;
      event.preventDefault();
      step(screenPitch, event.key === 'PageDown' ? 1 : -1);
    };
    const onScroll = () => {
      if (settle !== null) clearTimeout(settle);
      settle = setTimeout(() => {
        settle = null;
        if (performance.now() < busyUntil) return;
        const stop = nearestStop(grid.scrollTop, half, max());
        if (Math.abs(stop - grid.scrollTop) >= 1) go(stop);
      }, SETTLE_MS);
    };
    grid.addEventListener('wheel', onWheel, { passive: false });
    grid.addEventListener('scroll', onScroll, { passive: true });
    document.addEventListener('keydown', onKey);
    return () => {
      if (settle !== null) clearTimeout(settle);
      grid.removeEventListener('wheel', onWheel);
      grid.removeEventListener('scroll', onScroll);
      document.removeEventListener('keydown', onKey);
    };
  }, [list, rowPitch, screenPitch]);
}
