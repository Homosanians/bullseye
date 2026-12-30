import { useCallback, useEffect, useRef, useState } from 'react';
import { useApi } from '../api/context';
import type { FilterSubscription } from '../api/types';
import { notifyDraftOf, subscriptionDraftOf } from './SubscriptionFields';

/**
 * Whether a filter notifies me, switched at once from outside its editor (a list's card). The change
 * shows before Bullseye answers and is put back when it is refused (`change` rejects). Switched off
 * and on again here, my channels, break and nudge are as they were.
 */
export function useFollow(filterId: string | null) {
  const api = useApi();
  const [read, setRead] = useState<{
    id: string;
    subscription: FilterSubscription | null;
    failed: boolean;
  } | null>(null);
  const [wanted, setWanted] = useState<boolean | null>(null);
  /** The subscription left here, so that following again is following as before. */
  const left = useRef<FilterSubscription | null>(null);

  useEffect(() => {
    if (filterId === null) return;
    let live = true;
    left.current = null;
    api.readMyFilterSubscription(filterId).then(
      ({ subscription }) => {
        if (live) setRead({ id: filterId, subscription, failed: false });
      },
      () => {
        if (live) setRead({ id: filterId, subscription: null, failed: true });
      },
    );
    return () => {
      live = false;
    };
  }, [api, filterId]);

  const current = read !== null && read.id === filterId ? read : null;
  const subscription = current?.subscription ?? null;

  const change = useCallback(
    async (on: boolean) => {
      if (filterId === null) return;
      setWanted(on);
      try {
        if (on) {
          const before = left.current;
          const kept = await api.putMyFilterSubscription(
            filterId,
            subscriptionDraftOf(notifyDraftOf(before), before?.pausedUntil ?? null),
          );
          setRead({ id: filterId, subscription: kept, failed: false });
        } else {
          await api.leaveMyFilterSubscription(filterId);
          left.current = subscription;
          setRead({ id: filterId, subscription: null, failed: false });
        }
      } finally {
        setWanted(null);
      }
    },
    [api, filterId, subscription],
  );

  return {
    loaded: current !== null,
    failed: current?.failed ?? false,
    on: wanted ?? subscription !== null,
    busy: wanted !== null,
    subscription,
    change,
  };
}
