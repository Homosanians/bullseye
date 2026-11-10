import { Check, X } from 'lucide-react';
import type { ReactNode } from 'react';
import { Icon } from '../components/Icon';
import styles from './designSystem.module.css';

export interface DoDontCase {
  /** The specimen, drawn by the app's own code and styles. */
  example: ReactNode;
  /** Why, in one line. */
  why: string;
}

/**
 * A rule's right and wrong way side by side (a counter-example in the design
 * system is the equivalent of a failing test): "Do" with the right one, "Don't" with the wrong
 * one, each with its one-line why. The Markdown says the same in a "Do / Don't" line under the rule.
 */
export function DoDont({
  good,
  bad,
  stacked = false,
}: {
  good: DoDontCase;
  bad: DoDontCase;
  /** One above the other at the page's width: a wide specimen (a table) is never clipped. */
  stacked?: boolean;
}) {
  return (
    <div className={stacked ? `${styles.doDont} ${styles.doDontStacked}` : styles.doDont}>
      <figure className={styles.doDontCase} data-verdict="do">
        <div className={styles.doDontExample}>{good.example}</div>
        <figcaption className={styles.doDontWhy}>
          <Icon icon={Check} size="sm" /> <strong>Do</strong> {good.why}
        </figcaption>
      </figure>
      <figure className={styles.doDontCase} data-verdict="dont">
        <div className={styles.doDontExample}>{bad.example}</div>
        <figcaption className={styles.doDontWhy}>
          <Icon icon={X} size="sm" /> <strong>Don&rsquo;t</strong> {bad.why}
        </figcaption>
      </figure>
    </div>
  );
}
