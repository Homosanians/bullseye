import { Ellipsis } from 'lucide-react';
import { useCallback, useContext, useId, useRef, useState, type ReactNode } from 'react';
import { PHONE_UPRIGHT_QUERY } from '../breakpoints';
import { Icon } from '../components/Icon';
import { StatusDot } from '../components/StatusDot';
import { useMediaQuery } from '../components/useMediaQuery';
import styles from './screens.module.css';
import { StageMenuSlotContext } from './timeline/stageMenuSlot';
import { useDismiss } from './useDismiss';

/**
 * The end of the one-camera view's control bar. On a phone held upright the bar is one row: the
 * time, play/pause, the steps and the speed stay in it, and the rest (add to case, debug, help,
 * zoom, LQ/HQ, full screen) moves behind a "⋯" into a tray that opens over the picture. The
 * controls are the same elements in both places and stay mounted while the tray is shut, so
 * their keys, their state and what they opened go on as they were.
 */
export function StageOverflow({
  children,
  menuSlot = false,
  mark,
}: {
  children: ReactNode;
  /** One camera's bar: the tray has a place for the scroller's event filter (`StageMenuSlot`). */
  menuSlot?: boolean;
  /**
   * Something in the tray needs a look (a stream that fell back): "⋯" carries
   * the warning dot, and its name says why ("More controls, main stream couldn't start").
   */
  mark?: string;
}) {
  const setSlot = useContext(StageMenuSlotContext)?.set;
  const compact = useMediaQuery(PHONE_UPRIGHT_QUERY);
  const trayId = useId();
  const root = useRef<HTMLSpanElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const close = useCallback((byKeyboard: boolean) => {
    // Escape with a popup of the tray open (Zoom, Help) is that popup's: the tray stays.
    const nested = root.current?.querySelector('[data-tray] [aria-expanded="true"]') ?? null;
    if (byKeyboard && nested !== null) return;
    setOpen(false);
    if (byKeyboard) button.current?.focus();
  }, []);
  useDismiss(open && compact, root, close);

  if (!compact) return <span className={styles.stageBarEnd}>{children}</span>;
  return (
    <span ref={root} className={styles.stageBarEnd} data-compact="">
      <button
        ref={button}
        type="button"
        className={styles.stageButton}
        aria-label={mark === undefined ? 'More controls' : `More controls, ${mark}`}
        title={mark === undefined ? 'More controls' : `More controls, ${mark}`}
        aria-expanded={open}
        aria-controls={trayId}
        data-marked={mark === undefined ? undefined : ''}
        onClick={() => {
          setOpen((was) => !was);
        }}
      >
        <Icon icon={Ellipsis} />
        {mark !== undefined && <StatusDot tone="warning" className={styles.stageButtonMark} />}
      </button>
      <span
        id={trayId}
        className={styles.stageTray}
        data-tray=""
        role="group"
        aria-label="More controls"
        hidden={!open}
        // A press on something in it that takes no focus (a segment's label, its padding) puts
        // the focus here, inside the tray, and not on the camera grid around it, which would shut
        // the tray before the press chose anything (on a touch tap the focus moves late, with the
        // compatibility mousedown).
        tabIndex={-1}
      >
        {children}
        {menuSlot && setSlot && <span ref={setSlot} className={styles.stageMenuSlot} />}
      </span>
    </span>
  );
}
