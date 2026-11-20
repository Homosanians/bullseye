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
 * is there, its height (`--stage-over`, on the tile) lifts what lies at the picture's foot (the
 * zoom minimap, the PTZ pad) above it, so that nothing overlaps. The bar itself does not scroll: a
 * menu that opens from a control of the row is placed against it, not cut off.
 */
export function StageRow({
  name,
  children,
  over,
}: {
  name: string;
  children: ReactNode;
  over?: ReactNode;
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
      const height = bar.querySelector<HTMLElement>(':scope > [data-over]')?.offsetHeight ?? 0;
      if (height > 0) {
        tile?.style.setProperty('--stage-over', `calc(${String(height)}px + var(--space-2))`);
      } else {
        tile?.style.removeProperty('--stage-over');
      }
    };
    const resize = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(measure);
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
      measure();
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
    };
  }, [barRef, rowRef]);
  return more;
}
