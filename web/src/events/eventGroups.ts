import type { EventClass, EventKind } from '../api/types';

/*
 * Where an event comes from, as the person reads it: the groups of the Search and Logs filters,
 * and the tag a result carries. A group is a source of events, so a kind's label never needs to
 * say where it comes from:
 *
 * - Camera: what the camera saw or felt (its alarms and its analytics): Motion, Tamper, Person.
 * - Camera status: what the camera reports about itself: Restart, Processor load, SD card problem.
 * - Server: what this server reports: Camera offline, Storage problem.
 *
 * The camera's two wire sources (its alarms, Profile T, and its analytics, Profile M) are one
 * group here but stay two in the data: a filter's leaf is always one source and one kind, and the
 * timeline still draws them outlined and filled. Sources that come later (the server's own motion
 * and analytics, audio) are groups of their own, after these; a source is never folded into
 * another one's group.
 */

export const CAMERA_GROUP = 'camera';
export const CAMERA_STATUS_GROUP = 'camera-status';
export const SERVER_GROUP = 'server';

const CAMERA_SOURCES: readonly string[] = ['onvif_profile_t', 'onvif_profile_m'];

const GROUP_WORDS: Readonly<Record<string, string>> = {
  [CAMERA_GROUP]: 'Camera',
  [CAMERA_STATUS_GROUP]: 'Camera status',
  [SERVER_GROUP]: 'Server',
};

/** The order of the groups; a source this build does not know follows them, as a group of its own. */
const GROUP_ORDER: readonly string[] = [CAMERA_GROUP, CAMERA_STATUS_GROUP, SERVER_GROUP];

/**
 * The class of a kind the server has not classed for us (an address names it, or the server could
 * not list its kinds): the server's own kinds are status, a camera's own vendor topic is status
 * until the server says otherwise, and every kind this app names is an alarm. The server's class,
 * from `events/kinds`, always wins (`classesOf`).
 */
export function fallbackClass(source: string, kind: string): EventClass {
  if (source === 'system') return 'status';
  return kind.startsWith('vendor.') ? 'status' : 'alarm';
}

/** The classes the server gave, by `<source>.<kind>`. */
export function classesOf(kinds: readonly EventKind[]): ReadonlyMap<string, EventClass> {
  return new Map(kinds.map((kind) => [`${kind.source}.${kind.kind}`, kind.class]));
}

/** The class of a kind: the server's, else the fallback. */
export function classOf(
  classes: ReadonlyMap<string, EventClass>,
  source: string,
  kind: string,
): EventClass {
  return classes.get(`${source}.${kind}`) ?? fallbackClass(source, kind);
}

/** The group of a kind under its source. */
export function groupOf(source: string, eventClass: EventClass): string {
  if (source === 'system') return SERVER_GROUP;
  if (CAMERA_SOURCES.includes(source)) {
    return eventClass === 'status' ? CAMERA_STATUS_GROUP : CAMERA_GROUP;
  }
  return `source:${source}`;
}

/** "Some_source" as "Some source". */
function plain(name: string): string {
  const words = name.replaceAll('_', ' ').trim();
  return words === '' ? name : words.charAt(0).toUpperCase() + words.slice(1);
}

/** "Camera", "Camera status", "Server"; a later source in its own words. */
export function groupWords(group: string): string {
  return GROUP_WORDS[group] ?? plain(group.replace(/^source:/, ''));
}

/** Sorts groups into their order: Camera, Camera status, Server, then others by name. */
export function compareGroups(a: string, b: string): number {
  const rank = (group: string) => {
    const at = GROUP_ORDER.indexOf(group);
    return at < 0 ? GROUP_ORDER.length : at;
  };
  return rank(a) - rank(b) || a.localeCompare(b);
}

/** Camera status is folded until opened: it is telemetry, looked for rarely. */
export function groupStartsOpen(group: string): boolean {
  return group !== CAMERA_STATUS_GROUP;
}

/**
 * The tag a result carries after its kind: nothing for the camera's alarms (the camera's name is
 * already on the result), "Camera status" or "Server" otherwise.
 */
export function groupTag(group: string): string | null {
  return group === CAMERA_GROUP ? null : groupWords(group);
}
