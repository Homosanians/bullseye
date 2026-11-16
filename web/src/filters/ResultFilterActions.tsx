import { Bell, BellOff, Check, Clock, Save, TriangleAlert, X, type LucideIcon } from 'lucide-react';
import { useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { EventExplain, FilterSubscription, SavedFilter } from '../api/types';
import { Button } from '../components/Button';
import { Collapsible } from '../components/Collapsible';
import { Icon } from '../components/Icon';
import { useModuleConditionWords } from '../modules/conditions';
import { explainPanel, type ExplainMark, type ExplainRow } from './explainWords';
import { refusalWords } from './problems';
import { FactList, FactRow, type FactTone } from '../components/FactRow';
import styles from './filters.module.css';

const HOUR_MS = 3_600_000;

const clockOf = (at: string) => {
  const when = new Date(at);
  return `${String(when.getHours()).padStart(2, '0')}:${String(when.getMinutes()).padStart(2, '0')}`;
};

/** Each row's icon, its colour, and what a screen reader hears for it. */
export const MARK_LOOK: Readonly<
  Record<ExplainMark, { icon: LucideIcon; tone: FactTone; name: string }>
> = {
  matched: { icon: Check, tone: 'success', name: 'Matched' },
  not_matched: { icon: X, tone: 'danger', name: 'Not matched' },
  counted: { icon: Clock, tone: 'muted', name: 'Counted at the time' },
  notified: { icon: Bell, tone: 'neutral', name: 'Notice' },
  not_notified: { icon: BellOff, tone: 'muted', name: 'No notice' },
  footage: { icon: Save, tone: 'neutral', name: 'Footage' },
  critical: { icon: TriangleAlert, tone: 'warning', name: 'Urgency' },
};

/** One bordered group of rows under its title ("Conditions", "What happened"). */
function FactGroup({
  title,
  rows,
  note = null,
}: {
  title: string;
  rows: readonly ExplainRow[];
  note?: string | null;
}) {
  return (
    <section className={styles.filtersWhyPart}>
      <h4 className={styles.filtersSectionTitle}>{title}</h4>
      <FactList label={title} note={note}>
        {rows.map((row, at) => {
          const look = MARK_LOOK[row.mark];
          return (
            <FactRow
              key={`${String(at)} ${row.label}`}
              icon={look.icon}
              tone={look.tone}
              mark={look.name}
              label={row.label}
              value={row.value}
            />
          );
        })}
      </FactList>
    </section>
  );
}

interface Read {
  key: string;
  explain: EventExplain | null;
  subscription: FilterSubscription | null;
}

/**
 * Under a result of a saved filter (E2 review: what Alerts had, on filters): "Why is this here?",
 * a link that opens the filter's conditions checked against this event, worked out by the server
 * when asked (nothing more kept per event), and what happened: each notice I
 * may read and the footage. Its last line is "Pause notifications for 1 h" when the filter
 * notifies me: that subscription's pause, mine only. While the answer is coming the link's
 * chevron turns busy (README rule 24); an error is one quiet line.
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
  const api = useApi();
  const key = `${eventId} ${filter.id}`;
  const [openOf, setOpenOf] = useState<string | null>(null);
  const open = openOf === key;
  const [read, setRead] = useState<Read | null>(null);
  const moduleWords = useModuleConditionWords();
  useEffect(() => {
    if (!open) return;
    const aborted = new AbortController();
    void Promise.all([
      api.explainEvent(eventId, filter.id, aborted.signal).catch(() => null),
      api.getMyFilterSubscription(filter.id).catch(() => null),
    ]).then(([explain, subscription]) => {
      if (!aborted.signal.aborted) setRead({ key, explain, subscription });
    });
    return () => {
      aborted.abort();
    };
  }, [api, eventId, filter.id, key, open]);
  const answered = read?.key === key ? read : null;
  const [pausing, setPausing] = useState(false);
  const [refusal, setRefusal] = useState<string | null>(null);
  const [shownAt] = useState(() => Date.now());
  const subscription = answered?.subscription ?? null;
  const paused =
    subscription?.pausedUntil !== null &&
    subscription?.pausedUntil !== undefined &&
    Date.parse(subscription.pausedUntil) > shownAt;
  const panel =
    answered !== null && answered.explain !== null
      ? explainPanel(answered.explain, {
          camera: cameraName,
          zone: () => 'its zone',
          conditions: moduleWords,
        })
      : null;

  const pause = (held: FilterSubscription) => {
    setRefusal(null);
    setPausing(true);
    api
      .putMyFilterSubscription(filter.id, {
        // A pause keeps how it goes: following its level, or its own channels.
        channels: held.followsLevel ? null : held.channels,
        nudge: held.nudge,
        breakSeconds: held.breakSeconds,
        quietHours: held.quietHours,
        pausedUntil: new Date(Date.now() + HOUR_MS).toISOString(),
      })
      .then(
        (kept) => {
          setRead({ key, explain: answered?.explain ?? null, subscription: kept });
        },
        (failure: unknown) => {
          setRefusal(refusalWords(failure));
        },
      )
      .finally(() => {
        setPausing(false);
      });
  };

  return (
    <Collapsible
      variant="link"
      title="Why is this here?"
      className={styles.filtersWhy}
      open={open}
      onOpenChange={(opened) => {
        setOpenOf(opened ? key : null);
      }}
      waiting={open && answered === null}
    >
      {answered !== null && (
        <div className={styles.filtersWhyBody}>
          {panel === null ? (
            <p className={styles.filtersNote}>This could not be worked out just now.</p>
          ) : (
            <>
              <p className={styles.filtersMuted}>{panel.headline}</p>
              <FactGroup title="Conditions" rows={panel.conditions} note={panel.conditionsNote} />
              <FactGroup title="What happened" rows={panel.happened} />
            </>
          )}
          {subscription !== null &&
            (paused ? (
              <p className={styles.filtersNote}>
                Notifications paused until {clockOf(subscription.pausedUntil ?? '')}
              </p>
            ) : (
              <Button
                variant="link"
                className={styles.filtersWhyPause}
                waiting={pausing}
                onClick={() => {
                  pause(subscription);
                }}
              >
                <Icon icon={BellOff} size="sm" />
                Pause notifications for 1 h
              </Button>
            ))}
          {refusal !== null && (
            <p role="alert" className={styles.filtersError}>
              {refusal}
            </p>
          )}
        </div>
      )}
    </Collapsible>
  );
}
