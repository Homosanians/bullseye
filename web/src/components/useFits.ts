import { useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react';

/**
 * Whether a choice drawn in its row fits there: `probe` is a hidden copy of the row at its widest (the choice, what an
 * option adds, such as Up to's amount, and the row's own words and number), mark it
 * `data-fit-probe`; `room` is what it must fit in, mark it `data-fit-room`. Measured on the widest
 * state, not the current one, so picking an option never makes the row flip to a popover under the
 * pointer. Measured after every render (the probe's words may have changed), when the room changes
 * width and once the web font has loaded. Off (`enabled` false) it is false. A room not laid out
 * (0 wide, as in a test's DOM) counts as fitting.
 */
export function useFits(
  room: RefObject<HTMLElement | null>,
  probe: RefObject<HTMLElement | null>,
  enabled: boolean,
): boolean {
  const [fits, setFits] = useState(true);
  const measure = useRef<() => void>(() => undefined);
  useLayoutEffect(() => {
    measure.current = () => {
      const box = room.current;
      if (!enabled || !box) return;
      // An unchanged answer sets the same state, which React drops.
      setFits((probe.current?.scrollWidth ?? 0) <= box.clientWidth);
    };
  });
  useLayoutEffect(() => {
    measure.current();
  });
  useLayoutEffect(() => {
    const box = room.current;
    if (!enabled || !box || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(() => {
      measure.current();
    });
    observer.observe(box);
    return () => {
      observer.disconnect();
    };
  }, [room, enabled]);
  // Measured in the fallback font: once the web font has loaded, measured afresh.
  useEffect(() => {
    if (!enabled || typeof document === 'undefined' || !('fonts' in document)) return;
    if (document.fonts.status === 'loaded') return;
    let live = true;
    void document.fonts.ready.then(() => {
      if (live) measure.current();
    });
    return () => {
      live = false;
    };
  }, [enabled]);
  return enabled && fits;
}
