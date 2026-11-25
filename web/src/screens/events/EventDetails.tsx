import { useTranslation } from 'react-i18next';
import type { EventHit } from '../../api/types';
import { KeyValueList } from '../../components/SidePanel';
import { HitActions, HitRead, useModuleOwns } from '../../modules/ModuleSearchFilters';
import { formatClock, formatDateWords } from '../../time/boxTime';
import { formatPercent } from '../format';
import type { ZoneClock } from '../zoneClock';
import { durationWords, kindTag, kindWords } from '../search/searchWords';
import styles from './events.module.css';

/**
 * The facts and actions under the player (E-R5): when, how long, what and from which source, and
 * an alert's rule, label and confidence; for an alert, its "⋯" (Why is this here?, Mute this rule
 * for 1 h, and for an administrator Edit rule). The way to the camera at that moment and the clip's
 * download are the player's own buttons. `full` false: the alert's actions alone (the phone's sheet,
 * whose title and first line already say the rest), after the turned camera's note when it has one.
 */
export function EventDetails({
  hit,
  full,
  what,
  length,
}: {
  hit: EventHit;
  clock: ZoneClock;
  full: boolean;
  /** What and Length in the words of the module that listed a result of its own (a scene), in place of the event's. */
  what?: string;
  length?: string;
}) {
  const { t } = useTranslation('core');
  const { event, details } = hit;
  // A module's read event says its confidence in words, in its read (no percentage).
  const owned = useModuleOwns(event.source, event.kind);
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
      value: length ?? durationWords(start, event.end === null ? null : Date.parse(event.end)),
    },
    {
      key: 'what',
      label: 'What',
      value: what ?? (tag === null ? kindWords(event.kind) : `${kindWords(event.kind)}, ${tag}`),
      // Seen with the PTZ camera turned: a filter's zone stood for the whole picture. A muted second
      // line under What, so it never reads as a zone event (patterns/events.md).
      ...(details.ptzAway === true ? { detail: t('eventDetails.ptzAway') } : {}),
    },
    ...(alert === null
      ? []
      : [
          {
            key: 'rule',
            label: 'Rule',
            value: `${alert.urgency === 'critical' ? 'Critical, ' : ''}${alert.ruleName ?? ''}`,
          },
        ]),
    ...(details.objectClass === null
      ? []
      : [{ key: 'label', label: 'Label', value: details.objectClass }]),
    ...(details.confidence === null || owned
      ? []
      : [
          {
            key: 'confidence',
            label: 'Confidence',
            value: formatPercent(details.confidence),
          },
        ]),
    ...(details.foundLater === true
      ? [
          {
            key: 'foundLater',
            label: t('eventDetails.noticed'),
            value: t('eventDetails.foundLater'),
          },
        ]
      : []),
  ];
  // What a module read of the event's object (a plate, and an administrator's Add to list): the
  // phone's sheet too, where the rest is already said.
  const read = <HitRead hit={hit} cameraName={event.cameraId ?? ''} place="details" />;
  // What a module lets the user do with the object: apart from what it read.
  const actions = <HitActions hit={hit} className={styles.eventsDetailsActions} />;
  if (!full) {
    return (
      <div className={styles.eventsDetails}>
        {/* The sheet has no list: seen with the camera turned, a muted line of its own under the player. */}
        {details.ptzAway === true && (
          <p className={styles.eventsDetailsTurned}>{t('eventDetails.ptzAway')}</p>
        )}
        {read}
        {actions}
      </div>
    );
  }
  return (
    <div className={styles.eventsDetails}>
      <KeyValueList items={items} />
      {read}
      {actions}
    </div>
  );
}
