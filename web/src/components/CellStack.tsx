import type { ReactNode } from 'react';
import { cx } from './cx';
import styles from './CellStack.module.css';

/**
 * A table cell of two facts: the value in the table's text, and under it the second fact
 * ("3 of 9 d", "goes first for space") smaller and muted. Each line stays whole: it never wraps
 * mid-fact and gives way to an ellipsis. Read out as one phrase, "43.6 GB, 3 of 9 d". With no
 * detail it is the value alone, on one line.
 *
 * `whole`: the value is a name that must never be cut (a model's name, where two differ only at
 * their ends): it wraps onto more lines, between any characters if it must, instead of an ellipsis.
 * `wholeDetail`: the same for the muted line, when what it says must be read whole (what an
 * access token may do, "Read, Images, Names", in a phone's narrow column): it wraps between words instead.
 */
export function CellStack({
  value,
  detail,
  whole = false,
  wholeDetail = false,
}: {
  value: ReactNode;
  detail?: ReactNode;
  whole?: boolean;
  wholeDetail?: boolean;
}) {
  const hasDetail = detail !== undefined && detail !== null && detail !== false && detail !== '';
  return (
    <span className={styles.cellStack}>
      <span
        className={cx(styles.cellStackValue, whole && styles.cellStackWhole)}
        title={!whole && typeof value === 'string' ? value : undefined}
        data-cell-line=""
      >
        {value}
      </span>
      {hasDetail && (
        <>
          <span className="sr-only">, </span>
          <span
            className={cx(styles.cellStackDetail, wholeDetail && styles.cellStackWhole)}
            title={!wholeDetail && typeof detail === 'string' ? detail : undefined}
            data-cell-line=""
          >
            {detail}
          </span>
        </>
      )}
    </span>
  );
}
