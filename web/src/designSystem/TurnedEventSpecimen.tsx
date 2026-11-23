import { KeyValueList } from '../components/SidePanel';
import events from '../screens/events/events.module.css';
import search from '../screens/search/search.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

const NOTE = 'Camera was turned; the zone was not checked';

const TIMES = ['14:05:12', '14:07:40', '14:09:03'];

/** A few cards of the feed grid, drawn with the grid's own styles; `note` puts the note under each. */
function Cards({ note }: { note: boolean }) {
  return (
    <ul className={styles.turnedCards}>
      {TIMES.map((time) => (
        <li key={time} className={search.card}>
          <span className={search.cardPicture}>
            <span className={search.cardNoPicture}>
              <span>Dune</span>
              <span>{time}</span>
            </span>
            <span className={search.cardKind}>
              <span className={search.cardKindWord}>Person</span>
            </span>
          </span>
          {note && <span className={styles.turnedCardNote}>{NOTE}</span>}
        </li>
      ))}
    </ul>
  );
}

/**
 * An event seen while its PTZ camera was turned (patterns/events.md, Camera was
 * turned): the filter's zone stood for the whole picture, and the opened event says so on a muted
 * second line. Its cards and rows say nothing of it: under every tile it got in
 * the way. The counter-examples are a turned-camera event that looks like a zone event, and the
 * note under every card in the grid.
 */
export function TurnedEventSpecimen() {
  return (
    <>
      <DoDont
        good={{
          example: (
            <div className={styles.stack}>
              <div className={styles.panel}>
                <KeyValueList
                  items={[
                    { key: 'when', label: 'When', value: '22 Nov, 14:05:12' },
                    { key: 'what', label: 'What', value: 'Person', detail: NOTE },
                  ]}
                />
              </div>
              {/* The phone's sheet has no list: the same words on a muted line under the player. */}
              <div className={styles.panel}>
                <p className={events.eventsDetailsTurned}>{NOTE}</p>
              </div>
            </div>
          ),
          why: 'the kind alone, and under it on the muted second line that the zone was not checked; on a phone’s sheet, a muted line under the player.',
        }}
        bad={{
          example: (
            <div className={styles.panel}>
              <KeyValueList
                items={[
                  { key: 'when', label: 'When', value: '22 Nov, 14:05:12' },
                  { key: 'what', label: 'What', value: 'Person · Walkway' },
                ]}
              />
            </div>
          ),
          why: 'a turned-camera event that looks like a zone event: a zone it was never checked against, joined by a middle dot.',
        }}
      />
      <DoDont
        good={{
          example: <Cards note={false} />,
          why: 'the cards as any other: the note waits in the opened event’s details.',
        }}
        bad={{
          example: <Cards note />,
          why: 'the note under every card in the grid: the same line again and again, in the way.',
        }}
      />
    </>
  );
}
