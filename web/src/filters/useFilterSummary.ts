import { useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { FilterSummary } from '../api/types';
import type { Filters } from './useFilters';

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
    api.getFilterSummary().then(
      (rows) => {
        if (live) setSummary(new Map(rows.map((row) => [row.filterId, row])));
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, filters.loaded, filters.failed, key]);
  return summary;
}

/** The quiet badges a row shows, only where a rule differs from the default. */
export function badgesOf(summary: FilterSummary | undefined, now = Date.now()): string[] {
  if (!summary) return [];
  const badges: string[] = [];
  for (const rule of summary.rules) {
    const offUntil = rule.offUntil === null ? null : Date.parse(rule.offUntil);
    if (!rule.on && offUntil !== null && offUntil > now) {
      const at = new Date(offUntil);
      badges.push(
        `Off until ${String(at.getHours()).padStart(2, '0')}:${String(at.getMinutes()).padStart(2, '0')}`,
      );
      continue;
    }
    if (!rule.on) continue;
    if (rule.kind === 'priority' && rule.params?.level === 'urgent') badges.push('Urgent');
    if (rule.kind === 'keep_footage') badges.push('Keeps footage');
  }
  return [...new Set(badges)];
}
