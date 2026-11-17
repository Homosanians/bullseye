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

/** One ask: a track, and the text a search asked (so the box says how its read matched it). */
const keyOf = (objectId: string, text: string | undefined) => `${text ?? ''}\u0000${objectId}`;

/**
 * The best read of each track a page of results shows, asked in one request per page
 * (`GET plates/reads?object=…`), not one per result: the ids asked in one render are gathered and
 * sent together after it, with the search's text when there is one (`text=`: the read that matched
 * it, with how). Only the asks on their way are shared; an answer is not kept,
 * so a result drawn again (or a feed row that changed) asks again. `forget` drops an ask on its way.
 */
class ReadsOfTracks {
  private readonly known = new Map<string, Promise<PlateRead | null>>();
  private waiting = new Map<
    string,
    { objectId: string; text: string | undefined; asks: Waiting[] }
  >();
  private queued = false;

  constructor(private readonly api: ApiClient) {}

  of(objectId: string, text?: string): Promise<PlateRead | null> {
    const key = keyOf(objectId, text);
    const known = this.known.get(key);
    if (known) return known;
    const asked = new Promise<PlateRead | null>((resolve, reject) => {
      const was = this.waiting.get(key);
      this.waiting.set(key, { objectId, text, asks: [...(was?.asks ?? []), { resolve, reject }] });
    });
    this.known.set(key, asked);
    if (!this.queued) {
      this.queued = true;
      queueMicrotask(() => {
        this.send();
      });
    }
    return asked;
  }

  forget(objectId: string, text?: string) {
    this.known.delete(keyOf(objectId, text));
  }

  /** Every page of the reads of these tracks: the box pages by its own cursor (`next`). */
  private async allOf(objects: readonly string[], text: string | undefined): Promise<PlateRead[]> {
    const items: PlateRead[] = [];
    let cursor: string | null = null;
    do {
      const asked = text === undefined ? { objects } : { objects, text };
      const page = await this.api.listPlateReads(cursor === null ? asked : { ...asked, cursor });
      items.push(...page.items);
      cursor = page.next;
    } while (cursor !== null);
    if (text === undefined) return items;
    // A track whose read the text did not find (a list asked with it) shows its best read, as without one.
    const missing = objects.filter((id) => !items.some((item) => item.objectId === id));
    return missing.length === 0 ? items : [...items, ...(await this.allOf(missing, undefined))];
  }

  private send() {
    this.queued = false;
    const waiting = this.waiting;
    this.waiting = new Map();
    const texts = new Set([...waiting.values()].map((one) => one.text));
    for (const text of texts) {
      const keys = [...waiting.keys()].filter((key) => waiting.get(key)?.text === text);
      for (let at = 0; at < keys.length; at += ASK_AT_MOST) {
        const some = keys.slice(at, at + ASK_AT_MOST);
        const ids = some.map((key) => waiting.get(key)?.objectId ?? '');
        this.allOf(ids, text).then(
          (items) => {
            for (const key of some) {
              // Answered: the next mount asks again, so a read made since (or a list changed) shows.
              this.known.delete(key);
              const one = waiting.get(key);
              const read = items.find((item) => item.objectId === one?.objectId) ?? null;
              for (const ask of one?.asks ?? []) ask.resolve(read);
            }
          },
          (error: unknown) => {
            for (const key of some) {
              // A failed ask is asked again next time.
              this.known.delete(key);
              for (const ask of waiting.get(key)?.asks ?? []) ask.reject(error);
            }
          },
        );
      }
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
export function useReadOf(
  objectId: string | null,
  text?: string,
): {
  read: PlateRead | null | undefined;
  reload: () => void;
} {
  const api = useApi();
  const [round, setRound] = useState(0);
  const [found, setFound] = useState<{ key: string; read: PlateRead | null } | null>(null);
  const key = `${text ?? ''}|${objectId ?? ''}|${String(round)}`;
  useEffect(() => {
    if (objectId === null) return;
    let alive = true;
    readsOf(api)
      .of(objectId, text)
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
  }, [api, objectId, text, key]);
  return {
    read: objectId === null ? null : found?.key === key ? found.read : undefined,
    reload: () => {
      if (objectId !== null) readsOf(api).forget(objectId, text);
      setRound((was) => was + 1);
    },
  };
}
