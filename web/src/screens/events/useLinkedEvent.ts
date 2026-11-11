import { useEffect, useState } from 'react';
import { ApiError, type ApiClient } from '../../api/client';
import type { EventHit } from '../../api/types';

/**
 * The event a notice's link opens (`#/events?event=<id>`), read by its id whatever list is shown:
 * `loading` until the box answers, the event as a result, or `gone` when the box no longer keeps
 * it (or it is not the user's: the box answers both alike), `failed` when it could not be asked.
 * Null for no link.
 */
export type LinkedEvent =
  | { id: string; state: 'loading' }
  | { id: string; state: 'found'; hit: EventHit }
  | { id: string; state: 'gone' }
  | { id: string; state: 'failed' };

export function useLinkedEvent(api: ApiClient, id: string | null): LinkedEvent | null {
  const [read, setRead] = useState<LinkedEvent | null>(null);
  useEffect(() => {
    if (id === null) return;
    let live = true;
    api.getEventHit(id).then(
      (hit) => {
        if (live) setRead({ id, state: 'found', hit });
      },
      (failure: unknown) => {
        // A box that cannot answer now is not an event gone: the page goes on as without the link.
        if (!live) return;
        setRead({
          id,
          state: failure instanceof ApiError && failure.status === 404 ? 'gone' : 'failed',
        });
      },
    );
    return () => {
      live = false;
    };
  }, [api, id]);
  if (id === null) return null;
  return read?.id === id ? read : { id, state: 'loading' };
}
