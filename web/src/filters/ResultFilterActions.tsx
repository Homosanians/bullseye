import { useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { FilterSubscription, SavedFilter } from '../api/types';
import { Button } from '../components/Button';
import { filterSummary } from './conditionWords';
import { refusalWords } from './problems';
import styles from './filters.module.css';

const HOUR_MS = 3_600_000;

const clockOf = (at: string) => {
  const when = new Date(at);
  return `${String(when.getHours()).padStart(2, '0')}:${String(when.getMinutes()).padStart(2, '0')}`;
};

/**
 * Under a result of a saved filter (E2 review: what Alerts had, on filters): "Why is this here?",
 * the filter in one line (the rules it passed come when the server keeps them per event), and,
 * when the filter notifies me, "Pause notifications 1 h": that subscription's pause, mine only.
 */
export function ResultFilterActions({
  filter,
  cameraName,
}: {
  filter: SavedFilter;
  cameraName: (id: string) => string;
}) {
  const api = useApi();
  const [read, setRead] = useState<{ id: string; subscription: FilterSubscription | null } | null>(
    null,
  );
  const [refusal, setRefusal] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    api.getMyFilterSubscription(filter.id).then(
      (subscription) => {
        if (live) setRead({ id: filter.id, subscription });
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, filter.id]);
  const [shownAt] = useState(() => Date.now());
  const subscription = read?.id === filter.id ? read.subscription : null;
  const paused =
    subscription?.pausedUntil !== null &&
    subscription?.pausedUntil !== undefined &&
    Date.parse(subscription.pausedUntil) > shownAt;
  const why = filterSummary(filter.conditions?.all ?? [], {
    camera: cameraName,
    zone: () => 'a zone',
  });
  return (
    <div className={styles.filtersResultActions}>
      <p className={styles.filtersNote}>
        Why is this here? {filter.name}: {why}
      </p>
      {subscription !== null &&
        (paused ? (
          <p className={styles.filtersNote}>
            Paused until {clockOf(subscription.pausedUntil ?? '')}
          </p>
        ) : (
          <Button
            variant="link"
            onClick={() => {
              setRefusal(null);
              api
                .putMyFilterSubscription(filter.id, {
                  channels: subscription.channels,
                  level: subscription.level,
                  breakSeconds: subscription.breakSeconds,
                  quietHours: subscription.quietHours,
                  pausedUntil: new Date(Date.now() + HOUR_MS).toISOString(),
                })
                .then(
                  (kept) => {
                    setRead({ id: filter.id, subscription: kept });
                  },
                  (failure: unknown) => {
                    setRefusal(refusalWords(failure));
                  },
                );
            }}
          >
            Pause notifications 1 h
          </Button>
        ))}
      {refusal !== null && (
        <p role="alert" className={styles.filtersError}>
          {refusal}
        </p>
      )}
    </div>
  );
}
