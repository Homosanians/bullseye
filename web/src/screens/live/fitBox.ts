/*
 * The room the Live grid fills with whole rows: from the grid's top to the
 * bottom of what scrolls it, less what lies under the grid in the same column (the grid's Playback
 * bar, the paddings of the boxes around it). None of this depends on the grid's own height, so
 * setting that height to the room found never changes the room: no loop.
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

/** The height of what follows `node` under it in its column. */
function below(node: Element): number {
  let height = 0;
  for (let next = node.nextElementSibling; next !== null; next = next.nextElementSibling) {
    const style = getComputedStyle(next);
    if (style.display === 'none' || style.position === 'absolute' || style.position === 'fixed') {
      continue;
    }
    height += next.getBoundingClientRect().height;
  }
  return height;
}

/**
 * The width the grid's scroll bar takes where its rows scroll: a hidden box of the grid's own
 * classes and attributes as it scrolls (its overflow and its stable gutter), measured beside it.
 * The page's scroll bars are styled, so a bare box would not do. 0 where they overlay the content.
 */
function scrollbarOf(list: HTMLElement): number {
  const parent = list.parentElement;
  if (parent === null) return 0;
  const probe = document.createElement('div');
  probe.className = list.className;
  probe.setAttribute('data-whole-rows', '');
  probe.setAttribute('data-scrolls', '');
  probe.setAttribute('aria-hidden', 'true');
  Object.assign(probe.style, {
    position: 'absolute',
    visibility: 'hidden',
    top: '0',
    left: '0',
    width: '100px',
    height: '50px',
  });
  parent.appendChild(probe);
  const width = probe.offsetWidth - probe.clientWidth;
  probe.remove();
  return Math.max(0, width);
}

/**
 * The grid's width and the height it may take without anything scrolling, and the width its scroll
 * bar takes where its rows scroll; null before layout.
 */
export function measureFitBox(
  list: HTMLElement,
): { width: number; height: number; scrollbar: number } | null {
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
  // The whole width, a scroll bar of the grid's own included: its rows never change the layout.
  const width = list.getBoundingClientRect().width;
  const height = Math.floor(visible - start - tail);
  if (width <= 0 || visible <= 0) return null;
  return { width, height: Math.max(0, height), scrollbar: scrollbarOf(list) };
}
