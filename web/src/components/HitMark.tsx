import type { ReactNode } from 'react';
import styles from './HitMark.module.css';

/**
 * What a search found inside a piece of text (design-system/components.md › HitMark): a `mark` with
 * the accent-line tint behind those characters, the text's own colour and weight kept, so the text
 * still reads as one. Settings search marks its matched words with it, a plate read the part of the
 * plate a search found. Nothing else: never a status, a selection or an emphasis.
 */
export function HitMark({ children }: { children: ReactNode }) {
  return <mark className={styles.mark}>{children}</mark>;
}
