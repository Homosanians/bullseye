import search from '../screens/search/search.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

const TIMES = ['21:56:18', '21:51:02'];

/**
 * One day of the results grid, drawn with its own styles: the sticky day heading, then the cards,
 * the first one selected. `flush` sets the list right under the heading, as it was.
 */
function Day({ flush }: { flush: boolean }) {
  return (
    <section className={styles.resultRingDay}>
      <h3 className={search.dayHeading}>Today</h3>
      <ul className={search.grid} style={flush ? { paddingTop: 0 } : undefined}>
        {TIMES.map((time, at) => (
          <li key={time} className={search.card} aria-current={at === 0 || undefined}>
            <span className={search.cardPicture}>
              <span className={search.cardNoPicture}>
                <span>Gate</span>
                <span>{time}</span>
              </span>
              <span className={search.cardKind}>
                <span className={search.cardKindWord}>Vehicle</span>
              </span>
            </span>
          </li>
        ))}
      </ul>
    </section>
  );
}

/**
 * The selected result's ring under a sticky day heading (patterns/events.md, The results): the
 * ring is drawn outside the card, and the heading is opaque and on top, so the list keeps room for
 * the ring under it. The counter-example is the list flush under the heading, which covered the
 * ring's top edge: the selected card's top edge was missing.
 */
export function ResultRingSpecimen() {
  return (
    <DoDont
      good={{
        example: <Day flush={false} />,
        why: 'The list starts a ring’s reach below the heading: the selected card’s edge is whole, its top too.',
      }}
      bad={{
        example: <Day flush />,
        why: 'The list flush under the heading: the heading covers the ring’s top, and the selected card’s top edge is missing.',
      }}
    />
  );
}
