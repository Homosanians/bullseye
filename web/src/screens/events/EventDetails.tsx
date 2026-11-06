import type { EventHit } from '../../api/types';
import { KeyValueList } from '../../components/SidePanel';
import { RowMenu } from '../../feed/FeedList';
import { useAlertActions } from '../../feed/useAlertActions';
import { formatClock, formatDateWords } from '../../time/boxTime';
import type { ZoneClock } from '../zoneClock';
import { durationWords, kindTag, kindWords } from '../search/searchWords';
import styles from './events.module.css';

/**
 * The facts and actions under the player (E-R5): when, how long, what and from which source, and
 * an alert's rule, label and confidence; for an alert, its "⋯" (Why is this here?, Mute this rule
 * for 1 h, and for an administrator Edit rule). The way to the camera at that moment and the clip's
 * download are the player's own buttons. `full` false: the alert's actions alone (the phone's sheet,
 * whose title and first line already say the rest).
 */
export function EventDetails({
  hit,
  clock,
  full,
}: {
  hit: EventHit;
  clock: ZoneClock;
  full: boolean;
}) {
  const { onWhy, onMute, layer } = useAlertActions(clock);
  const { event, details } = hit;
  const row = hit.feedRow;
  const alert = row?.show === 'alert' ? row : null;
  const start = Date.parse(event.start);
  const tag = kindTag(event.source);
  const items = [
    {
      key: 'when',
      label: 'When',
      value: `${formatDateWords(start, { year: false })}, ${formatClock(start, { seconds: true })}`,
    },
    {
      key: 'length',
      label: 'Length',
      value: durationWords(start, event.end === null ? null : Date.parse(event.end)),
    },
    {
      key: 'what',
      label: 'What',
      value: tag === null ? kindWords(event.kind) : `${kindWords(event.kind)} · ${tag}`,
    },
    ...(alert === null
      ? []
      : [
          {
            key: 'rule',
            label: 'Rule',
            value: `${alert.priority === 'urgent' ? 'Urgent · ' : ''}${alert.ruleName ?? ''}`,
          },
        ]),
    ...(details.objectClass === null
      ? []
      : [{ key: 'label', label: 'Label', value: details.objectClass }]),
    ...(details.confidence === null
      ? []
      : [
          {
            key: 'confidence',
            label: 'Confidence',
            value: `${String(Math.round(details.confidence * 100))}%`,
          },
        ]),
  ];
  if (!full && alert === null) return null;
  return (
    <div className={styles.eventsDetails}>
      {full && <KeyValueList items={items} />}
      {alert !== null && (
        <div className={styles.eventsDetailsActions}>
          <span>Alert</span>
          <RowMenu row={alert} onWhy={onWhy} onMute={onMute} />
        </div>
      )}
      {layer}
    </div>
  );
}
