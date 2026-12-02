import type { ReactNode } from 'react';
import { cx } from './cx';
import styles from './TitleCount.module.css';

/** A count: a whole number, or a number with "+" when there are more than were counted ("50+"). */
export type CountValue = number | `${number}+`;

/** A count read so far: "50+" while more are left to read, else the number. */
export function countOf(count: number, more: boolean): CountValue {
  return more ? `${count}+` : count;
}

function words(count: CountValue, of?: number): string {
  const one =
    typeof count === 'number'
      ? count.toLocaleString('en-US')
      : `${Number(count.slice(0, -1)).toLocaleString('en-US')}+`;
  return of === undefined ? one : `${one} of ${of.toLocaleString('en-US')}`;
}

export interface CountProps {
  count: CountValue;
  /** The whole it is part of: "3 of 10" (a filtered list). */
  of?: number;
  /** Where it sits: the host's placement only (a row's end), never its look. */
  className?: string;
  /** What the figure counts, on hover ("In the last 24 h"). */
  title?: string;
  'aria-hidden'?: boolean;
}

/**
 * A count's figure on its own: regular weight, muted, figures of one width, the size of the text
 * around it. `TitleCount` draws it after a title; a row draws it at its end (`CheckboxTree`).
 */
export function Count({ count, of, className, title, 'aria-hidden': hidden }: CountProps) {
  return (
    <span className={cx(styles.count, className)} title={title} aria-hidden={hidden}>
      {words(count, of)}
    </span>
  );
}

export interface TitleCountProps {
  title: ReactNode;
  /** Absent (not known yet): the title alone. */
  count?: CountValue;
  /** The whole the count is part of: "Cameras 3 of 10" while a filter hides some. */
  of?: number;
  /**
   * A zero is not said: the title alone where nothing to count is the calm state (Health with no
   * problems), not "Health 0". Without it a zero is a count like any other ("Cameras 0").
   */
  hideZero?: boolean;
}

/**
 * A heading with a count ("Cameras 10", "Health 3", "Results 50+"): the title in bold, then the
 * count in regular weight, muted and tabular, `--space-2` after it. Inside the heading element it
 * names: the count is read with the title ("Cameras 10"). Never "Cameras (10)" or "50+ results".
 */
export function TitleCount({ title, count, of, hideZero = false }: TitleCountProps) {
  const said = count !== undefined && !(hideZero && count === 0);
  return (
    <span className={styles.titleCount}>
      <span className={styles.title}>{title}</span>
      {said && (
        <>
          {/* A space for the name read out ("Cameras 10"); the gap draws it. */}{' '}
          <Count count={count} of={of} />
        </>
      )}
    </span>
  );
}
