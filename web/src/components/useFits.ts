import { useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react';

/**
 * The one skeleton of every measure a row takes of itself (`useFits`, a setting row's
 * `useNeededWidth`, the retention grid's numbers' column): `measure` runs after every render (what
 * is measured may have changed), whenever an observed box changes size, and once the web font has
 * loaded (a measure in the fallback font is wrong), when `fontsReady` runs instead if given. While
 * `enabled` is false nothing is observed and the fonts are not waited for; `measure` still runs
 * after each render and checks `enabled` itself.
 */
export function useRemeasure({
  enabled,
  measure,
  observe,
  fontsReady,
}: {
  enabled: boolean;
  measure: () => void;
  /** The boxes whose size changes call for a new measure. */
  observe: () => readonly (Element | null)[];
  fontsReady?: () => void;
}): void {
  const latest = useRef({ measure, observe, fontsReady });
  useLayoutEffect(() => {
    latest.current = { measure, observe, fontsReady };
  });
  useLayoutEffect(() => {
    latest.current.measure();
  });
  useLayoutEffect(() => {
    if (!enabled || typeof ResizeObserver === 'undefined') return;
    const boxes = latest.current.observe().filter((box): box is Element => box !== null);
    if (boxes.length === 0) return;
    const observer = new ResizeObserver(() => {
      latest.current.measure();
    });
    for (const box of boxes) observer.observe(box);
    return () => {
      observer.disconnect();
    };
  }, [enabled]);
  useEffect(() => {
    if (!enabled || typeof document === 'undefined' || !('fonts' in document)) return;
    if (document.fonts.status === 'loaded') return;
    let live = true;
    void document.fonts.ready.then(() => {
      if (!live) return;
      const { measure: again, fontsReady: ready } = latest.current;
      (ready ?? again)();
    });
    return () => {
      live = false;
    };
  }, [enabled]);
}

/**
 * Whether a choice drawn in its row fits there: `probe` is a hidden copy of the
 * row at its widest (the choice, what an
 * option adds, such as Up to's amount, and the row's own words and number), mark it
 * `data-fit-probe`; `room` is what it must fit in, mark it `data-fit-room`. Measured on the widest
 * state, not the current one, so picking an option never makes the row flip to a popover under the
 * pointer, and so needing no memory of a past width (a setting row's `useNeededWidth` measures its
 * control where it lies, and so remembers what it needed). Off (`enabled` false) it is false. A
 * room not laid out (0 wide, as in a test's DOM) counts as fitting.
 */
export function useFits(
  room: RefObject<HTMLElement | null>,
  probe: RefObject<HTMLElement | null>,
  enabled: boolean,
): boolean {
  const [fits, setFits] = useState(true);
  useRemeasure({
    enabled,
    measure: () => {
      const box = room.current;
      if (!enabled || !box) return;
      // An unchanged answer sets the same state, which React drops.
      setFits((probe.current?.scrollWidth ?? 0) <= box.clientWidth);
    },
    observe: () => [room.current, probe.current],
  });
  return enabled && fits;
}
