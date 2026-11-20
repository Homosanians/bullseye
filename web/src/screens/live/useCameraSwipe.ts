import { useEffect, useRef, useState, type RefObject } from 'react';

/** A swipe goes to the next camera once the finger has travelled this share of the picture's width. */
export const SWIPE_SHARE = 0.25;
/** Steeper than this from horizontal (degrees), a drag is the page scrolling, never a swipe. */
export const SWIPE_ANGLE = 30;
/** Past the first or the last camera the picture follows the finger this much (a rubber-band). */
export const SWIPE_RUBBER = 0.3;
/** A drag shorter than this (pixels) is not yet read as one way or the other. */
const SWIPE_SLOP = 8;
/** `--motion-switch-fade` when the page cannot say it. */
const SETTLE_MS = 150;

/**
 * Where a drag of the picture ends: 1 for the next camera (a drag to the left),
 * -1 for the previous one, 0 to stay. Short of a quarter of the width, steeper than 30 degrees (a
 * vertical scroll), or past the first or the last camera (no wrap, as Photos does), it stays.
 */
export function swipeTarget(
  dx: number,
  dy: number,
  width: number,
  index: number,
  count: number,
): -1 | 0 | 1 {
  if (count < 2 || width <= 0 || index < 0) return 0;
  if (Math.abs(dx) < width * SWIPE_SHARE) return 0;
  if ((Math.atan2(Math.abs(dy), Math.abs(dx)) * 180) / Math.PI > SWIPE_ANGLE) return 0;
  const step = dx < 0 ? 1 : -1;
  const next = index + step;
  return next < 0 || next >= count ? 0 : step;
}

/** How far the picture follows a drag: all the way, or a rubber-band past either end. */
export function dragOffset(dx: number, index: number, count: number): number {
  const pastEnd = (dx > 0 && index <= 0) || (dx < 0 && index >= count - 1);
  return pastEnd ? dx * SWIPE_RUBBER : dx;
}

/** A duration token ("150ms", "0.15s") in milliseconds. */
function msOf(value: string): number {
  const text = value.trim();
  const number = Number.parseFloat(text);
  if (!Number.isFinite(number)) return SETTLE_MS;
  return text.endsWith('ms') ? number : text.endsWith('s') ? number * 1000 : number;
}

function reducedMotion(): boolean {
  return (
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-reduced-motion: reduce)').matches
  );
}

/** A control on the picture keeps its own drag (a PTZ mark, a button). */
function onControl(target: EventTarget | null, region: HTMLElement): boolean {
  if (!(target instanceof Element)) return false;
  const control = target.closest('button, a, input, select, textarea, [role="slider"]');
  return control !== null && control !== region && region.contains(control);
}

type Drag = { id: number; x: number; y: number; dx: number; dy: number; axis: 'open' | 'x' };

/**
 * The swipe between cameras on the picture of a phone held upright. The
 * picture follows the finger (`offset`, px) and on release goes out to the side over
 * `--motion-switch-fade` before `onSwitch`, or springs back; under reduced motion it cuts. A zoomed
 * picture (its pan owns the drag), PTZ click to move or a pick, a pinch and a mostly vertical drag
 * never swipe.
 */
