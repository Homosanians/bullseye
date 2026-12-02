import {
  useContext,
  useLayoutEffect,
  useRef,
  useState,
  type ReactNode,
  type RefObject,
} from 'react';
import { useTranslation } from 'react-i18next';
import styles from './screens.module.css';
import { StageMenuSlotContext } from './timeline/stageMenuSlot';

/**
 * One camera's bar on a phone held upright: every control in one
 * row that scrolls sideways, nothing behind "⋯". The row snaps to its controls, shows no
 * scrollbar, and its right edge fades while more is hidden there. The scroller's event filter
 * (`StageMenuSlotContext`) is the row's last item.
 *
 * `over` is what stands over the picture right above the row (the PTZ bar, a fallback's reason):
 * outside the scrolling box, so that it neither scrolls away nor is cut off by it. It comes first
 * in the bar, so that Click to move and Presets follow the PTZ toggle in the focus order. While it
 * is there, its height (`--stage-over`, on the tile) lifts the zoom minimap above it, and the PTZ
 * pad too where the box reaches into the picture's left half (`--stage-over-left`), so that
 * nothing overlaps. The bar itself does not scroll: a
 * menu that opens from a control of the row is placed against it, not cut off.
 *
 * `corner` is Full screen («In the video corner»): an
 * icon over the picture's bottom right corner, never in the row, where the row's edge cut
 * it in half. It is part of the bar, so it fades with it in full screen and stays there to leave.
 */
export function StageRow({
  name,
  children,
  over,
  corner,
}: {
  name: string;
  children: ReactNode;
  over?: ReactNode;
  corner?: ReactNode;
}) {
  const { t } = useTranslation();
  const setSlot = useContext(StageMenuSlotContext)?.set;
  const bar = useRef<HTMLDivElement>(null);
  const row = useRef<HTMLDivElement>(null);
  const more = useRowLayout(bar, row);
  return (
    <div
      ref={bar}
      className={styles.stageBar}
      role="toolbar"
      aria-label={t('liveBar.controlsOf', { name })}
      data-overlay=""
      data-scroll=""
      data-more={more ? '' : undefined}
    >
      {over}
      <div ref={row} className={styles.stageRow} data-row="">
        {children}
        {setSlot && <span ref={setSlot} className={styles.stageMenuSlot} />}
      </div>
      {/* Over the picture's corner, right above the bar, on purpose (data-overlay: the sweep knows it). */}
      {corner && (
        <span className={styles.stageCorner} data-overlay="">
          {corner}
        </span>
      )}
    </div>
  );
}

/**
 * Keeps the row's layout said: whether it has more past its right edge (returned, for the fade),
 * and how tall what stands over the picture is (`--stage-over` on the tile). Measured on scroll,
 * on a resize of the row, of a control or of the box over the picture, and when a control or the
 * box comes or goes. The observers are made once, not on every render.
 */
