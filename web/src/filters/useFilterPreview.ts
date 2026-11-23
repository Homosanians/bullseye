import { useEffect, useState } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import type { FilterConditions, FilterPreview } from '../api/types';

/** The pause after the last change before the draft's preview is asked. */
export const PREVIEW_WAIT_MS = 500;
/** A busy box's wait when it names none. */
const BUSY_WAIT_S = 5;

export type PreviewState =
  | { status: 'idle' }
  | { status: 'loading'; last: FilterPreview | null }
  | { status: 'ready'; preview: FilterPreview }
  /** 429: two previews are running already; asked again by itself after `retryInS`. */
  | { status: 'busy'; retryInS: number; last: FilterPreview | null }
  | { status: 'failed' };

/**
 * "Would have matched N times in the last 24 h": the saved filter's own preview
 * (`GET filters/{id}/preview`) while the draft is what is saved, else the draft's
 * (`POST filters/preview`), asked a moment after the last change. A busy box (429) is waited on
 * calmly, as long as it asks, and the last count stays shown meanwhile.
 */
export function useFilterPreview(
  /** The saved filter whose preview to read while `draft` is null. */
  savedId: string | null,
  /** The conditions not saved, or null when the editor holds what is saved. */
  draft: FilterConditions | null,
  enabled: boolean,
): PreviewState {
  const api = useApi();
  const key = draft === null ? `saved:${savedId ?? ''}` : `draft:${JSON.stringify(draft)}`;
  const [state, setState] = useState<{ key: string; value: PreviewState }>({
    key: '',
    value: { status: 'idle' },
  });
  const [attempt, setAttempt] = useState(0);
  const asking = enabled && (draft !== null || savedId !== null);

  useEffect(() => {
    if (!asking) return;
    let live = true;
    let retry: ReturnType<typeof setTimeout> | undefined;
    const last = (value: PreviewState) =>
      value.status === 'ready'
        ? value.preview
        : value.status === 'loading' || value.status === 'busy'
          ? value.last
          : null;
    // A draft no longer wanted is aborted: its statement stops and the box's preview slot is free.
    const abort = new AbortController();
    const ask = () =>
      (draft === null
        ? api.previewFilter(savedId ?? '', abort.signal)
        : api.previewFilterDraft(draft, abort.signal)
      ).then(
        (preview) => {
          if (live) setState({ key, value: { status: 'ready', preview } });
        },
        (failure: unknown) => {
          if (!live) return;
          if (failure instanceof ApiError && failure.status === 429) {
            const wait = failure.retryAfterSeconds ?? BUSY_WAIT_S;
            setState((was) => ({
              key,
              value: { status: 'busy', retryInS: wait, last: last(was.value) },
            }));
            retry = setTimeout(() => {
              setAttempt((n) => n + 1);
            }, wait * 1000);
            return;
          }
          setState({ key, value: { status: 'failed' } });
        },
      );
    const timer = setTimeout(() => void ask(), draft === null ? 0 : PREVIEW_WAIT_MS);
    return () => {
      live = false;
      abort.abort();
      clearTimeout(timer);
      if (retry !== undefined) clearTimeout(retry);
    };
    // `key` stands for `draft` and `savedId`.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, key, asking, attempt]);

  if (!asking) return { status: 'idle' };
  if (state.key === key) return state.value;
  // A new draft: the last count stays shown while the new one is asked.
  const shown = state.value;
  return {
    status: 'loading',
    last:
      shown.status === 'ready'
        ? shown.preview
        : shown.status === 'loading' || shown.status === 'busy'
          ? shown.last
          : null,
  };
}

/**
 * The preview in words: "Would have matched 12 times in the last 24 h". While it counts, the last
 * count stays and the strip is `aria-busy`; the first count says nothing (README rule 24).
 */
export function previewWords(state: PreviewState): string {
  const words = (preview: FilterPreview) => {
    if (preview.count === 0 && !preview.capped) return 'No matches in the last 24 h';
    const n = `${preview.count.toLocaleString('en-US')}${preview.capped ? '+' : ''}`;
    const times = preview.count === 1 && !preview.capped ? 'once' : `${n} times`;
    return `Would have matched ${times} in the last 24 h`;
  };
  switch (state.status) {
    case 'idle':
      return '';
    case 'loading':
      return state.last === null ? '' : words(state.last);
    case 'ready':
      return words(state.preview);
    case 'busy':
      return `Bullseye is counting other previews; trying again in ${String(state.retryInS)} s.`;
    case 'failed':
      return 'The preview could not be counted.';
  }
}
