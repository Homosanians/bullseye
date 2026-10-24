import {
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
  type ReactNode,
  type RefObject,
} from 'react';
import { createPortal } from 'react-dom';
import { BottomSheet } from '../../components/BottomSheet';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import styles from './eventMarks.module.css';

const EDGE_PX = 8;
const GAP_PX = 4;

interface ScrollerPopoverProps {
  title: string;
  /** The control or mark it opened from: the popover sits beside it, and the focus returns to it. */
  anchor: RefObject<HTMLElement | null>;
  onClose: () => void;
  children: ReactNode;
}

/**
 * What a mark or the filter menu opens: a small panel beside its control (it does not hide the
 * scroller, so a change of filter is seen at once), or a bottom sheet on the phone. Escape and a
 * press outside close it.
 */
export function ScrollerPopover({ title, anchor, onClose, children }: ScrollerPopoverProps) {
  const phone = useMediaQuery(PHONE_QUERY);
  if (phone) {
    return (
      <BottomSheet title={title} onClose={onClose}>
        {children}
      </BottomSheet>
    );
  }
  return (
    <Panel title={title} anchor={anchor} onClose={onClose}>
      {children}
    </Panel>
  );
}

function Panel({ title, anchor, onClose, children }: ScrollerPopoverProps) {
  const panel = useRef<HTMLDivElement>(null);
  const [place, setPlace] = useState<{ top: number; left: number } | null>(null);

  // Escape, or a press outside both the panel and the control that opened it (that control toggles it).
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      onClose();
      anchor.current?.focus();
    };
    const onPointer = (event: PointerEvent) => {
      const target = event.target;
      if (!(target instanceof Node)) return;
      if (panel.current?.contains(target) || anchor.current?.contains(target)) return;
      onClose();
    };
    document.addEventListener('keydown', onKey, true);
    document.addEventListener('pointerdown', onPointer);
    return () => {
      document.removeEventListener('keydown', onKey, true);
      document.removeEventListener('pointerdown', onPointer);
    };
  }, [anchor, onClose]);

  useLayoutEffect(() => {
    const button = anchor.current?.getBoundingClientRect();
    const box = panel.current?.getBoundingClientRect();
    if (!button || !box) return;
    const below = button.bottom + GAP_PX;
    const top =
      below + box.height > window.innerHeight - EDGE_PX && button.top - GAP_PX - box.height >= 0
        ? button.top - GAP_PX - box.height
        : Math.max(EDGE_PX, Math.min(below, window.innerHeight - box.height - EDGE_PX));
    // Beside a mark at the scroller's edge it opens to the right of it; under the menu button, from its left.
    const left = Math.max(EDGE_PX, Math.min(button.left, window.innerWidth - box.width - EDGE_PX));
    setPlace({ top, left });
    panel.current?.focus();
  }, [anchor]);

  return createPortal(
    <div
      ref={panel}
      role="dialog"
      aria-label={title}
      tabIndex={-1}
      className={styles.popover}
      style={place ?? { top: 0, left: 0, opacity: 0 }}
    >
      {children}
    </div>,
    document.body,
  );
}
