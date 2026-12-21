import type { Page } from '@playwright/test';
import { MARK_TARGET_PX } from '../src/screens/timeline/markSize';

/**
 * One flaw the sweep found. `check` says which rule, `where` names the elements (tag, class and
 * the start of the text), `detail` the numbers.
 */
export interface Flaw {
  check: 'overlap' | 'collapsed' | 'clipped' | 'outside parent' | 'escape' | 'alignment';
  where: string;
  detail: string;
}

/** `--size-list-row` in tokens.css with a mouse: a CheckboxTree column's width. */
const LIST_ROW_PX = 28;

/**
 * Intended exceptions to the sweep, each with its reason. Prefer `data-overlay` on the element
 * in the source (it covers the element and everything inside it); an entry here is for a thing
 * the source cannot mark. `match` is tested against the flaw's `where`, and `maxPx` bounds the
 * distance in its `detail`: a flaw that goes further is still one.
 */
export const SWEEP_ALLOW: readonly {
  check: Flaw['check'];
  match: RegExp;
  maxPx: number;
  why: string;
}[] = [
  {
    maxPx: LIST_ROW_PX / 2,
    // PR 235 (af2495fb): a CheckboxTree header wider than its column, such as "Alert (i)" on
    // Recording > Events, spills evenly over both sides of it, centred on the boxes. A
    // `data-overlay` would also drop the overlap check on the header text; this entry keeps it.
    check: 'outside parent',
    match: /^span\.\S*headLabel\S* .* in span\.\S*cell\S* /,
    why: 'A tree column header spills over its column on purpose (CheckboxTree.module.css).',
  },
  {
    // An event that began before the scale shows waits at its end, its invisible 44 px target
    // centred on the edge (EventMarks.test, "waits at the end of the scale"). The layer clips the
    // target, never the 18 px pill. PR 253 (0761d775) made it common: the grid's cameras' open
    // alerts fold there.
    // Centred on the edge, it leaves the layer by half its target less the scale's inset: never
    // more than half a target.
    check: 'escape',
    match: /^button\.\S*mark\S* .* in div\.\S*layer\S* /,
    maxPx: MARK_TARGET_PX / 2,
    why: 'A timeline mark at the scale’s end is centred on the edge on purpose (EventMarks.tsx).',
  },
  {
    // The pseudo-locale only: its two brackets on "Live" are wider than any language's word there.
    check: 'outside parent',
    match: /^button\.\S*menuButton\S* in div\.\S*scrollerPhoneKinds\S* "\[/,
    maxPx: 6,
    why: 'The brackets of the pseudo-locale, not a word of any language (pseudo.ts).',
  },
];

/**
 * Looks for layout flaws on the screen that shows, in the page:
 *  - overlap: the text of two elements that are not one inside the other shares a spot;
 *  - clipped: text cut off by its box (scrollWidth over clientWidth) without an ellipsis;
 *  - outside parent: a box in the flow reaches past the padding box of a parent that does not scroll;
 *  - escape: an absolutely positioned box sits partly outside the box it is positioned against;
 *  - alignment: controls in one row of a toolbar do not share a vertical centre (1 px).
 * `[data-overlay]` (and a popover) marks an intended overlay: it is exempt from escape and outside-parent as a box,
 * and its text from overlap against what is outside it (never inside it); sr-only, hidden and
 * aria-hidden things are never looked at.
 */
