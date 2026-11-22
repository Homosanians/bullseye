import { KeyValueList } from '../components/SidePanel';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

const NOTE = 'Camera was turned; the zone was not checked';

/**
 * An event seen while its PTZ camera was turned (patterns/events.md, Camera was
 * turned): the filter's zone stood for the whole picture, and the event says so on a muted second
 * line. The counter-example is a turned-camera event that looks like a zone event.
 */
export function TurnedEventSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <div className={styles.panel}>
            <KeyValueList
              items={[
                { key: 'when', label: 'When', value: '22 Nov, 14:05:12' },
                { key: 'what', label: 'What', value: 'Person', detail: NOTE },
              ]}
            />
          </div>
        ),
        why: 'the kind alone, and under it on the muted second line that the zone was not checked.',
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
  );
}
