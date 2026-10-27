/*
 * The paths of the event-recording family, `events.record.<source>.<kind>`, read by the shape the
 * server reads them by (`EventRecordPaths` in the control domain): one of the camera's two sources,
 * a dot, and a kind of the topic map's shape. The source never holds a dot; the kind may
 * (`vendor.RuleEngine/FieldDetector`). Every reader of these paths in the app and the mock uses
 * this file. The server also refuses a camera's status reports, which are always recorded; that
 * needs the class of a kind, which the app takes from the server and the mock from `mockClassOf`.
 */

export const EVENT_RECORD_PREFIX = 'events.record.';

/** The sources whose event types can be switched off: the camera's own two. */
export const EVENT_RECORD_SOURCES: readonly string[] = ['onvif_profile_t', 'onvif_profile_m'];

/** The longest kind a path may name. */
const MAX_KIND_LENGTH = 100;

const KIND = /^[A-Za-z0-9/_.-]+$/;

/** The source and kind a path names, or null when it is not a path the server takes. */
export function parseEventRecordPath(path: string): { source: string; kind: string } | null {
  if (!path.startsWith(EVENT_RECORD_PREFIX)) return null;
  const rest = path.slice(EVENT_RECORD_PREFIX.length);
  const dot = rest.indexOf('.');
  if (dot <= 0) return null;
  const source = rest.slice(0, dot);
  const kind = rest.slice(dot + 1);
  if (!EVENT_RECORD_SOURCES.includes(source)) return null;
  if (kind.length === 0 || kind.length > MAX_KIND_LENGTH || !KIND.test(kind)) return null;
  return { source, kind };
}

/** True for a path of the family that the server takes. */
export const isEventRecordPath = (path: string) => parseEventRecordPath(path) !== null;

/** The path of one source and kind. */
export const eventRecordPath = (source: string, kind: string) =>
  `${EVENT_RECORD_PREFIX}${source}.${kind}`;
