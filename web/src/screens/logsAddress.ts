/*
 * The log's filters in the address, so that a view can be sent to another admin:
 * `#/logs?source=onvif_profile_m&kind=onvif_profile_m.person&camera=front-gate`. A kind is written
 * under its source (`<source>.<kind>`, as a notification trigger is), because a kind is only ever
 * chosen under its own source. The filters are held in the page's state as `source|kind` keys.
 */

export interface AddressFilters {
  sources: readonly string[];
  /** `source|kind` keys. */
  kinds: readonly string[];
  cameras: readonly string[];
}

/** What the path after `logs/` holds: `?source=…&kind=…&camera=…`. */
export function readAddress(path: string): AddressFilters {
  const at = path.indexOf('?');
  const query = new URLSearchParams(at < 0 ? '' : path.slice(at + 1));
  const kinds: string[] = [];
  for (const written of query.getAll('kind')) {
    const dot = written.indexOf('.');
    if (dot > 0 && dot < written.length - 1) {
      kinds.push(`${written.slice(0, dot)}|${written.slice(dot + 1)}`);
    }
  }
  const unique = (list: string[]) => [...new Set(list.filter((value) => value !== ''))];
  return {
    sources: unique(query.getAll('source')),
    kinds: unique(kinds),
    cameras: unique(query.getAll('camera')),
  };
}

/** The hash for a tab with its filters; the audit tab holds the cameras only. */
export function writeAddress(tab: 'events' | 'audit', filters: AddressFilters): string {
  const query = new URLSearchParams();
  if (tab === 'events') {
    for (const source of filters.sources) query.append('source', source);
    for (const key of filters.kinds) {
      const bar = key.indexOf('|');
      if (bar > 0) query.append('kind', `${key.slice(0, bar)}.${key.slice(bar + 1)}`);
    }
  }
  for (const camera of filters.cameras) query.append('camera', camera);
  const text = query.toString();
  return `#/logs${tab === 'audit' ? '/audit' : ''}${text === '' ? '' : `?${text}`}`;
}
