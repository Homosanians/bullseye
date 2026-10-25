import { cx } from '../components/cx';
import styles from './StillImage.module.css';

export interface StillImageProps {
  /** The camera's name, shown on the empty slot. */
  cameraName: string;
  /** The moment in words (`3:05:12 PM`), shown on the empty slot. */
  time: string;
  className?: string;
}

/** The slot of a picture is always 16:9, whatever it holds, so that a list never jumps. */
export const STILL_ASPECT_RATIO = '16 / 9';

/**
 * The slot of a result's picture. For now it holds its empty state only: the camera's name and
 * the time, at the picture's size. Task 7 adds the loading and the picture to this component,
 * and keeps the empty state's text and size as they are. The slot is decorative: the row or the
 * card around it says the same in words.
 */
export function StillImage({ cameraName, time, className }: StillImageProps) {
  return (
    <span
      className={cx(styles.slot, className)}
      style={{ aspectRatio: STILL_ASPECT_RATIO }}
      data-still="empty"
      aria-hidden="true"
    >
      <span className={styles.camera}>{cameraName}</span>
      <span className={styles.time}>{time}</span>
    </span>
  );
}
