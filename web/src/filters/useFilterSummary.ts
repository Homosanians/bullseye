import { useEffect, useState } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import type { FilterSummary } from '../api/types';
import type { Filters } from './useFilters';

/** A busy box's wait when it names none. */
const BUSY_WAIT_S = 5;

/**
 * The list's summary (E2 review; `GET filters/summary`): each listed filter's rules, whether it
 * notifies me, and its count in the last 24 h, in one read, read again when the list changes.
 * Empty while unread or when it cannot be read (the rows then say nothing more).
 */
export function useFilterSummary(filters: Filters): ReadonlyMap<string, FilterSummary> {
  const api = useApi();
  const [summary, setSummary] = useState<ReadonlyMap<string, FilterSummary>>(new Map());
  const key = `${filters.filters.map((filter) => `${filter.id}@${String(filter.revision)}`).join(',')}|${filters.places
    .map((place) => `${place.filterId}${place.hidden ? '-' : ''}`)
    .join(',')}`;
  useEffect(() => {
    if (!filters.loaded || filters.failed) return;
    let live = true;
    let retry: ReturnType<typeof setTimeout> | undefined;
    // A busy box (429: the summary shares the previews' slots) is asked again after its
    // Retry-After, as the preview is (useFilterPreview).
    const ask = () => {
      api.getFilterSummary().then(
        (rows) => {
          if (live) setSummary(new Map(rows.map((row) => [row.filterId, row])));
        },
        (failure: unknown) => {
          if (!live || !(failure instanceof ApiError) || failure.status !== 429) return;
          retry = setTimeout(ask, (failure.retryAfterSeconds ?? BUSY_WAIT_S) * 1000);
        },
      );
    };
    ask();
    return () => {
      live = false;
      if (retry !== undefined) clearTimeout(retry);
    };
  }, [api, filters.loaded, filters.failed, key]);
  return summary;
}
