import { useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { EventExplain, FilterSubscription, SavedFilter } from '../api/types';
import { Button } from '../components/Button';
import { explainLines } from './explainWords';
import { refusalWords } from './problems';
import styles from './filters.module.css';

const HOUR_MS = 3_600_000;

const clockOf = (at: string) => {
  const when = new Date(at);
  return `${String(when.getHours()).padStart(2, '0')}:${String(when.getMinutes()).padStart(2, '0')}`;
};

/**
 * "Why is this here?" opened: the server works it out when asked (nothing more
 * kept per event), each condition with yes or no, the notices and the verdict, one line each.
 * Loading, then the lines; on an error, one quiet line.
 */
function WhyHere({
  eventId,
  filterId,
  cameraName,
}: {
  eventId: string;
  filterId: string;
  cameraName: (id: string) => string;
}) {
  const api = useApi();
  const [read, setRead] = useState<{ key: string; explain: EventExplain | null } | null>(null);
  const key = `${eventId} ${filterId}`;
  useEffect(() => {
    const aborted = new AbortController();
    api.explainEvent(eventId, filterId, aborted.signal).then(
      (explain) => {
        setRead({ key, explain });
      },
      () => {
        if (!aborted.signal.aborted) setRead({ key, explain: null });
      },
    );
    return () => {
      aborted.abort();
    };
  }, [api, eventId, filterId, key]);
  if (read?.key !== key) return <p className={styles.filtersNote}>Working it out…</p>;
  if (read.explain === null)
    return <p className={styles.filtersNote}>This could not be worked out just now.</p>;
  const lines = explainLines(read.explain, { camera: cameraName, zone: () => 'its zone' });
  return (
    <ul className={styles.filtersWhy} aria-label="Why is this here?">
      {lines.map((line, at) => (
        <li key={`${String(at)} ${line}`}>{line}</li>
      ))}
    </ul>
  );
}

/**
 * Under a result of a saved filter (E2 review: what Alerts had, on filters): "Why is this here?",
 * which opens the filter's conditions checked against this event, and, when the filter notifies
 * me, "Pause notifications 1 h": that subscription's pause, mine only.
 */
export function ResultFilterActions({
  eventId,
  filter,
  cameraName,
}: {
  eventId: string;
  filter: SavedFilter;
  cameraName: (id: string) => string;
}) {
  const [whyOf, setWhyOf] = useState<string | null>(null);
  const whyOpen = whyOf === `${eventId} ${filter.id}`;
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
  return (
    <div className={styles.filtersResultActions}>
      <Button
        variant="link"
        aria-expanded={whyOpen}
        onClick={() => {
          setWhyOf(whyOpen ? null : `${eventId} ${filter.id}`);
        }}
      >
        Why is this here?
      </Button>
      {whyOpen && <WhyHere eventId={eventId} filterId={filter.id} cameraName={cameraName} />}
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
