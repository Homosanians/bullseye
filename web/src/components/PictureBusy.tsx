import type { ReactNode } from 'react';
import { useBusyAfterDelay } from './busyDelay';
import { cx } from './cx';
import styles from './PictureBusy.module.css';

/**
 * A player's wait (README rule 24): the last frame stays and, past
 * --motion-busy-delay, the shared busy spinner shows over it. Never on the play button: a
 * playback toggle always answers, so Pause and Play work while the box is still to answer.
 * Put `mark` inside the picture's positioned box and `busy` on its region's `aria-busy`.
 */
export function usePictureBusy(waiting: boolean): { busy: boolean; mark: ReactNode } {
  const late = useBusyAfterDelay(waiting);
  if (!waiting) return { busy: false, mark: null };
  return {
    busy: late.busy,
    mark: (
      <span
        className={cx(styles.pictureBusy, late.timer.className)}
        onAnimationEnd={late.timer.onAnimationEnd}
        data-picture-busy=""
        aria-hidden="true"
      >
        {late.busy && <span className={styles.spinner} data-spinner="" />}
      </span>
    ),
  };
}
