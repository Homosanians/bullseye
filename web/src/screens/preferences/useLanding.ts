import { useLayoutEffect, useRef, type RefObject } from 'react';

/** What the reader does to move the page themselves: from then on it stays where they put it. */
const TAKES_OVER = ['wheel', 'touchstart', 'pointerdown', 'keydown'] as const;

/**
 * Opens the page at one of its headings while `asked`: the heading at the top of the scrolling box
 * and focused. The cards above it are read after the page is drawn and push it down, so it is put
 * back there as they grow, until the reader moves the page. Only that box scrolls:
 * `scrollIntoView` would move the shell too.
 */
export function useLanding(asked: boolean): {
  box: RefObject<HTMLDivElement | null>;
  content: RefObject<HTMLDivElement | null>;
  heading: RefObject<HTMLHeadingElement | null>;
} {
  const box = useRef<HTMLDivElement>(null);
  const content = useRef<HTMLDivElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  useLayoutEffect(() => {
    const scrolls = box.current;
    const grows = content.current;
    const target = heading.current;
    if (!asked || scrolls === null || grows === null || target === null) return;
    const place = () => {
      const margin = parseFloat(getComputedStyle(target).scrollMarginTop) || 0;
      scrolls.scrollTop +=
        target.getBoundingClientRect().top - scrolls.getBoundingClientRect().top - margin;
    };
    target.focus({ preventScroll: true });
    place();
    // jsdom lays nothing out, and has none.
    if (typeof ResizeObserver !== 'function') return;
    const sizes = new ResizeObserver(place);
    sizes.observe(grows);
    const stop = () => {
      sizes.disconnect();
      for (const type of TAKES_OVER) scrolls.removeEventListener(type, stop);
    };
    for (const type of TAKES_OVER) scrolls.addEventListener(type, stop, { passive: true });
    return stop;
  }, [asked]);
  return { box, content, heading };
}
