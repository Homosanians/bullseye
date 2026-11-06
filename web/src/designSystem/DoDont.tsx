import type { ReactNode } from 'react';
import styles from './designSystem.module.css';

/**
 * A rule's right and wrong specimens side by side (a counter-example in the
 * design system is the equivalent of a failing test). The Don't is drawn as it was, never fixed,
 * with the owner's words for why; the Do is the shipped component. The markdown's "Do / Don't"
 * tables say the same.
 */
export function DoDont({
  title,
  why,
  good,
  bad,
}: {
  title: string;
  /** One line, in the owner's words where there are some. */
  why: string;
  good: ReactNode;
  bad: ReactNode;
}) {
  return (
    <figure className={styles.doDont} aria-label={title}>
      <figcaption className={styles.doDontTitle}>{title}</figcaption>
      <div className={styles.doDontPair}>
        <div className={styles.doDontDo} role="group" aria-label={`${title}: do`}>
          <span className={styles.doDontWord}>Do</span>
          {good}
        </div>
        <div className={styles.doDontDont} role="group" aria-label={`${title}: don't`}>
          <span className={styles.doDontWord}>Don&apos;t</span>
          {bad}
          <p className={styles.doDontWhy}>{why}</p>
        </div>
      </div>
    </figure>
  );
}
