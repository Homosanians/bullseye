import { useEffect, useState } from 'react';
import type { ApiClient } from '../../api/client';
import { useApi } from '../../api/context';
import type { FaceSighting } from '../../api/types';

/** The tracks one `sightings?object=` asks for: the box's page, so one answer holds them all. */
const ASK_AT_MOST = 50;

interface Waiting {
  resolve: (sighting: FaceSighting | null) => void;
  reject: (error: unknown) => void;
}

/**
 * The face of each track a page of results or feed rows shows, asked in one request per page
 * (`GET faces/sightings?object=…`, 1h Task 13), not one per row: the ids asked in one render are
 * gathered and sent together after it. Only the asks on their way are shared; an answer is not
 * kept, so a row drawn again asks again (a person renamed or added to a list shows).
 */
class SightingsOfTracks {
  private readonly known = new Map<string, Promise<FaceSighting | null>>();
  private waiting = new Map<string, Waiting[]>();
  private queued = false;

  constructor(private readonly api: ApiClient) {}

  of(objectId: string): Promise<FaceSighting | null> {
    const known = this.known.get(objectId);
    if (known) return known;
    const asked = new Promise<FaceSighting | null>((resolve, reject) => {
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

  private send() {
    this.queued = false;
    const waiting = this.waiting;
    this.waiting = new Map();
    const ids = [...waiting.keys()];
    for (let at = 0; at < ids.length; at += ASK_AT_MOST) {
      const some = ids.slice(at, at + ASK_AT_MOST);
      this.api.listFaceSightings({ objects: some }).then(
        (page) => {
          for (const id of some) {
            this.known.delete(id);
            const sighting = page.items.find((item) => item.objectId === id) ?? null;
            for (const ask of waiting.get(id) ?? []) ask.resolve(sighting);
          }
        },
        (error: unknown) => {
          for (const id of some) {
            this.known.delete(id);
            for (const ask of waiting.get(id) ?? []) ask.reject(error);
          }
        },
      );
    }
  }
}

const byClient = new WeakMap<ApiClient, SightingsOfTracks>();

function sightingsOf(api: ApiClient): SightingsOfTracks {
  let found = byClient.get(api);
  if (!found) {
    found = new SightingsOfTracks(api);
    byClient.set(api, found);
  }
  return found;
}

/**
 * The face of a track: undefined while it is asked, null when it has none the user may see (or
 * the ask failed: a row without its face is still a row). `reload` asks it again.
 */
export function useSightingOf(objectId: string | null): {
  sighting: FaceSighting | null | undefined;
  reload: () => void;
} {
  const api = useApi();
  const [round, setRound] = useState(0);
  const [found, setFound] = useState<{ key: string; sighting: FaceSighting | null } | null>(null);
  const key = `${objectId ?? ''}|${String(round)}`;
  useEffect(() => {
    if (objectId === null) return;
    let alive = true;
    sightingsOf(api)
      .of(objectId)
      .then(
        (sighting) => {
          if (alive) setFound({ key, sighting });
        },
        () => {
          if (alive) setFound({ key, sighting: null });
        },
      );
    return () => {
      alive = false;
    };
  }, [api, objectId, key]);
  return {
    sighting: objectId === null ? null : found?.key === key ? found.sighting : undefined,
    reload: () => {
      setRound((was) => was + 1);
    },
  };
}
