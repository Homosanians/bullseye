import type { ReactNode } from 'react';
import styles from './BracketGroup.module.css';

/**
 * Things that are one choice, joined by a bracket on their left (a `[` line in
 * `--color-border-control`, with a tick at its top and bottom), under the one title they share. A
 * model set in the library: its image and text models are installed and used together, so they
 * show as one block with one title, one size and one "Use this model". Read
 * out as a group named by its title.
 */
export function BracketGroup({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div role="group" aria-label={title} className={styles.bracketGroup}>
      {children}
    </div>
  );
}
