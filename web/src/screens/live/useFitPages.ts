import { useEffect, useEffectEvent, useLayoutEffect, useState, type RefObject } from 'react';
import { measureFitBox, measurePageBar } from './fitBox';

/** The room the grid has, and its page bar's, kept up to date while `enabled`; null before. */
export interface FitRoom {
  width: number;
  height: number;
  bar: number;
}

const tokenPx = (element: HTMLElement, name: string) => {
  const value = parseFloat(getComputedStyle(element).getPropertyValue(name));
  return Number.isFinite(value) ? value : 0;
};

/**
 * Measures the grid's room for "Fit whole tiles" (`measureFitBox`) as it mounts, on every resize
 * of the grid's column or of what scrolls it, and whenever `layout` (what is drawn around the
 * grid: full screen, Playback, the cards) changes. Undefined until the first measure (in the
 * layout effect, before the first paint): the grid then draws no tile yet, so that no camera of a
 * later page mounts and asks for its stream. Null where there is nothing to measure.
 */
export function useFitRoom(
  list: RefObject<HTMLElement | null>,
  enabled: boolean,
  layout: string,
): FitRoom | null | undefined {
  const [room, setRoom] = useState<FitRoom | null | undefined>(undefined);
  useLayoutEffect(() => {
    const target = list.current;
    if (!enabled || !target) return undefined;
    const measure = () => {
      const box = measureFitBox(target);
      // Before the bar is drawn: a control's height and the gap above it.
      const bar = measurePageBar(
        target,
        tokenPx(target, '--size-control') + tokenPx(target, '--space-2'),
      );
      setRoom((last) => {
        if (box === null) return null;
        const next = { ...box, bar };
        return last &&
          last.width === next.width &&
          last.height === next.height &&
          last.bar === next.bar
          ? last
          : next;
      });
    };
    measure();
    window.addEventListener('resize', measure);
    if (typeof ResizeObserver === 'undefined') {
      return () => {
        window.removeEventListener('resize', measure);
      };
    }
    const observer = new ResizeObserver(measure);
    // The grid's column (its width, and anything above or under the grid) and the page.
    for (let at = target.parentElement; at !== null; at = at.parentElement) observer.observe(at);
    return () => {
      window.removeEventListener('resize', measure);
      observer.disconnect();
    };
  }, [list, enabled, layout]);
  return enabled ? room : null;
}

/** Rows of `rows` tiles `tileWidth` px wide (16:9) with `gap` between them, in whole px. */
export function rowsHeight(rows: number, tileWidth: number, gap: number): number {
  return Math.ceil(rows * ((tileWidth * 9) / 16) + (rows - 1) * gap);
}

/** A wheel this long after the last one is the same turn of it: one page per turn. */
const WHEEL_TURN_GAP_MS = 250;
/** A swipe moves the finger at least this far across, and more across than up or down. */
const SWIPE_MIN_PX = 48;
/** The click a browser sends as the finger of a swipe lifts comes within this long. */
const SWIPE_CLICK_MS = 500;

/**
 * The ways to turn the grid's pages besides the arrows: Page Up and Page Down
 * (not while typing or in a dialog, nor where a control took them, the time scroller's), the wheel
 * over the grid (one page a turn, however long a trackpad's flick goes on; Ctrl+wheel stays the
 * tile's zoom) and a swipe across the grid on a touch screen (not on a zoomed picture, which pans).
 */
export function usePageTurns(
  list: RefObject<HTMLElement | null>,
  enabled: boolean,
  turn: (by: 1 | -1) => void,
): void {
  const onTurn = useEffectEvent(turn);
  useEffect(() => {
    const target = list.current;
    if (!enabled || !target) return undefined;

    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'PageDown' && event.key !== 'PageUp') return;
      if (event.defaultPrevented || event.ctrlKey || event.metaKey || event.altKey) return;
      const from = event.target as HTMLElement | null;
      if (
        from?.closest('input, textarea, select, [contenteditable]:not([contenteditable="false"])')
      ) {
        return;
      }
      if (document.querySelector('[aria-modal="true"]')) return;
      event.preventDefault();
      onTurn(event.key === 'PageDown' ? 1 : -1);
    };

    let lastWheel = -Infinity;
    const onWheel = (event: WheelEvent) => {
      if (event.defaultPrevented || event.ctrlKey) return;
      const along = Math.abs(event.deltaY) >= Math.abs(event.deltaX) ? event.deltaY : event.deltaX;
      if (along === 0) return;
      event.preventDefault();
      const now = event.timeStamp;
      const fresh = now - lastWheel > WHEEL_TURN_GAP_MS;
      lastWheel = now;
      if (fresh) onTurn(along > 0 ? 1 : -1);
    };

    let swipe: { id: number; x: number; y: number } | null = null;
    let swipedAt = -Infinity;
    const onDown = (event: PointerEvent) => {
      if (event.pointerType !== 'touch' || !event.isPrimary) {
        swipe = null;
        return;
      }
      const from = event.target as Element | null;
      swipe = from?.closest('[data-zoomed]')
        ? null
        : { id: event.pointerId, x: event.clientX, y: event.clientY };
    };
    const onUp = (event: PointerEvent) => {
      const start = swipe;
      swipe = null;
      if (start?.id !== event.pointerId) return;
      const across = event.clientX - start.x;
      const down = event.clientY - start.y;
      if (Math.abs(across) < SWIPE_MIN_PX || Math.abs(across) <= Math.abs(down)) return;
      // The finger lifted after a swipe: the tile under it is not opened.
      swipedAt = event.timeStamp;
      onTurn(across < 0 ? 1 : -1);
    };
    const onCancel = () => {
      swipe = null;
    };
    const onClick = (event: MouseEvent) => {
      if (event.timeStamp - swipedAt > SWIPE_CLICK_MS) return;
      swipedAt = -Infinity;
      event.preventDefault();
      event.stopPropagation();
    };

    document.addEventListener('keydown', onKey);
    target.addEventListener('wheel', onWheel, { passive: false });
    target.addEventListener('pointerdown', onDown);
    target.addEventListener('pointerup', onUp);
    target.addEventListener('pointercancel', onCancel);
    target.addEventListener('click', onClick, true);
    return () => {
      document.removeEventListener('keydown', onKey);
      target.removeEventListener('wheel', onWheel);
      target.removeEventListener('pointerdown', onDown);
      target.removeEventListener('pointerup', onUp);
      target.removeEventListener('pointercancel', onCancel);
      target.removeEventListener('click', onClick, true);
    };
  }, [list, enabled]);
}
