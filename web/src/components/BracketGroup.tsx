import type { ReactNode } from 'react';
import styles from './BracketGroup.module.css';

/**
 * Things that are one choice, joined by a bracket on their left (a `[` line in
 * `--color-border-control`, with a tick at its top and bottom), under the one title they share. A
 * model set in the library: its image and text models are installed and used together, so they
 * show as one block with one title, one size and one "Use this model". Read
 * out as a group named by that title: `titleId` is the id of the title on screen, never a second
 * copy of its words.
 */
export function BracketGroup({ titleId, children }: { titleId: string; children: ReactNode }) {
  return (
    <div role="group" aria-labelledby={titleId} className={styles.bracketGroup}>
      {children}
    </div>
  );
}
