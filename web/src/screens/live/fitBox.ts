/*
 * The room "Fit whole tiles" has for the grid: from the grid's top to the
 * bottom of what scrolls it, less what lies under the grid in the same column (the grid's Playback
 * bar, the paddings of the boxes around it). The page bar is left out: the fit keeps its room
 * itself, only while there are pages. None of this depends on the grid's own height, so setting
 * that height to the room found never changes the room: no loop.
 */

/** What scrolls `element`: its nearest ancestor that scrolls up and down, else the document. */
function scrollerOf(element: HTMLElement): HTMLElement | null {
  for (let at = element.parentElement; at !== null; at = at.parentElement) {
    const { overflowY } = getComputedStyle(at);
    if (overflowY === 'auto' || overflowY === 'scroll') return at;
  }
  return null;
}

const px = (value: string) => {
  const number = parseFloat(value);
  return Number.isFinite(number) ? number : 0;
};

/** Whether the children of a box with this style lie one under the other. */
function stacks(style: CSSStyleDeclaration): boolean {
  if (style.display.includes('flex')) return style.flexDirection.startsWith('column');
  return style.display === 'block' || style.display === 'flow-root' || style.display === '';
}

/** The height of what follows `node` under it in its column, the page bar left out. */
function below(node: Element): number {
  let height = 0;
  for (let next = node.nextElementSibling; next !== null; next = next.nextElementSibling) {
    if (next.hasAttribute('data-page-bar')) continue;
    const style = getComputedStyle(next);
    if (style.display === 'none' || style.position === 'absolute' || style.position === 'fixed') {
      continue;
    }
    height += next.getBoundingClientRect().height;
  }
  return height;
}

/** The grid's width and the height it may take without anything scrolling; null before layout. */
export function measureFitBox(list: HTMLElement): { width: number; height: number } | null {
  const scroller = scrollerOf(list);
  // The grid's own top margin (the fit's centring in full screen) is room, not what lies above.
  const top = list.getBoundingClientRect().top - px(getComputedStyle(list).marginTop);
  // Where the grid starts in the scrolled content, and how high the visible part of it is.
  const start =
    scroller === null
      ? top + window.scrollY
      : top - scroller.getBoundingClientRect().top - scroller.clientTop + scroller.scrollTop;
  const visible = scroller === null ? window.innerHeight : scroller.clientHeight;
  let tail = px(getComputedStyle(list).marginBottom);
  for (let node: HTMLElement = list; node !== scroller && node.parentElement !== null;) {
    const parent: HTMLElement = node.parentElement;
    const style = getComputedStyle(parent);
    if (stacks(style)) tail += below(node);
    if (parent !== document.body && parent !== document.documentElement) {
      tail += px(style.paddingBottom) + (parent === scroller ? 0 : px(style.borderBottomWidth));
    }
    node = parent;
  }
  const width = list.clientWidth;
  const height = Math.floor(visible - start - tail);
  if (width <= 0 || visible <= 0) return null;
  return { width, height: Math.max(0, height) };
}

/** The page bar's room under the grid, its gap included, where it is drawn; else `fallback`. */
export function measurePageBar(list: HTMLElement, fallback: number): number {
  const bar = list.parentElement?.querySelector<HTMLElement>(':scope > [data-page-bar]');
  if (!bar) return fallback;
  return bar.getBoundingClientRect().height + px(getComputedStyle(bar).marginTop);
}
