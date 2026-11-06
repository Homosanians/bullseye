import { Bell } from 'lucide-react';
import { useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { FilterSubscription, SavedFilter } from '../api/types';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { SubscriptionForm, subscriptionWords } from './SubscriptionForm';
import styles from './filters.module.css';

/**
 * "Notify me": my own subscription to a filter I can read: push or e-mail, its level,
 * break, quiet hours and pause. One per filter; leaving one an administrator set is allowed when
 * its policy is `may_leave`.
 */
export function NotifyMe({ filter }: { filter: SavedFilter }) {
  const api = useApi();
  const [read, setRead] = useState<{
    id: string;
    subscription: FilterSubscription | null;
  } | null>(null);
  const [open, setOpen] = useState(false);
  const [failed, setFailed] = useState(false);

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

  return (
    <section className={styles.filtersSection} aria-label="Notify me">
      <div className={styles.filtersSectionHead}>
        <h3 className={styles.filtersSectionTitle}>
          <Icon icon={Bell} />
          Notify me
        </h3>
        {loaded && !open && (
          <Button
            onClick={() => {
              setOpen(true);
            }}
          >
            {subscription === null ? 'Notify me' : 'Change'}
          </Button>
        )}
      </div>
      {failed && <p className={styles.filtersNote}>Your subscription could not be read.</p>}
      {loaded && !open && (
        <p className={styles.filtersNote}>
          {subscription === null
            ? 'You are not notified about this filter.'
            : `You are notified: ${subscriptionWords(subscription)}.`}
          {subscription?.setBy === 'admin' && ' Set by an administrator.'}
        </p>
      )}
      {loaded && open && (
        <SubscriptionForm
          key={subscription?.id ?? 'new'}
          value={subscription}
          note={subscription?.setBy === 'admin' ? 'Set by an administrator.' : undefined}
          onCancel={() => {
            setOpen(false);
          }}
          onSave={async (draft) => {
            const kept = await api.putMyFilterSubscription(filter.id, draft);
            setRead({ id: filter.id, subscription: kept });
            setOpen(false);
          }}
          onLeave={async () => {
            await api.leaveMyFilterSubscription(filter.id);
            setRead({ id: filter.id, subscription: null });
            setOpen(false);
          }}
        />
      )}
    </section>
  );
}
