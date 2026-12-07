import { useContext, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import styles from './screens.module.css';
import { PlayheadSlotContext } from './timeline/playheadSlot';

/**
 * One camera's step back, play/pause, step forward and speed on a phone held upright: a capsule at
 * the right end of the standing scroller's playhead line, the time they act on (design rule "The
 * playhead stands still and the tape moves"). The scroller gives the place (`PlayheadSlotContext`)
 * while it draws its playhead there; where it gives none (no scroller, a clip range on) or the
 * picture is full screen, the controls stay where they are written, in the bar's row.
 */
export function PlayheadControls({ children, full }: { children: ReactNode; full: boolean }) {
  const node = useContext(PlayheadSlotContext)?.node ?? null;
  if (node === null || full) return <>{children}</>;
  return createPortal(
    <span
      className={styles.playheadControls}
      role="group"
      aria-label="Playback controls"
      data-playhead-controls=""
    >
      {children}
    </span>,
    node,
  );
}
