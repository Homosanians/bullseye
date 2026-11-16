import { useCallback, useEffect, useState } from 'react';
import type { ApiClient } from '../../api/client';
import { useApi } from '../../api/context';
import type { SmartSearchVocabulary, SmartSearchVocabularyEntry } from '../../api/types';

/*
 * What Smart search can tell apart (`GET smart-search/vocabulary`, 1g D5): the attributes and their
 * values as the box ships them, trimmed to what its model reads, and the probability from which an
 * attribute reads strong (D13), which the box alone decides. Read once per client and shared by
 * every card; a failed read is asked again on Try again or the next card.
 */

interface Read {
  items: readonly SmartSearchVocabularyEntry[] | null;
  /** What Strong asks as an appearance's least confidence; null until read. */
  attributeStrong: number | null;
  failed: boolean;
}

const reads = new WeakMap<ApiClient, Promise<SmartSearchVocabulary>>();

/** The last strong probability the box said, for the words of a filter's line; null before any read. */
let lastStrong: number | null = null;
export const knownStrong = (): number | null => lastStrong;

function readOnce(api: ApiClient): Promise<SmartSearchVocabulary> {
  let read = reads.get(api);
  if (!read) {
    read = api.getSmartSearchVocabulary().then((answer) => {
      lastStrong = answer.attributeStrong;
      return answer;
    });
    read.catch(() => {
      reads.delete(api);
    });
    reads.set(api, read);
  }
  return read;
}

const LOADING: Read = { items: null, attributeStrong: null, failed: false };

/** The vocabulary, null while it is read; `failed` when it could not be, with `retry`. */
export function useVocabulary(): Read & { retry: () => void } {
  const api = useApi();
  const [read, setRead] = useState<Read>(LOADING);
  const [round, setRound] = useState(0);
  useEffect(() => {
    let live = true;
    readOnce(api).then(
      (answer) => {
        if (live)
          setRead({ items: answer.items, attributeStrong: answer.attributeStrong, failed: false });
      },
      () => {
        if (live) setRead({ ...LOADING, failed: true });
      },
    );
    return () => {
      live = false;
    };
  }, [api, round]);
  const retry = useCallback(() => {
    setRead(LOADING);
    setRound((n) => n + 1);
  }, []);
  return { ...read, retry };
}
