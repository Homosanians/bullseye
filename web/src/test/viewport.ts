import { vi } from 'vitest';

/** Whether one media query (without commas) holds at `width`: its min- and max-widths, nothing else. */
function holds(query: string, width: number): boolean {
  const min = /min-width:\s*(\d+)px/.exec(query);
  const max = /max-width:\s*(\d+)px/.exec(query);
  if (min === null && max === null) return false;
  return (min === null || width >= Number(min[1])) && (max === null || width <= Number(max[1]));
}

/**
 * Makes `matchMedia` answer as a window `width` px wide: a query's min- and max-widths are
 * weighed (a comma list holds when one of its parts does); orientation, pointer and the rest
 * never hold. Undo with `vi.unstubAllGlobals()`.
 */
export function stubViewportWidth(width: number): void {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.split(',').some((part) => holds(part, width)),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

/**
 * Makes every inline choice measured with `useFits` too wide for its room: the probe
 * (`data-fit-probe`) is wider than the room it is measured against (`data-fit-room`), so a wide
 * window's row opens its choice as a narrow one does. Undone by `vi.restoreAllMocks()`.
 */
export function stubNoRoomInline(): void {
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.hasAttribute('data-fit-probe') ? 900 : 0;
  });
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.hasAttribute('data-fit-room') ? 600 : 0;
  });
}
