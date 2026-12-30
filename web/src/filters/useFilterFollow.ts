import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import type { FilterSubscription } from '../api/types';
import { notifyDraftOf, subscriptionDraftOf } from './SubscriptionFields';

interface Read {
  id: string;
  subscription: FilterSubscription | null;
  /** `gone`: the filter itself was deleted, so nobody is told through it. */
  state: 'read' | 'failed' | 'gone';
}

const isGone = (error: unknown) => error instanceof ApiError && error.status === 404;

/** A pause that is still ahead; one that has passed is not sent again. */
const pauseAhead = (until: string | null | undefined) =>
  until != null && Date.parse(until) > Date.now() ? until : null;

/**
 * Whether a filter notifies me, switched at once from outside its editor (a list's card). The change
 * shows before Bullseye answers and is put back when it is refused (`change` rejects). Switched off
 * and on again while the card stays open, my channels, break and nudge are as they were; later it
 * starts from the usual ones, as following from the editor does.
 */
export function useFilterFollow(filterId: string | null) {
  const api = useApi();
  const [read, setRead] = useState<Read | null>(null);
  const [round, setRound] = useState(0);
  const [wanted, setWanted] = useState<boolean | null>(null);
  /** The subscription left here, so that following again is following as before. */
  const left = useRef<FilterSubscription | null>(null);

  useEffect(() => {
    if (filterId === null) return;
    let live = true;
    left.current = null;
    api.readMyFilterSubscription(filterId).then(
      ({ subscription }) => {
        if (live) setRead({ id: filterId, subscription, state: 'read' });
      },
      (refused: unknown) => {
        if (live)
          setRead({
            id: filterId,
            subscription: null,
            state: isGone(refused) ? 'gone' : 'failed',
          });
      },
    );
    return () => {
      live = false;
    };
  }, [api, filterId, round]);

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
            subscriptionDraftOf(notifyDraftOf(before), pauseAhead(before?.pausedUntil)),
          );
          setRead({ id: filterId, subscription: kept, state: 'read' });
        } else {
          await api.leaveMyFilterSubscription(filterId).catch((refused: unknown) => {
            // Left already, on another device: what was asked holds.
            if (!isGone(refused)) throw refused;
          });
          left.current = subscription;
          setRead({ id: filterId, subscription: null, state: 'read' });
        }
      } finally {
        setWanted(null);
      }
    },
    [api, filterId, subscription],
  );

  return {
    state: current?.state ?? 'reading',
    on: wanted ?? subscription !== null,
    busy: wanted !== null,
    subscription,
    change,
    readAgain: () => {
      setRound((was) => was + 1);
    },
  };
}
