import { useEffect, useState } from 'react';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { FilterSubscription, SavedFilter, UserSummary } from '../api/types';
import { Button } from '../components/Button';
import { Checkbox } from '../components/Checkbox';
import { Switch } from '../components/Switch';
import { refusalWords } from './problems';
import { MAY_NOT_LEAVE, SubscriptionForm, subscriptionWords } from './SubscriptionForm';
import styles from './filters.module.css';

/** What turning Notify me on starts with: push, normal (Settings' channels per level come later). */
const STARTS_AS = { channels: ['push' as const], level: 'normal' as const };

/**
 * Notify: the second part of a selected filter. For
 * me: on or off, then its level, "at most once every", the pause and, under More, its channels
 * (`SubscriptionForm`, the one editor). One an administrator set says so, and may be left when its
 * policy is `may_leave`. An administrator also notifies everyone, or chosen users, on a public
 * filter: subscriptions set by an admin, `may_leave`.
 */
export function NotifyMe({ filter }: { filter: SavedFilter }) {
  const api = useApi();
  const { isAdmin } = usePermissions();
  const [read, setRead] = useState<{
    id: string;
    subscription: FilterSubscription | null;
  } | null>(null);
  const [failed, setFailed] = useState(false);
  const [refusal, setRefusal] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    let live = true;
    api.getMyFilterSubscription(filter.id).then(
      (subscription) => {
        if (live) setRead({ id: filter.id, subscription });
      },
      () => {
        if (live) setFailed(true);
      },
    );
    return () => {
      live = false;
    };
  }, [api, filter.id]);

  const subscription = read?.id === filter.id ? read.subscription : null;
  const loaded = read?.id === filter.id;
  const mayLeave = subscription?.mayLeave ?? true;

  const turn = (on: boolean) => {
    setBusy(true);
    setRefusal(null);
    (on
      ? api.putMyFilterSubscription(filter.id, STARTS_AS)
      : api.leaveMyFilterSubscription(filter.id).then(() => null)
    ).then(
      (kept) => {
        setBusy(false);
        setRead({ id: filter.id, subscription: kept });
      },
      (failure: unknown) => {
        setBusy(false);
        setRefusal(refusalWords(failure));
      },
    );
  };

  return (
    <section className={styles.filtersSection} aria-label="Notify">
      <div className={styles.filtersSectionHead}>
        <h3 className={styles.filtersSectionTitle}>Notify</h3>
      </div>
      {failed && <p className={styles.filtersNote}>Your subscription could not be read.</p>}
      {loaded && (
        <>
          <Switch
            label="Notify me"
            checked={subscription !== null}
            disabled={busy || (subscription !== null && !mayLeave)}
            onChange={turn}
          />
          {subscription !== null && (
            <p className={styles.filtersNote}>
              {subscriptionWords(subscription)}
              {subscription.setBy === 'admin' && ' · Set by admin'}
              {!mayLeave && `. ${MAY_NOT_LEAVE}`}
            </p>
          )}
          {subscription !== null && (
            <SubscriptionForm
              key={`${subscription.id}:${subscription.level}:${subscription.channels.join(',')}`}
              value={subscription}
              onSave={async (draft) => {
                const kept = await api.putMyFilterSubscription(filter.id, draft);
                setRead({ id: filter.id, subscription: kept });
              }}
            />
          )}
        </>
      )}
      {refusal !== null && (
        <p role="alert" className={styles.filtersError}>
          {refusal}
        </p>
      )}
      {isAdmin && filter.visibility === 'public' && <NotifyOthers filter={filter} />}
    </section>
  );
}

/**
 * An administrator's "Notify everyone" or chosen users on a public filter: each a subscription
 * set by an admin, `may_leave`, push at normal (each user changes theirs). Audited by the server.
 */
