import { useEffect, type RefObject } from 'react';

/** Wheel events closer together than this are one gesture (a notch's burst, a swipe's glide): one screen. */
const GESTURE_GAP_MS = 160;
/** The longest one screen's animated move takes; a new gesture waits for it. */
const STEP_MS = 450;

/** Where a step of one screen from `top` lands: the next or the previous screen's top, kept in the grid. */
export function screenStep(top: number, pitch: number, screens: number, by: 1 | -1): number {
  const at = Math.round(top / pitch);
  return Math.max(0, Math.min(screens - 1, at + by)) * pitch;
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
 * The Live grid moves a screen at a time (third pass: "it moves in steps but
 * animated … it snaps exactly to the even 2x2 screens"): one wheel notch or one swipe of a
 * touchpad over the grid, and PageDown or PageUp with the focus on the page or in the grid, move it exactly one screen
 * (`pitch` px, of `screens`), animated. The browser's own snap (`scroll-snap-stop: always`) takes
 * a finger on a touch screen; the wheel is the grid's, since a browser may snap a short wheel
 * scroll back to where it was. Off while `pitch` is 0 or there is one screen.
 */
export function useScreenSteps(
  list: RefObject<HTMLElement | null>,
  pitch: number,
  screens: number,
): void {
  useEffect(() => {
    const grid = list.current;
    if (grid === null || pitch <= 0 || screens <= 1) return undefined;
    let lastWheel = -Infinity;
    let busyUntil = -Infinity;
    let target: number | null = null;
    const step = (by: 1 | -1) => {
      const now = performance.now();
      // Pressed again while moving: on from where it is going.
      const from = now < busyUntil && target !== null ? target : grid.scrollTop;
      target = screenStep(from, pitch, screens, by);
      busyUntil = now + STEP_MS;
      const still =
        typeof window.matchMedia === 'function' &&
        window.matchMedia('(prefers-reduced-motion: reduce)').matches;
      grid.scrollTo({ top: target, behavior: still ? 'auto' : 'smooth' });
    };
    const onWheel = (event: WheelEvent) => {
      if (event.ctrlKey || event.deltaY === 0) return;
      if (Math.abs(event.deltaY) <= Math.abs(event.deltaX)) return;
      event.preventDefault();
      const now = performance.now();
      const sameGesture = now - lastWheel < GESTURE_GAP_MS;
      lastWheel = now;
      if (sameGesture || now < busyUntil) return;
      step(event.deltaY > 0 ? 1 : -1);
    };
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'PageDown' && event.key !== 'PageUp') return;
      if (event.defaultPrevented || event.ctrlKey || event.metaKey || event.altKey) return;
      if (keyIsElsewhere(event, grid)) return;
      event.preventDefault();
      step(event.key === 'PageDown' ? 1 : -1);
    };
    grid.addEventListener('wheel', onWheel, { passive: false });
    document.addEventListener('keydown', onKey);
    return () => {
      grid.removeEventListener('wheel', onWheel);
      document.removeEventListener('keydown', onKey);
    };
  }, [list, pitch, screens]);
}
