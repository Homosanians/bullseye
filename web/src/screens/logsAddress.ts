import { CAMERA_GROUP, CAMERA_STATUS_GROUP, SERVER_GROUP } from '../events/eventWords';

/*
 * The log's filters in the address, so that a view can be sent to another admin:
 * `#/logs?group=camera&kind=onvif_profile_m.person&camera=gate`. The Source filter is by group
 * (Camera, Camera status, Server: `eventWords`); an older address's `source=` is read as the
 * groups that source is in. A kind is written
 * under its source (`<source>.<kind>`, as a notification trigger is), because a kind is only ever
 * chosen under its own source. The filters are held in the page's state as `source|kind` keys.
 * An empty `camera=` is every camera cleared, and an empty `group=` every event type cleared:
 * nothing is listed (ticked = shown). No `group=`, `kind=` or `source=` is every type. The audit
 * tab's `user=` is the id of the one user whose actions are listed; none is anyone's.
 */

export interface AddressFilters {
  /** Groups (`camera`, `camera-status`, `server`, `source:<name>`). */
  groups: readonly string[];
  /** `source|kind` keys. */
  kinds: readonly string[];
  cameras: readonly string[];
  /** Every camera was cleared (an empty `camera=`): nothing is listed until one is ticked again. */
  noCameras: boolean;
  /** Every event type was cleared (an empty `group=`): nothing is listed until one is ticked again. */
  noTypes: boolean;
  /** The audit tab's user, by id; empty is anyone. */
  actor: string;
}

/** The groups an older address's whole source is in. */
function groupsOfSource(source: string): string[] {
  if (source === 'system') return [SERVER_GROUP];
  if (source === 'onvif_profile_t') return [CAMERA_GROUP, CAMERA_STATUS_GROUP];
  if (source === 'onvif_profile_m') return [CAMERA_GROUP];
  return source === '' ? [] : [`source:${source}`];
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
    // An older `source=` only narrowed its kinds when kinds were named: then the kinds say it all.
    groups: unique([
      ...query.getAll('group'),
      ...(kinds.length > 0 ? [] : query.getAll('source').flatMap(groupsOfSource)),
    ]),
    kinds: unique(kinds),
    cameras: unique(query.getAll('camera')),
    // An empty `camera=` is every camera cleared; it cannot be a camera's id.
    noCameras: query.has('camera') && unique(query.getAll('camera')).length === 0,
    // An empty `group=` is every type cleared; it cannot be a group.
    noTypes:
      query.has('group') &&
      unique([...query.getAll('group'), ...query.getAll('kind')]).length === 0,
    actor: query.get('user') ?? '',
  };
}

/** The hash for a tab with its filters; the audit tab holds the cameras and the user only. */
export function writeAddress(tab: 'events' | 'audit', filters: AddressFilters): string {
  const query = new URLSearchParams();
  if (tab === 'events') {
    for (const group of filters.groups) query.append('group', group);
    for (const key of filters.kinds) {
      const bar = key.indexOf('|');
      if (bar > 0) query.append('kind', `${key.slice(0, bar)}.${key.slice(bar + 1)}`);
    }
    if (filters.noTypes && filters.groups.length + filters.kinds.length === 0)
      query.append('group', '');
  }
  for (const camera of filters.cameras) query.append('camera', camera);
  if (filters.noCameras && filters.cameras.length === 0) query.append('camera', '');
  if (tab === 'audit' && filters.actor !== '') query.append('user', filters.actor);
  const text = query.toString();
  return `#/logs${tab === 'audit' ? '/audit' : ''}${text === '' ? '' : `?${text}`}`;
}
