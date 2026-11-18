import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { eventsHref, LIST_AS_IS } from '../../screens/events/eventsAddress';
import type { EventActionProps, EventActionsModule } from '../searchFilters';
import manifest from './manifest.json';

/** The labels of the tracks Smart search describes. */
const READ_LABELS: ReadonlySet<string> = new Set(manifest.tier2.labels);

/**
 * "Find similar": the ranked results by this event's object, offered only while
 * the object has a vector of the model in use. Nothing for a track it does not describe, or while
 * that is asked: an action that could only fail is not shown.
 */
function FindSimilar({ objectId, label }: EventActionProps) {
  const { t } = useTranslation('smart_search');
  const api = useApi();
  const wanted = label !== null && READ_LABELS.has(label);
  const [comparable, setComparable] = useState<string | null>(null);

  useEffect(() => {
    if (!wanted) return;
    let live = true;
    api.getSmartSearchObject(objectId).then(
      (answer) => {
        if (live) setComparable(answer.canFindSimilar === true ? objectId : null);
      },
      () => {
        if (live) setComparable(null);
      },
    );
    return () => {
      live = false;
    };
  }, [api, objectId, wanted]);

  if (!wanted || comparable !== objectId) return null;
  return (
    <a href={eventsHref('detections', { ...LIST_AS_IS, similar: objectId })}>
      {t('similar.action')}
    </a>
  );
}

export const EVENT_ACTION: EventActionsModule['EVENT_ACTION'] = { Action: FindSimilar };
