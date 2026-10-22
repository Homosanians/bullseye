import { cx } from './cx';
import styles from './Truncate.module.css';

export interface TruncateProps {
  /** The text. It stays on one line; what does not fit ends in an ellipsis. */
  children: string;
  className?: string;
}

/**
 * A single line of text that ends in an ellipsis where the room ends, with the whole text in
 * its `title` (hover, and long press on some browsers). On a phone the detail page shows it in
 * full. A `title` on a span is not reached by the keyboard: where the text sits in a control (a
 * checkbox label, a card's button), put the same `title` on that control as well. It takes the width its parent gives it, so the parent must be allowed to shrink
 * (`min-width: 0` in a flex row).
 */
export function Truncate({ children, className }: TruncateProps) {
  return (
    <span className={cx(styles.truncate, className)} title={children}>
      {children}
    </span>
  );
}
