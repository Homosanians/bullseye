import { useCallback, useEffect, useState } from 'react';
import type { ApiClient } from '../../api/client';
import { useApi } from '../../api/context';
import type { SmartSearchVocabularyEntry } from '../../api/types';

/*
 * What Smart search can tell apart (`GET smart-search/vocabulary`, 1g D5): the attributes and their
 * values as the box ships them, trimmed to what its model reads. Read once per client and shared by
 * every card; a failed read is asked again on Try again or the next card.
 */

interface Read {
  items: readonly SmartSearchVocabularyEntry[] | null;
  failed: boolean;
}

const reads = new WeakMap<ApiClient, Promise<readonly SmartSearchVocabularyEntry[]>>();

function readOnce(api: ApiClient): Promise<readonly SmartSearchVocabularyEntry[]> {
  let read = reads.get(api);
  if (!read) {
    read = api.getSmartSearchVocabulary().then((answer) => answer.items);
    read.catch(() => {
      reads.delete(api);
    });
    reads.set(api, read);
  }
  return read;
}

/** The vocabulary, null while it is read; `failed` when it could not be, with `retry`. */
export function useVocabulary(): Read & { retry: () => void } {
  const api = useApi();
  const [read, setRead] = useState<Read>({ items: null, failed: false });
  const [round, setRound] = useState(0);
  useEffect(() => {
    let live = true;
    readOnce(api).then(
      (items) => {
        if (live) setRead({ items, failed: false });
      },
      () => {
        if (live) setRead({ items: null, failed: true });
      },
    );
    return () => {
      live = false;
    };
  }, [api, round]);
  const retry = useCallback(() => {
    setRead({ items: null, failed: false });
    setRound((n) => n + 1);
  }, []);
  return { ...read, retry };
}