function useRowLayout(
  barRef: RefObject<HTMLElement | null>,
  rowRef: RefObject<HTMLElement | null>,
): boolean {
  const [more, setMore] = useState(false);
  useLayoutEffect(() => {
    const bar = barRef.current;
    const row = rowRef.current;
    if (!bar || !row) return undefined;
    const tile = bar.parentElement;
    const measure = () => {
      // A pixel of slack: a fractional width never leaves a fade on a row scrolled to its end.
      setMore(row.scrollLeft + row.clientWidth < row.scrollWidth - 1);
      const over = bar.querySelector<HTMLElement>(':scope > [data-over]');
      const height = over?.offsetHeight ?? 0;
      const lift = `calc(${String(height)}px + var(--space-2))`;
      if (height > 0) tile?.style.setProperty('--stage-over', lift);
      else tile?.style.removeProperty('--stage-over');
      // The PTZ pad, at the picture's bottom left, is lifted only by a box that reaches into the
      // picture's left half (a long reason line): the PTZ bar alone stands right of it, and a pad
      // lifted for nothing is cut at a short picture's top.
      const box = over?.getBoundingClientRect();
      const frame = tile?.getBoundingClientRect();
      const wide =
        box !== undefined && frame !== undefined && box.left < frame.left + frame.width / 2;
      if (height > 0 && wide) tile?.style.setProperty('--stage-over-left', lift);
      else tile?.style.removeProperty('--stage-over-left');
    };
    const relayout = () => {
      const gap = peekGap(bar, row);
      if (gap === null) row.style.removeProperty('--row-gap');
      else row.style.setProperty('--row-gap', `${gap.toFixed(2)}px`);
      measure();
    };
    const resize = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(relayout);
    // Each control, and the controls in a `display: contents` box (the event filter's slot), which
    // has no box of its own to report.
    const observeAll = () => {
      if (!resize) return;
      resize.disconnect();
      resize.observe(row);
      for (const child of Array.from(row.children)) {
        if (getComputedStyle(child).display === 'contents') {
          for (const inner of Array.from(child.children)) resize.observe(inner);
        } else {
          resize.observe(child);
        }
      }
      const over = bar.querySelector(':scope > [data-over]');
      if (over) resize.observe(over);
    };
    const changed = () => {
      observeAll();
      relayout();
    };
    const mutations =
      typeof MutationObserver === 'undefined' ? null : new MutationObserver(changed);
    mutations?.observe(bar, { childList: true, subtree: true });
    row.addEventListener('scroll', measure, { passive: true });
    changed();
    return () => {
      row.removeEventListener('scroll', measure);
      mutations?.disconnect();
      resize?.disconnect();
      tile?.style.removeProperty('--stage-over');
      tile?.style.removeProperty('--stage-over-left');
    };
  }, [barRef, rowRef]);
  return more;
}

/** How much of the first control the row cannot show is on the screen: its glyph's middle and more. */
const PEEK = 0.6;

/** The controls laid out in the row, in order: a `display: contents` box gives its own. */
function controlsOf(row: HTMLElement): HTMLElement[] {
  const found: HTMLElement[] = [];
  for (const child of Array.from(row.children) as HTMLElement[]) {
    const style = getComputedStyle(child);
    if (style.display === 'contents') found.push(...controlsOf(child));
    else if (style.display !== 'none' && style.position !== 'absolute' && !child.hidden) {
      found.push(child);
    }
  }
  return found;
}

/** A length a custom property of `element` gives in pixels, or `fallback`. */
function pixels(element: HTMLElement, property: string, fallback: number): number {
  const value = Number.parseFloat(getComputedStyle(element).getPropertyValue(property));
  return Number.isFinite(value) ? value : fallback;
}

/**
 * The gap that makes the first control the row cannot show peek out by 60 %, cut by the screen's
 * edge (a row that ends on a whole control does not look as if
 * it scrolls; showing part of the next item says it does). The short fade lies on that part only,
 * never on a control shown whole. The controls before it are packed with one fixed gap, at least
 * `--space-1`, as many as fit. Null where everything fits, or nothing is measured (no layout): the
 * row keeps its plain gap.
 */
function peekGap(bar: HTMLElement, row: HTMLElement): number | null {
  const widths = controlsOf(row)
    .map((control) => control.getBoundingClientRect().width)
    .filter((width) => width > 0);
  if (widths.length < 2) return null;
  const minGap = pixels(row, '--space-1', 4);
  const fade = pixels(bar, '--row-fade', 16);
  const start = Number.parseFloat(getComputedStyle(row).paddingLeft) || 0;
  const room = row.clientWidth;
  const total = widths.reduce((sum, width) => sum + width, 0);
  if (start + total + minGap * (widths.length - 1) <= room) return null;
  let before = total;
  for (let shown = widths.length - 1; shown >= 1; shown -= 1) {
    const next = widths[shown] ?? 0;
    before -= next;
    // On the screen: 60 % of the next control, and never less than the fade over it.
    const peek = Math.max(next * PEEK, fade + minGap);
    const gap = (room - peek - start - before) / shown;
    if (gap >= minGap) return gap;
  }
  return null;
}
