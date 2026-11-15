import type { ReactNode } from 'react';
import { DoDont } from '../../designSystem/DoDont';
import styles from './smart_search.module.css';

/*
 * Smart search's specimens on the design-system page (design-system/patterns/events.md › A module's
 * read folds into its track), found by file so the core names no module. Development-only words,
 * as the page's own are.
 */

/** A specimen block of the design-system page: its anchor, title, rule and drawing. */
export interface Specimen {
  id: string;
  title: string;
  rule: string;
  draw: () => ReactNode;
}

function Cards({ lines }: { lines: readonly string[] }) {
  return (
    <ul className={styles.cards}>
      {lines.map((line) => (
        <li key={line} className={styles.card}>
          {line}
        </li>
      ))}
    </ul>
  );
}

function FoldSpecimen() {
  return (
    <DoDont
      good={{
        example: <Cards lines={['Person, Gate, 12 s', 'Vehicle, Dune, 40 s']} />,
        why: "one card per track: its appearance read (and a plate read) is drawn in the track's card by its module.",
      }}
      bad={{
        example: (
          <Cards
            lines={['Person, Gate, 12 s', 'Smart search: seen, Gate', 'Vehicle, Dune, 40 s']}
          />
        ),
        why: 'a second card for the same person: the read event listed beside its track.',
      }}
    />
  );
}

export const SPECIMENS: readonly Specimen[] = [
  {
    id: 'read-folds',
    title: "A module's read folds into its track",
    rule: "All events (1g D4): a module's read event about an object (smart search's appearance, a plate read) is not a card of its own when its track's event is in the list; the track's card shows the read through the module's read slot. A read whose track is not listed (a filter that found the read alone) keeps its card. Alerts and Detections are never folded.",
    draw: () => <FoldSpecimen />,
  },
];