export function useCameraSwipe(
  el: RefObject<HTMLElement | null>,
  opts: {
    ids: string[];
    current: string;
    enabled: boolean;
    /** Shows that camera; false when it could not (it is gone from the list). */
    onSwitch: (id: string) => boolean;
  },
): { offset: number; settling: boolean } {
  const { ids, current, enabled, onSwitch } = opts;
  const [offset, setOffset] = useState(0);
  const [settling, setSettling] = useState(false);
  const latest = useRef({ ids, current, onSwitch });
  useEffect(() => {
    latest.current = { ids, current, onSwitch };
  });

  useEffect(() => {
    const region = el.current;
    if (!enabled || !region) return;
    let drag: Drag | null = null;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const pointers = new Set<number>();
    const indexNow = () => latest.current.ids.indexOf(latest.current.current);
    const settleMs = () => msOf(getComputedStyle(region).getPropertyValue('--motion-switch-fade'));

    const drop = () => {
      drag = null;
      setOffset(0);
    };

    /** Back in its place: sliding there, or at once under reduced motion. */
    const springBack = () => {
      if (reducedMotion()) {
        setSettling(false);
        setOffset(0);
        return;
      }
      setSettling(true);
      setOffset(0);
      timer = setTimeout(() => {
        timer = undefined;
        setSettling(false);
      }, settleMs());
    };

    const onDown = (event: PointerEvent) => {
      // The first finger down: nothing left from a touch whose lift was never heard.
      if (event.isPrimary) pointers.clear();
      pointers.add(event.pointerId);
      // A second finger is a pinch: the zoom's, not a swipe.
      if (pointers.size > 1) {
        if (drag !== null) drop();
        return;
      }
      if (event.pointerType === 'mouse' && event.button !== 0) return;
      if (timer !== undefined) return;
      if (
        ['data-zoomed', 'data-click-to-move', 'data-picking'].some((at) => region.hasAttribute(at))
      ) {
        return;
      }
      if (onControl(event.target, region)) return;
      drag = {
        id: event.pointerId,
        x: event.clientX,
        y: event.clientY,
        dx: 0,
        dy: 0,
        axis: 'open',
      };
    };

    const onMove = (event: PointerEvent) => {
      if (drag?.id !== event.pointerId) return;
      drag.dx = event.clientX - drag.x;
      drag.dy = event.clientY - drag.y;
      if (drag.axis === 'open') {
        if (Math.hypot(drag.dx, drag.dy) < SWIPE_SLOP) return;
        const angle = (Math.atan2(Math.abs(drag.dy), Math.abs(drag.dx)) * 180) / Math.PI;
        // Mostly vertical: the page's scroll, and never a camera switch.
        if (angle > SWIPE_ANGLE) {
          drag = null;
          return;
        }
        drag.axis = 'x';
      }
      setOffset(dragOffset(drag.dx, indexNow(), latest.current.ids.length));
    };

    const onUp = (event: PointerEvent) => {
      pointers.delete(event.pointerId);
      if (drag?.id !== event.pointerId) return;
      const { dx, dy, axis } = drag;
      drag = null;
      if (axis === 'open') {
        setOffset(0);
        return;
      }
      // Read at release: the list may have changed while the finger was down.
      const index = indexNow();
      const { ids: order } = latest.current;
      const width = region.clientWidth;
      const step = event.type === 'pointerup' ? swipeTarget(dx, dy, width, index, order.length) : 0;
      const next = step === 0 ? undefined : order[index + step];
      if (next === undefined) {
        springBack();
        return;
      }
      if (reducedMotion()) {
        if (!latest.current.onSwitch(next)) setOffset(0);
        return;
      }
      setSettling(true);
      setOffset(-step * width);
      timer = setTimeout(() => {
        timer = undefined;
        // The camera went from the list while the picture slid out: it comes back.
        if (!latest.current.onSwitch(next)) springBack();
      }, settleMs());
    };

    region.addEventListener('pointerdown', onDown);
    region.addEventListener('pointermove', onMove);
    region.addEventListener('pointerup', onUp);
    region.addEventListener('pointercancel', onUp);
    return () => {
      region.removeEventListener('pointerdown', onDown);
      region.removeEventListener('pointermove', onMove);
      region.removeEventListener('pointerup', onUp);
      region.removeEventListener('pointercancel', onUp);
      if (timer !== undefined) clearTimeout(timer);
      setOffset(0);
      setSettling(false);
    };
  }, [el, enabled]);

  // Another camera is shown: the picture is back in its place.
  const [shownFor, setShownFor] = useState(current);
  if (shownFor !== current) {
    setShownFor(current);
    setOffset(0);
    setSettling(false);
  }

  return { offset, settling };
}
