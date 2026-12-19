import type { Page } from '@playwright/test';

/** A flaw of text and its room: `check` says which rule, `where` names the element, `detail` the numbers. */
export interface TextFlaw {
  check: 'cut without its words' | 'cut in height' | 'touches the edge' | 'page too wide';
  where: string;
  detail: string;
}

/**
 * Looks for words that do not fit their room, on the screen that shows:
 *  - cut without its words: an ellipsis (or a line clamp) with no `title` that holds the whole text;
 *  - cut in height: lines hidden under the end of their box with no ellipsis;
 *  - touches the edge: words nearer than 4 px to the side of the drawn container they are in, or past it;
 *  - page too wide: the page itself scrolls sideways.
 * What scrolls by itself (a wide table, a tab bar) and a design-system counter-example are left out.
 */
export async function findTextFlaws(page: Page): Promise<TextFlaw[]> {
  return page.evaluate((): TextFlaw[] => {
    const flaws: TextFlaw[] = [];
    const say = (element: Element) => {
      const text = element.textContent.trim().replace(/\s+/g, ' ').slice(0, 40);
      const cls = (element.getAttribute('class') ?? '').split(' ')[0] ?? '';
      return `${element.tagName.toLowerCase()}${cls ? `.${cls}` : ''}${text ? ` "${text}"` : ''}`;
    };
    const squeezed = (text: string) => text.replace(/\s+/g, ' ').trim();
    const modal = document.querySelector('[aria-modal="true"]');
    const showing = (element: Element) => {
      if (element.closest('.sr-only, [hidden], svg, script, style, [data-verdict="dont"]'))
        return false;
      if (modal && !modal.contains(element) && !element.contains(modal)) return false;
      for (let at: Element | null = element; at; at = at.parentElement) {
        const style = getComputedStyle(at);
        if (style.display === 'none' || style.visibility === 'hidden') return false;
        if (Number(style.opacity) === 0 || style.clipPath.startsWith('inset(50%')) return false;
      }
      return true;
    };
    const wide = document.documentElement.scrollWidth - window.innerWidth;
    if (wide > 1) {
      const held = (element: Element) => {
        for (let at = element.parentElement; at; at = at.parentElement)
          if (/auto|scroll|hidden/.test(getComputedStyle(at).overflowX)) return true;
        return false;
      };
      const past = [...document.body.querySelectorAll('*')].find(
        (element) =>
          showing(element) &&
          !held(element) &&
          element.getBoundingClientRect().right > window.innerWidth + 1,
      );
      flaws.push({
        check: 'page too wide',
        where: past ? say(past) : 'the page',
        detail: `${String(wide)} px`,
      });
    }
    for (const element of document.body.querySelectorAll<HTMLElement>('*')) {
      const own = [...element.childNodes].some(
        (node) => node.nodeType === Node.TEXT_NODE && (node.textContent ?? '').trim() !== '',
      );
      if (!own || !showing(element)) continue;
      const style = getComputedStyle(element);
      const clamped = style.webkitLineClamp !== 'none' && style.webkitLineClamp !== '';
      const cutWide =
        style.textOverflow === 'ellipsis' &&
        style.overflowX !== 'visible' &&
        element.scrollWidth > element.clientWidth + 1;
      const cutHigh =
        style.overflowY !== 'visible' &&
        style.overflowY !== 'auto' &&
        style.overflowY !== 'scroll' &&
        element.scrollHeight > element.clientHeight + 3;
      if (cutWide || (clamped && cutHigh)) {
        const words = squeezed(element.textContent);
        const told = element.closest('[title]')?.getAttribute('title') ?? '';
        if (!squeezed(told).includes(words))
          flaws.push({
            check: 'cut without its words',
            where: say(element),
            detail: `title "${told.slice(0, 40)}", ${String(element.scrollWidth)} in ${String(element.clientWidth)} px`,
          });
      } else if (cutHigh && !clamped && element.clientHeight > 0) {
        flaws.push({
          check: 'cut in height',
          where: say(element),
          detail: `${String(element.scrollHeight)} in ${String(element.clientHeight)} px`,
        });
      }
      // The nearest box drawn as a container: an edge all round, or a fill of its own, with round corners.
      let box: Element | null = null;
      for (let at: Element | null = element; at && at !== document.body; at = at.parentElement) {
        const s = getComputedStyle(at);
        // What scrolls (a wide table, a tab bar) goes past the edge on purpose.
        if (at !== element && (s.overflowX === 'auto' || s.overflowX === 'scroll')) break;
        const edged =
          [s.borderTopWidth, s.borderRightWidth, s.borderBottomWidth, s.borderLeftWidth].every(
            (w) => parseFloat(w) > 0,
          ) && s.borderTopColor !== 'rgba(0, 0, 0, 0)';
        const filled = s.backgroundColor !== 'rgba(0, 0, 0, 0)';
        if ((edged || filled) && parseFloat(s.borderTopLeftRadius) >= 4) {
          box = at;
          break;
        }
      }
      if (!box) continue;
      const edge = box.getBoundingClientRect();
      if (edge.height < 18 || edge.width < 24) continue;
      const range = document.createRange();
      for (const node of element.childNodes) {
        if (node.nodeType !== Node.TEXT_NODE || !(node.textContent ?? '').trim()) continue;
        range.selectNodeContents(node);
        let near = Infinity;
        for (const rect of range.getClientRects()) {
          if (rect.width < 1) continue;
          // Words that a box between cuts are drawn only inside it.
          let { left, right } = rect;
          for (let at: Element | null = element; at && at !== box; at = at.parentElement) {
            if (getComputedStyle(at).overflowX === 'visible') continue;
            const cut = at.getBoundingClientRect();
            left = Math.max(left, cut.left);
            right = Math.min(right, cut.right);
          }
          near = Math.min(near, left - edge.left, edge.right - right);
        }
        if (near < 4) {
          flaws.push({
            check: 'touches the edge',
            where: `${say(element)} in ${say(box)}`,
            detail: `${String(Math.round(near * 10) / 10)} px`,
          });
          break;
        }
      }
    }
    const seen = new Set<string>();
    return flaws.filter((f) => {
      const k = f.check + f.where;
      if (seen.has(k)) return false;
      seen.add(k);
      return true;
    });
  });
}
