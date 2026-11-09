import { DETECTOR_LABELS } from './types';

/*
 * The paths of the event-recording family, `events.record.<source>.<kind>`, read by the shape the
 * server reads them by (`EventRecordPaths` in the control domain): one of the camera's two sources,
 * a dot, and a kind of the topic map's shape; or Bullseye's own motion (`server_motion.motion`) or a
 * label of its detector or a kind its modules' reads make (`server_analytics.<label>`), every
 * detection being a switch.
 * The source never holds a dot; the kind may (`vendor.RuleEngine/FieldDetector`). Every reader of these paths in the app and the mock uses
 * this file. The server also refuses a camera's status reports, which are always recorded; that
 * needs the class of a kind, which the app takes from the server and the mock from `mockClassOf`.
 */

export const EVENT_RECORD_PREFIX = 'events.record.';

/** The camera's own two sources. */
export const CAMERA_RECORD_SOURCES: readonly string[] = ['onvif_profile_t', 'onvif_profile_m'];

/** Bullseye's own motion: one kind, `motion`. */
export const SERVER_MOTION = 'server_motion';

/** Bullseye's own detector: one kind per label. */
export const SERVER_ANALYTICS = 'server_analytics';

/** What a module's manifest says of the events its tier-2 work makes. */
interface Tier2Manifest {
  tier2?: { event?: string };
}

/**
 * The kinds of Bullseye's detections that its modules' reads make (1f D11), each a switch like a
 * label: the kind of each module manifest's `tier2.event` of Bullseye's detections, read from the
 * manifests, as `EventRecordPaths.ModuleKinds` reads them on the server.
 */
export function moduleEventKinds(manifests: readonly Tier2Manifest[]): readonly string[] {
  const prefix = `${SERVER_ANALYTICS}.`;
  return [
    ...new Set(
      manifests
        .map((manifest) => manifest.tier2?.event)
        .filter((event): event is string => event?.startsWith(prefix) === true)
        .map((event) => event.slice(prefix.length)),
    ),
  ].sort();
}

export const MODULE_EVENT_KINDS: readonly string[] = moduleEventKinds(
  Object.values(
    import.meta.glob<Tier2Manifest>('../modules/*/manifest.json', {
      eager: true,
      import: 'default',
    }),
  ),
);

/** The sources whose event types can be switched off: the camera's own two and Bullseye's two. */
export const EVENT_RECORD_SOURCES: readonly string[] = [
  ...CAMERA_RECORD_SOURCES,
  SERVER_MOTION,
  SERVER_ANALYTICS,
];

/** Bullseye's motion, which starts off where the detector is on (`eventRecordDefault`). */
export const SERVER_MOTION_PATH = `events.record.${SERVER_MOTION}.motion`;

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
  if (source === SERVER_MOTION && kind !== 'motion') return null;
  if (
    source === SERVER_ANALYTICS &&
    !MODULE_EVENT_KINDS.includes(kind) &&
    !(DETECTOR_LABELS as readonly string[]).includes(kind)
  ) {
    return null;
  }
  return { source, kind };
}

/** True for a path of the family that the server takes. */
export const isEventRecordPath = (path: string) => parseEventRecordPath(path) !== null;

/** The path of one source and kind. */
export const eventRecordPath = (source: string, kind: string) =>
  `${EVENT_RECORD_PREFIX}${source}.${kind}`;

/*
 * The types whose Detect starts off until a layer switches it on (`DetectOffByDefault` in the
 * control domain): input signal, and a vendor kind (`vendor.` and its topic)
 * whose topic is image too dark, scene change or object count, or under one, compared without
 * case. Every other type starts on. A stored value, global or per camera, wins both ways.
 */

/** The named kinds that start off: a wired input. */
export const DETECT_OFF_KINDS: readonly string[] = ['io_input'];

/** The topic branches whose vendor kinds start off. */
export const DETECT_OFF_VENDOR_TOPICS: readonly string[] = [
  'VideoSource/ImageTooDark',
  'VideoSource/GlobalSceneChange',
  'RuleEngine/CountAggregation',
];

const VENDOR_PREFIX = 'vendor.';

/** True when a topic is the branch or under it, compared without case. */
function isUnder(topic: string, branch: string): boolean {
  const lower = topic.toLowerCase();
  const head = branch.toLowerCase();
  return lower.startsWith(head) && (lower.length === head.length || lower[head.length] === '/');
}

/** True for a camera source and kind whose Detect is off when no layer sets it. */
export function detectOffByDefault(source: string, kind: string): boolean {
  if (!CAMERA_RECORD_SOURCES.includes(source)) return false;
  if (DETECT_OFF_KINDS.includes(kind)) return true;
  if (!kind.startsWith(VENDOR_PREFIX)) return false;
  const topic = kind.slice(VENDOR_PREFIX.length);
  return DETECT_OFF_VENDOR_TOPICS.some((branch) => isUnder(topic, branch));
}

/**
 * Detect of a path when no layer sets it: on, except the types above, and Bullseye's motion, which
 * starts off everywhere and still wakes the detector.
 */
export function eventRecordDefault(path: string): boolean {
  // Bullseye's motion events start off everywhere; its motion still wakes the detector.
  if (path === SERVER_MOTION_PATH) return false;
  const pair = parseEventRecordPath(path);
  return pair === null || !detectOffByDefault(pair.source, pair.kind);
}