export async function findFlaws(page: Page): Promise<Flaw[]> {
  const found = await page.evaluate((): Flaw[] => {
    const flaws: Flaw[] = [];
    const describe = (element: Element) => {
      const text = element.textContent.trim().replace(/\s+/g, ' ').slice(0, 24);
      const cls = (element.getAttribute('class') ?? '').split(' ')[0] ?? '';
      const role = element.getAttribute('role');
      return `${element.tagName.toLowerCase()}${cls ? `.${cls}` : ''}${role ? `[${role}]` : ''}${text ? ` "${text}"` : ''}`;
    };
    const round = (n: number) => String(Math.round(n * 10) / 10);

    // Hidden from a screen reader is decoration, and not looked at, unless it says data-sweep: text
    // that shows and that the screen reader has in another form (a tile's short message).
    const skipped = (element: Element) =>
      // A design-system counter-example is wrong on purpose.
      element.closest('.sr-only, [hidden], svg, script, style, [data-verdict="dont"]') !== null ||
      (element.closest('[aria-hidden="true"]') !== null &&
        element.closest('[data-sweep]') === null);
    const overlayOf = (element: Element) => element.closest('[data-overlay], [data-popover]');

    /** The rectangle the element is cut to by the boxes around it that hide their overflow. */
    const visibleRect = (element: Element, rect: DOMRect) => {
      let left = rect.left;
      let top = rect.top;
      let right = rect.right;
      let bottom = rect.bottom;
      for (let at: Element | null = element; at; at = at.parentElement) {
        const style = getComputedStyle(at);
        if (style.display === 'contents') continue;
        // Fixed boxes are not cut by the ancestors' overflow.
        if (style.position === 'fixed') break;
        const box = at.getBoundingClientRect();
        if (style.overflowX !== 'visible') {
          left = Math.max(left, box.left);
          right = Math.min(right, box.right);
        }
        if (style.overflowY !== 'visible') {
          top = Math.max(top, box.top);
          bottom = Math.min(bottom, box.bottom);
        }
      }
      return right - left > 0.5 && bottom - top > 0.5 ? { left, top, right, bottom } : null;
    };

    // An open modal (a dialog, a side panel, a sheet) covers the page: only it is looked at.
    const modal = document.querySelector('[aria-modal="true"]');
    const showing = (element: Element) => {
      if (modal && !modal.contains(element) && !element.contains(modal)) return false;
      for (let at: Element | null = element; at; at = at.parentElement) {
        const style = getComputedStyle(at);
        if (style.display === 'none' || style.visibility === 'hidden') return false;
        if (Number(style.opacity) === 0) return false;
        // The visually-hidden pattern (a skip link until it has focus): cut to nothing.
        if (style.clipPath.startsWith('inset(50%')) return false;
      }
      return true;
    };

    // A parent that hides or scrolls its overflow holds what is past its edge on purpose.
    const holds = (parent: Element, axis: 'x' | 'y'): boolean => {
      const style = getComputedStyle(parent);
      return (axis === 'x' ? style.overflowX : style.overflowY) !== 'visible';
    };

    // --- overlap: the rectangles of the text each element holds itself.
    interface Piece {
      element: Element;
      overlay: Element | null;
      left: number;
      top: number;
      right: number;
      bottom: number;
    }
    const pieces: Piece[] = [];
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const parent = node.parentElement;
      if (!parent || !(node.textContent ?? '').trim()) continue;
      if (skipped(parent) || !showing(parent)) continue;
      if (parent.closest('option, textarea')) continue;
      const range = document.createRange();
      range.selectNodeContents(node);
      const rects = [...range.getClientRects()].filter((r) => r.width > 0.5 && r.height > 0.5);
      for (const rect of rects) {
        const clipped = visibleRect(parent, rect);
        if (clipped) pieces.push({ element: parent, overlay: overlayOf(parent), ...clipped });
      }
    }
    const reported = new Set<string>();
    for (let i = 0; i < pieces.length; i++) {
      for (let j = i + 1; j < pieces.length; j++) {
        const a = pieces[i];
        const b = pieces[j];
        if (!a || !b || a.element === b.element) continue;
        if (a.element.contains(b.element) || b.element.contains(a.element)) continue;
        // An overlay lies over what is under it by design; what is inside one overlay is checked.
        if (a.overlay !== b.overlay) continue;
        const w = Math.min(a.right, b.right) - Math.max(a.left, b.left);
        const h = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
        // Line boxes of tight text touch by a pixel or two; a real overlap is more.
        if (w <= 2 || h <= 2) continue;
        const key = `${describe(a.element)} | ${describe(b.element)}`;
        if (reported.has(key)) continue;
        reported.add(key);
        flaws.push({
          check: 'overlap',
          where: key,
          detail: `${round(w)} x ${round(h)} px shared at ${round(Math.max(a.left, b.left))},${round(Math.max(a.top, b.top))}`,
        });
      }
    }

    // --- clipped text, a box past its parent, an escape from the positioned parent.
    for (const element of document.body.querySelectorAll('*')) {
      if (skipped(element) || !showing(element)) continue;
      const box = element.getBoundingClientRect();
      if (box.width === 0 || box.height === 0) continue;
      const style = getComputedStyle(element);

      const ownText = [...element.childNodes].some(
        (n) => n.nodeType === Node.TEXT_NODE && (n.textContent ?? '').trim() !== '',
      );
      // Text in a child (a sortable header's button) is cut by this box all the same, and an
      // ellipsis on this box does not reach it.
      const cutsOverflow = style.overflowX === 'hidden' || style.overflowX === 'clip';
      const textBelow = !ownText && cutsOverflow && element.textContent.trim() !== '';
      if (
        (ownText && style.overflowX !== 'visible' && style.textOverflow !== 'ellipsis') ||
        (textBelow && element.querySelector('[class*="sortButton"], button, a'))
      ) {
        // An ellipsis does reach a link drawn inline in the text.
        const reached =
          style.textOverflow === 'ellipsis' &&
          [...element.querySelectorAll('[class*="sortButton"], button, a')].every(
            (inner) => getComputedStyle(inner).display === 'inline',
          );
        if (!reached && element.scrollWidth > element.clientWidth + 1 && element.clientWidth > 0) {
          flaws.push({
            check: 'clipped',
            where: describe(element),
            detail: `scrollWidth ${String(element.scrollWidth)} > clientWidth ${String(element.clientWidth)}`,
          });
        }
      }

      // An overlay's own box may leave its parent; what is inside it may not.
      if (element.matches('[data-overlay], [data-popover]')) continue;
      const parent = element.parentElement;
      if (!parent || parent === document.body || parent === document.documentElement) continue;
      const parentStyle = getComputedStyle(parent);
      if (parentStyle.display === 'contents') continue;

      const positioned = style.position === 'absolute' || style.position === 'fixed';
      if (!positioned && style.position !== 'sticky') {
        const pb = parent.getBoundingClientRect();
        const bl = parseFloat(parentStyle.borderLeftWidth);
        const br = parseFloat(parentStyle.borderRightWidth);
        // The margin box: a hit area drawn past its layout box by a negative margin is intended.
        const ml = parseFloat(style.marginLeft);
        const mr = parseFloat(style.marginRight);
        const mt = parseFloat(style.marginTop);
        const mb = parseFloat(style.marginBottom);
        const bt = parseFloat(parentStyle.borderTopWidth);
        const bb = parseFloat(parentStyle.borderBottomWidth);
        const sideways = holds(parent, 'x')
          ? 0
          : Math.max(box.right + mr - (pb.right - br), pb.left + bl - (box.left - ml));
        // Down and up too (the word that hung below its capsule), for text that leaves a box that
        // is drawn (a fill or an edge): a layout box that merely holds taller content is no flaw.
        const drawn =
          parentStyle.backgroundColor !== 'rgba(0, 0, 0, 0)' ||
          parseFloat(parentStyle.borderTopWidth) + parseFloat(parentStyle.borderBottomWidth) > 0;
        const inline =
          parentStyle.display.startsWith('inline') && !parentStyle.display.includes('flex');
        const vertical =
          inline || !drawn || !element.textContent.trim() || holds(parent, 'y')
            ? 0
            : Math.max(box.bottom + mb - (pb.bottom - bb), pb.top + bt - (box.top - mt));
        const out = Math.max(sideways, vertical);
        if (out > 1) {
          flaws.push({
            check: 'outside parent',
            where: `${describe(element)} in ${describe(parent)}`,
            detail: `${round(out)} px past the parent's padding box`,
          });
        }
      } else if (style.position === 'absolute') {
        const holder = (element as HTMLElement).offsetParent;
        if (holder && holder !== document.body && holder !== document.documentElement) {
          const hb = holder.getBoundingClientRect();
          const hs = getComputedStyle(holder);
          const l = hb.left + parseFloat(hs.borderLeftWidth);
          const r = hb.right - parseFloat(hs.borderRightWidth);
          const t = hb.top + parseFloat(hs.borderTopWidth);
          const b = hb.bottom - parseFloat(hs.borderBottomWidth);
          // A holder that clips (or scrolls) an axis cuts what is past its edge there on purpose:
          // the event strip's pictures scroll out at its ends.
          const out = Math.max(
            holds(holder, 'x') ? 0 : Math.max(l - box.left, box.right - r),
            holds(holder, 'y') ? 0 : Math.max(t - box.top, box.bottom - b),
          );
          if (out > 1) {
            flaws.push({
              check: 'escape',
              where: `${describe(element)} in ${describe(holder)}`,
              detail: `${round(out)} px outside the box it is positioned against`,
            });
          }
        }
      }
    }

    // --- collapsed: a column of a table that shows is never squeezed to nothing.
    for (const cell of document.querySelectorAll('th, td')) {
      if (skipped(cell) || !showing(cell)) continue;
      if (getComputedStyle(cell).display !== 'table-cell') continue;
      if (cell.getBoundingClientRect().width < 4 && cell.textContent.trim()) {
        flaws.push({
          check: 'collapsed',
          where: describe(cell),
          detail: 'a table column with text is under 4 px wide',
        });
      }
    }

    // --- alignment of the text in a row: in a row of boxes that centre their contents, the
    // lines of text of the boxes share one centre (the "Paused" that fell to a second line of
    // its capsule had its box centred and its text 20 px low).
    const textCentre = (box: Element) => {
      const tops: number[] = [];
      const bottoms: number[] = [];
      const inner = document.createTreeWalker(box, NodeFilter.SHOW_TEXT);
      for (let node = inner.nextNode(); node; node = inner.nextNode()) {
        if (!(node.textContent ?? '').trim()) continue;
        const parent = node.parentElement;
        if (!parent || !showing(parent) || skipped(parent)) continue;
        const range = document.createRange();
        range.selectNodeContents(node);
        for (const rect of range.getClientRects()) {
          if (rect.width < 0.5 || rect.height < 0.5) continue;
          tops.push(rect.top);
          bottoms.push(rect.bottom);
        }
      }
      if (tops.length !== 1) return null; // no text, or more than one line: not compared
      return ((tops[0] ?? 0) + (bottoms[0] ?? 0)) / 2;
    };
    for (const row of document.body.querySelectorAll('*')) {
      if (skipped(row) || !showing(row)) continue;
      const style = getComputedStyle(row);
      if (!style.display.endsWith('flex') || !style.flexDirection.startsWith('row')) continue;
      if (style.alignItems !== 'center' || style.flexWrap !== 'nowrap') continue;
      const lines = [...row.children]
        .filter((c) => !skipped(c) && showing(c) && getComputedStyle(c).position !== 'absolute')
        .map((c) => ({ c, y: textCentre(c) }))
        .filter((x): x is { c: Element; y: number } => x.y !== null);
      if (lines.length < 2) continue;
      const ys = lines.map((x) => x.y);
      const spread = Math.max(...ys) - Math.min(...ys);
      if (spread > 1.5) {
        flaws.push({
          check: 'alignment',
          where: describe(row),
          detail: `text centres differ by ${round(spread)} px (${lines.map((x) => describe(x.c)).join(', ')})`,
        });
      }
    }

    // --- alignment in the toolbars.
    for (const bar of document.querySelectorAll('[role="toolbar"]')) {
      if (skipped(bar) || !showing(bar)) continue;
      const items = [
        ...bar.querySelectorAll(
          'button, a[href], input, select, [role="button"], [role="tab"], [role="slider"]',
        ),
      ]
        .filter((e) => !skipped(e) && showing(e))
        .map((e) => ({ e, r: e.getBoundingClientRect() }))
        .filter((x) => x.r.width > 0 && x.r.height > 0)
        .sort((x, y) => x.r.top + x.r.height / 2 - (y.r.top + y.r.height / 2));
      // Rows: an item whose centre lies inside the first item's box of a row belongs to it.
      const rows: (typeof items)[] = [];
      for (const item of items) {
        const cy = item.r.top + item.r.height / 2;
        const row = rows.find((r) => {
          const first = r[0];
          return first !== undefined && cy >= first.r.top && cy <= first.r.bottom;
        });
        if (row) row.push(item);
        else rows.push([item]);
      }
      for (const row of rows) {
        const centres = row.map((x) => x.r.top + x.r.height / 2);
        const spread = Math.max(...centres) - Math.min(...centres);
        if (spread > 1) {
          flaws.push({
            check: 'alignment',
            where: describe(bar),
            detail: `centres differ by ${round(spread)} px (${row.map((x) => describe(x.e)).join(', ')})`,
          });
        }
      }
    }
    return flaws;
  });
  return found.filter(
    (flaw) =>
      !SWEEP_ALLOW.some(
        (a) =>
          a.check === flaw.check &&
          a.match.test(flaw.where) &&
          Number.parseFloat(flaw.detail) <= a.maxPx,
      ),
  );
}
