import type { ReactNode } from 'react';
import styles from './CellStack.module.css';

/**
 * A table cell of two facts: the value in the table's text, and under it the second fact
 * ("≈ 3.1 days", "goes first for space") smaller and muted. Each line stays whole: it never wraps
 * mid-fact and gives way to an ellipsis. Read out as one phrase, "43.6 GB, ≈ 3.1 days". With no
 * detail it is the value alone, on one line.
 */
export function CellStack({ value, detail }: { value: ReactNode; detail?: ReactNode }) {
  const hasDetail = detail !== undefined && detail !== null && detail !== false && detail !== '';
  return (
    <span className={styles.cellStack}>
      <span className={styles.cellStackValue} data-cell-line="">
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
