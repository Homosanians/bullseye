import type { ReactNode } from 'react';
import { cx } from './cx';
import styles from './CellStack.module.css';

/**
 * A table cell of two facts: the value in the table's text, and under it the second fact
 * ("≈ 3.1 days", "goes first for space") smaller and muted. Each line stays whole: it never wraps
 * mid-fact and gives way to an ellipsis. Read out as one phrase, "43.6 GB, ≈ 3.1 days". With no
 * detail it is the value alone, on one line.
 *
 * `whole`: the value is a name that must never be cut (a model's name, where two differ only at
 * their ends): it wraps onto more lines, between any characters if it must, instead of an ellipsis.
 */
export function CellStack({
  value,
  detail,
  whole = false,
}: {
  value: ReactNode;
  detail?: ReactNode;
  whole?: boolean;
}) {
  const hasDetail = detail !== undefined && detail !== null && detail !== false && detail !== '';
  return (
    <span className={styles.cellStack}>
      <span className={cx(styles.cellStackValue, whole && styles.cellStackWhole)} data-cell-line="">
        {value}
      </span>
      {hasDetail && (
        <>
          <span className="sr-only">, </span>
          <span className={styles.cellStackDetail} data-cell-line="">
            {detail}
          </span>
        </>
      )}
    </span>
  );
}
