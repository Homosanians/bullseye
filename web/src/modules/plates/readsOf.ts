import { useEffect, useState } from 'react';
import type { ApiClient } from '../../api/client';
import { useApi } from '../../api/context';
import type { PlateRead } from '../../api/types';

/** The tracks one `reads?object=` asks for: the box's page of reads, so one answer holds them all. */
const ASK_AT_MOST = 50;

interface Waiting {
  resolve: (read: PlateRead | null) => void;
  reject: (error: unknown) => void;
}

/**
 * The best read of each track a page of results shows, asked in one request per page
 * (`GET plates/reads?object=…`), not one per result: the ids asked in one render are gathered and
 * sent together after it. Only the asks on their way are shared; an answer is not kept, so a
 * result drawn again (or a feed row that changed) asks again. `forget` drops an ask on its way.
 */
class ReadsOfTracks {
  private readonly known = new Map<string, Promise<PlateRead | null>>();
  private waiting = new Map<string, Waiting[]>();
  private queued = false;

  constructor(private readonly api: ApiClient) {}

  of(objectId: string): Promise<PlateRead | null> {
    const known = this.known.get(objectId);
    if (known) return known;
    const asked = new Promise<PlateRead | null>((resolve, reject) => {
      this.waiting.set(objectId, [...(this.waiting.get(objectId) ?? []), { resolve, reject }]);
    });
    this.known.set(objectId, asked);
    if (!this.queued) {
      this.queued = true;
      queueMicrotask(() => {
        this.send();
      });
    }
    return asked;
  }

  forget(objectId: string) {
    this.known.delete(objectId);
  }

  /** Every page of the reads of these tracks: the box pages by its own cursor (`next`). */
  private async allOf(objects: readonly string[]): Promise<PlateRead[]> {
    const items: PlateRead[] = [];
    let cursor: string | null = null;
    do {
      const page = await this.api.listPlateReads(
        cursor === null ? { objects } : { objects, cursor },
      );
      items.push(...page.items);
      cursor = page.next;
    } while (cursor !== null);
    return items;
  }

  private send() {
    this.queued = false;
    const waiting = this.waiting;
    this.waiting = new Map();
    const ids = [...waiting.keys()];
    for (let at = 0; at < ids.length; at += ASK_AT_MOST) {
      const some = ids.slice(at, at + ASK_AT_MOST);
      this.allOf(some).then(
        (items) => {
          for (const id of some) {
            // Answered: the next mount asks again, so a read made since (or a list changed) shows.
            this.known.delete(id);
            const read = items.find((item) => item.objectId === id) ?? null;
            for (const one of waiting.get(id) ?? []) one.resolve(read);
          }
        },
        (error: unknown) => {
          for (const id of some) {
            // A failed ask is asked again next time.
            this.known.delete(id);
            for (const one of waiting.get(id) ?? []) one.reject(error);
          }
        },
      );
    }
  }
}

const byClient = new WeakMap<ApiClient, ReadsOfTracks>();

function readsOf(api: ApiClient): ReadsOfTracks {
  let found = byClient.get(api);
  if (!found) {
    found = new ReadsOfTracks(api);
    byClient.set(api, found);
  }
  return found;
}

/**
 * The best read of a track: undefined while it is asked, null when it has none (or the ask
 * failed: a result without its read is still a result). `reload` asks it again.
 */
export function useReadOf(objectId: string | null): {
  read: PlateRead | null | undefined;
  reload: () => void;
} {
  const api = useApi();
  const [round, setRound] = useState(0);
  const [found, setFound] = useState<{ key: string; read: PlateRead | null } | null>(null);
  const key = `${objectId ?? ''}|${String(round)}`;
  useEffect(() => {
    if (objectId === null) return;
    let alive = true;
    readsOf(api)
      .of(objectId)
      .then(
        (read) => {
          if (alive) setFound({ key, read });
        },
        () => {
          if (alive) setFound({ key, read: null });
        },
      );
    return () => {
      alive = false;
    };
  }, [api, objectId, key]);
  return {
    read: objectId === null ? null : found?.key === key ? found.read : undefined,
    reload: () => {
      if (objectId !== null) readsOf(api).forget(objectId);
      setRound((was) => was + 1);
    },
  };
}
