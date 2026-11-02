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
  /** Where the focus goes when the anchor has gone (a mark that was redrawn): the scale. */
  fallback?: RefObject<HTMLElement | null>;
  onClose: () => void;
  children: ReactNode;
  /** A side panel's width (`--size-side-panel`) beside the control: the events dialog, with its pictures. */
  wide?: boolean;
}

/**
 * What a mark or the filter menu opens: a small panel beside its control (it does not hide the
 * scroller, so a change of filter is seen at once), or a bottom sheet on the phone. Escape and a
 * press outside close it.
 */
export function ScrollerPopover({
  title,
  anchor,
  fallback,
  onClose,
  children,
  wide = false,
}: ScrollerPopoverProps) {
  const phone = useMediaQuery(PHONE_QUERY);
  if (phone) {
    return (
      <BottomSheet title={title} onClose={onClose}>
        {children}
      </BottomSheet>
    );
  }
  return (
    <Panel title={title} anchor={anchor} fallback={fallback} onClose={onClose} wide={wide}>
      {children}
    </Panel>
  );
}

function Panel({ title, anchor, fallback, onClose, children, wide }: ScrollerPopoverProps) {
  const panel = useRef<HTMLDivElement>(null);
  const [place, setPlace] = useState<{ top: number; left: number } | null>(null);

  /** The focus goes back to what opened the panel, or to the scale when that is gone. */
  const giveBack = () => {
    const from = anchor.current;
    if (from?.isConnected) from.focus();
    else fallback?.current?.focus();
  };

  // Escape, or a press outside both the panel and the control that opened it (that control toggles it).
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      onClose();
      giveBack();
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
    // `giveBack` reads the refs when it runs.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [anchor, fallback, onClose]);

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
    // The key handler only keeps Tab inside the dialog, as the focus trap of a modal does.
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions
    <div
      ref={panel}
      role="dialog"
      aria-label={title}
      tabIndex={-1}
      className={styles.popover}
      data-wide={wide === true ? '' : undefined}
      style={place ?? { top: 0, left: 0, opacity: 0 }}
      // Tab does not wander off into the page behind: past either end of the panel it closes
      // it, and the focus goes back to where it came from.
      onKeyDown={(event) => {
        if (event.key !== 'Tab') return;
        const stops = Array.from(
          event.currentTarget.querySelectorAll<HTMLElement>(
            'button:not(:disabled), input:not(:disabled)',
          ),
        );
        const edge = event.shiftKey ? stops[0] : stops[stops.length - 1];
        const onPanel = document.activeElement === event.currentTarget;
        if (stops.length === 0 || document.activeElement === edge || (onPanel && event.shiftKey)) {
          event.preventDefault();
          onClose();
          giveBack();
        }
      }}
    >
      {children}
    </div>,
    document.body,
  );
}