function NotifyOthers({ filter }: { filter: SavedFilter }) {
  const api = useApi();
  const { me } = usePermissions();
  const [users, setUsers] = useState<readonly UserSummary[]>([]);
  const [theirs, setTheirs] = useState<readonly FilterSubscription[]>([]);
  const [chosen, setChosen] = useState<ReadonlySet<string> | null>(null);
  const [everyone, setEveryone] = useState(false);
  const [busy, setBusy] = useState(false);
  const [refusal, setRefusal] = useState<string | null>(null);

  useEffect(() => {
    let live = true;
    void Promise.all([
      api.listUsers(),
      api.listSubscriptions({ filter: filter.id }),
      api.getFilterAudience(filter.id),
    ]).then(
      ([list, subscriptions, audience]) => {
        if (!live) return;
        setUsers(list.filter((user) => user.id !== me?.id));
        setTheirs(subscriptions.filter((one) => one.userId !== me?.id));
        setEveryone(audience.audience === 'everyone');
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, filter.id, me?.id]);

  if (users.length === 0) return null;
  const subscribed = new Set(theirs.map((one) => one.userId));
  const ticked = chosen ?? subscribed;
  /** Everyone: stored on the box, so people added later are notified too. */
  const notifyEveryone = async () => {
    setBusy(true);
    setRefusal(null);
    try {
      await api.setFilterAudience(filter.id, { audience: 'everyone', ...STARTS_AS });
      setEveryone(true);
      setTheirs(
        (await api.listSubscriptions({ filter: filter.id })).filter((one) => one.userId !== me?.id),
      );
      setChosen(null);
    } catch (failure) {
      setRefusal(refusalWords(failure));
    } finally {
      setBusy(false);
    }
  };
  /** Names ticked by hand are the chosen users, even when every name is ticked. */
  const save = async (next: ReadonlySet<string>) => {
    setBusy(true);
    setRefusal(null);
    try {
      if (everyone) {
        await api.setFilterAudience(filter.id, { audience: 'chosen' });
        setEveryone(false);
      }
      for (const user of users) {
        const had = theirs.find((one) => one.userId === user.id);
        if (next.has(user.id) && !had)
          await api.putSubscription({ userId: user.id, filterId: filter.id, ...STARTS_AS });
        // Only what an admin set is taken back here; a user's own stays theirs.
        if (!next.has(user.id) && had?.setBy === 'admin') await api.deleteSubscription(had.id);
      }
      setTheirs(
        (await api.listSubscriptions({ filter: filter.id })).filter((one) => one.userId !== me?.id),
      );
      setChosen(null);
    } catch (failure) {
      setRefusal(refusalWords(failure));
    } finally {
      setBusy(false);
    }
  };
  return (
    <div className={styles.filtersCard} role="group" aria-label="Notify others">
      <div className={styles.filtersSectionHead}>
        <h4 className={styles.filtersCardTitle}>Notify others</h4>
        <Button
          variant="link"
          disabled={busy}
          onClick={() => {
            void notifyEveryone();
          }}
        >
          Notify everyone
        </Button>
      </div>
      <p className={styles.filtersCardValue}>
        {everyone
          ? 'Everyone (including people added later)'
          : subscribed.size === 0
            ? 'No one yet'
            : `Chosen: ${users
                .filter((user) => subscribed.has(user.id))
                .map((user) => user.name)
                .join(', ')}`}
      </p>
      <p className={styles.filtersNote}>Set by admin: each can change theirs, and leave it.</p>
      {users.map((user) => (
        <Checkbox
          key={user.id}
          label={user.name}
          checked={ticked.has(user.id)}
          disabled={busy}
          onChange={() => {
            const next = new Set(ticked);
            if (!next.delete(user.id)) next.add(user.id);
            setChosen(next);
          }}
        />
      ))}
      {chosen !== null && (
        <Button
          disabled={busy}
          onClick={() => {
            void save(chosen);
          }}
        >
          Save who is notified
        </Button>
      )}
      {refusal !== null && (
        <p role="alert" className={styles.filtersError}>
          {refusal}
        </p>
      )}
    </div>
  );
}
