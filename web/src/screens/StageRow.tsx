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
 * outside the scrolling box, so that it neither scrolls away nor is cut off by it. The bar itself
 * does not scroll: a menu that opens from a control of the row is placed against it, not cut off.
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
  const row = useRef<HTMLDivElement>(null);
  const more = useMoreToTheRight(row);
  return (
    <div
      className={styles.stageBar}
      role="toolbar"
      aria-label={t('liveBar.controlsOf', { name })}
      data-overlay=""
      data-scroll=""
      data-more={more ? '' : undefined}
    >
      <div ref={row} className={styles.stageRow}>
        {children}
        {setSlot && <span ref={setSlot} className={styles.stageMenuSlot} />}
      </div>
      {over}
    </div>
  );
}

/** Whether a sideways scroller has more past its right edge, kept up to date on scroll and resize. */
function useMoreToTheRight(ref: RefObject<HTMLElement | null>): boolean {
  const [more, setMore] = useState(false);
  useLayoutEffect(() => {
    const element = ref.current;
    if (!element) return undefined;
    const measure = () => {
      // A pixel of slack: a fractional width never leaves a fade on a row scrolled to its end.
      setMore(element.scrollLeft + element.clientWidth < element.scrollWidth - 1);
    };
    measure();
    element.addEventListener('scroll', measure, { passive: true });
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(measure);
    observer?.observe(element);
    // A control that comes or goes (PTZ, the event filter) changes the width of the content.
    for (const child of Array.from(element.children)) observer?.observe(child);
    return () => {
      element.removeEventListener('scroll', measure);
      observer?.disconnect();
    };
  });
  return more;
}
