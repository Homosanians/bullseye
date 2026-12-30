import type { EventClass, EventKind } from '../api/types';
import { english } from '../i18n/generated/english';

/*
 * The one place where events are put into words: the groups a kind is shown under, the kinds
 * themselves, and the few words about the camera's two wire sources. Search, Logs, the timeline,
 * the notification matrix and the settings all read from here, so a kind or a group is named the
 * same everywhere.
 *
 * A group is where an event comes from, as a person reads it, so a kind's label never needs to
 * say where it comes from:
 *
 * - Camera: what the camera saw or felt (its alarms and its analytics): Motion, Tamper, Person.
 * - Camera status: what the camera reports about itself: Restart, CPU usage, SD card failure.
 * - Server: what this server reports: Camera offline, Storage problem.
 *
 * Camera status and Server are diagnostics: Logs and the alerts show them, Search and the timeline
 * never do. Search shows detections only, one group per source (`detectionGroupOf`): Camera
 * alarms, Camera analytics, and Bullseye's own detections.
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

export const CAMERA_SOURCES: readonly string[] = ['onvif_profile_t', 'onvif_profile_m'];

const GROUP_WORDS: Readonly<Record<string, string>> = {
  [CAMERA_GROUP]: 'Camera',
  [CAMERA_STATUS_GROUP]: 'Camera status',
  [SERVER_GROUP]: 'Server',
  // Later sources, named already so that they read the same when they come.
  'source:server_motion': 'Bullseye motion',
  'source:server_analytics': 'Bullseye detections',
};

/** The order of the groups; a source this build does not know follows them, as a group of its own. */
const GROUP_ORDER: readonly string[] = [CAMERA_GROUP, CAMERA_STATUS_GROUP, SERVER_GROUP];

/**
 * Where a setting or a legend has to tell the camera's two wire sources apart (how much of the
 * camera counts, how a mark is drawn), these are the words: a part of the Camera group.
 */
const CAMERA_PART_WORDS: Readonly<Record<string, string>> = {
  onvif_profile_t: 'Alarms',
  onvif_profile_m: 'Analytics',
};

/** How a mark of each drawn source is drawn, for a legend. */
const SOURCE_DRAWN: Readonly<Record<string, string>> = {
  onvif_profile_t: 'Outlined: alarms',
  onvif_profile_m: 'Filled: analytics',
  server_analytics: 'Tinted: Bullseye detections',
};

// ---------- Detections (Search) ----------

/**
 * True for a detection, the only thing Search shows: not the server's own events, and not a
 * camera's status report as the server classed it (a kind it has not classed stays, so that an
 * alarm is never hidden by being new; the server drops it if it is status). The server's rule is
 * `EventClasses.IsSearched`.
 */
export function isDetection(
  classes: ReadonlyMap<string, EventClass>,
  source: string,
  kind: string,
): boolean {
  if (source === 'system') return false;
  return !(CAMERA_SOURCES.includes(source) && classes.get(`${source}.${kind}`) === 'status');
}

/** The Search group of a detection: its source, never pooled with another (`source:<name>` for a later one). */
export function detectionGroupOf(source: string): string {
  return CAMERA_SOURCES.includes(source) ? source : `source:${source}`;
}

/** "Camera alarms", "Camera analytics", "Bullseye detections". */
export function detectionGroupWords(group: string): string {
  if (CAMERA_SOURCES.includes(group)) {
    return `${GROUP_WORDS[CAMERA_GROUP] ?? 'Camera'} ${cameraPartWords(group).toLowerCase()}`;
  }
  return groupWords(group);
}

/** Sorts Search groups: the camera's alarms, its analytics, then later sources by name. */
export function compareDetectionGroups(a: string, b: string): number {
  const rank = (group: string) => {
    const at = CAMERA_SOURCES.indexOf(group);
    return at < 0 ? CAMERA_SOURCES.length : at;
  };
  return rank(a) - rank(b) || a.localeCompare(b);
}

// ---------- Classes ----------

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

/** True for a camera's own status report: kept and shown in Logs, but never an alarm, never searched and never drawn. */
export function isCameraStatus(
  classes: ReadonlyMap<string, EventClass>,
  source: string,
  kind: string,
): boolean {
  return CAMERA_SOURCES.includes(source) && classOf(classes, source, kind) === 'status';
}

// ---------- Groups ----------

/** The group of a kind under its source. */
export function groupOf(source: string, eventClass: EventClass): string {
  if (source === 'system') return SERVER_GROUP;
  if (CAMERA_SOURCES.includes(source)) {
    return eventClass === 'status' ? CAMERA_STATUS_GROUP : CAMERA_GROUP;
  }
  return `source:${source}`;
}

/** The group of an event, with the classes the server gave. */
export function groupOfKind(
  classes: ReadonlyMap<string, EventClass>,
  source: string,
  kind: string,
): string {
  return groupOf(source, classOf(classes, source, kind));
}

/** "Camera", "Camera status", "Server"; a later source in its own words. */
export function groupWords(group: string): string {
  return GROUP_WORDS[group] ?? plainWords(group.replace(/^source:/, ''));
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

/** The words of a wire source as a whole: "Camera" for either of the camera's, "Server" for the server's own. */
export function sourceWords(source: string): string {
  if (CAMERA_SOURCES.includes(source)) return groupWords(CAMERA_GROUP);
  return groupWords(source === 'system' ? SERVER_GROUP : `source:${source}`);
}

/** "Alarms" or "Analytics": the part of the Camera group a wire source is, where the two must be told apart. */
export function cameraPartWords(source: string): string {
  return CAMERA_PART_WORDS[source] ?? plainWords(source);
}

/** How the marks of a source are drawn: 'Outlined: alarms', 'Tinted: Bullseye detections'. */
export function sourceDrawn(source: string): string {
  return SOURCE_DRAWN[source] ?? plainWords(source);
}

/** How the marks of a camera source are drawn: 'Outlined: alarms'. */
export function cameraPartDrawn(source: string): string {
  return sourceDrawn(source);
}

// ---------- Kinds ----------

type TokenNoticeKey = keyof typeof english.core.accessTokens;

/**
 * An access token's notice, kept in the catalog (`core:accessTokens.*`). Read outside React, so it
 * takes the English message; the key is written whole so the catalog's checks see it used.
 */
function tokenNotice(key: `accessTokens.${TokenNoticeKey}`): string {
  return english.core.accessTokens[key.slice('accessTokens.'.length) as TokenNoticeKey];
}

const KIND_LABEL: Readonly<Record<string, string>> = {
  camera_offline: 'Camera offline',
  recorder_unreachable: 'Recorder not answering',
  bullseye_offline: 'Bullseye was down',
  storage_problem: 'Storage problem',
  camera_stream_down: 'Stream down',
  camera_stream_flapping: 'Stream keeps dropping',
  recording_degraded: 'Low quality only',
  recording_gaps: 'Recording gaps',
  cameras_down_together: 'Cameras down together',
  update_ended: 'Automatic update',
  access_token_expiring: tokenNotice('accessTokens.expiring'),
  motion: 'Motion',
  tamper: 'Tamper',
  audio_alarm: 'Audio alarm',
  io_input: 'Input signal',
  person: 'Person',
  vehicle: 'Vehicle',
  face: 'Face',
  plate: 'Number plate',
  line_cross: 'Line crossing',
  intrusion: 'Intrusion',
};

/*
 * The one table of a camera's own topics (`vendor.<topic>`, namespace prefixes dropped) that the
 * box knows: the generic topics of the topic map and the alarm branches of `EventClasses` (when a
 * camera sends one the map did not turn into a kind), and the common status topics. Short product
 * words; the group they are shown under says where they come from, so the words never do. Matched
 * on the topic without its case. A topic not here falls back to `plainWords`, the last resort.
 */
const VENDOR_TOPIC_LABEL: Readonly<Record<string, string>> = {
  // Alarms: the generic topics of the topic map, when a camera sends one unmapped. Where a
  // topic is not the same thing as the kind it maps to, it keeps words of its own.
  'ruleengine/cellmotiondetector/motion': 'Motion',
  'videosource/motionalarm': 'Motion',
  'ruleengine/tamperdetector/tamper': 'Tamper',
  'videosource/globalscenechange/imagingservice': 'Scene change',
  'audioanalytics/audio/detectedsound': 'Sound detected',
  'device/trigger/digitalinput': 'Digital input',
  'device/io/virtualport': 'Virtual input',
  'ruleengine/linedetector/crossed': 'Line crossing',
  'ruleengine/fielddetector/objectsinside': 'Intrusion',
  // Alarms: the other branches cameras send.
  'ruleengine/countaggregation/counter': 'Object count',
  'device/trigger/relay': 'Relay output',
  'videosource/signalloss': 'Video loss',
  // Status: the camera's health.
  'device/hardwarefailure/storagefailure': 'SD card failure',
  'device/hardwarefailure/fanfailure': 'Fan failure',
  'device/hardwarefailure/powersupplyfailure': 'Power supply failure',
  'device/hardwarefailure/temperaturecritical': 'Overheating',
  'device/operationmode/shutdowninitiated': 'Shutting down',
  'device/operationmode/uploadinitiated': 'Firmware update',
  'monitoring/processorusage': 'CPU usage',
  'monitoring/operatingtime/lastclocksynchronization': 'Clock synchronized',
  'monitoring/operatingtime/lastreboot': 'Restart',
  'monitoring/operatingtime/lastreset': 'Factory reset',
  'monitoring/backup/last': 'Backup',
  'monitoring/asynchronousoperationstatus': 'Operation status',
  // Status: the camera's own recording and its settings.
  'recordingconfig/jobstate': 'Recording job',
  'recordingconfig/recordingconfiguration': 'Recording settings changed',
  'recordingconfig/trackconfiguration': 'Track settings changed',
  'recordingconfig/createrecording': 'Recording created',
  'recordingconfig/deleterecording': 'Recording deleted',
  'recordingconfig/deletetrackdata': 'Recorded data deleted',
  'recordinghistory/recording/state': 'Recording state',
  'recordinghistory/track/state': 'Track state',
  'media/profilechanged': 'Stream profile changed',
  'media/configurationchanged': 'Stream settings changed',
  'configuration/profile': 'Profile settings changed',
  'configuration/videosourceconfiguration': 'Video settings changed',
  'configuration/videoencoderconfiguration': 'Encoder settings changed',
};

/** A picture condition, whichever of the camera's services reports it (`VideoSource/ImageTooDark/ImagingService`). */
const VIDEO_CONDITION_LABEL: Readonly<Record<string, string>> = {
  imagetooblurry: 'Image too blurry',
  imagetoodark: 'Image too dark',
  imagetoobright: 'Image too bright',
  globalscenechange: 'Scene change',
};

function vendorLabel(kind: string): string | undefined {
  const topic = kind.slice('vendor.'.length).toLowerCase();
  const known = VENDOR_TOPIC_LABEL[topic];
  if (known !== undefined) return known;
  const [branch, condition] = topic.split('/');
  return branch === 'videosource' && condition !== undefined
    ? VIDEO_CONDITION_LABEL[condition]
    : undefined;
}

/**
 * The last resort for a name no table knows: "vendor.RuleEngine/CellMotion" as "Cell motion",
 * "some_name" as "Some name".
 */
export function plainWords(name: string): string {
  const last =
    name
      .replace(/^vendor\./, '')
      .split(/[/.]/)
      .filter(Boolean)
      .pop() ?? name;
  const words = last
    .replaceAll('_', ' ')
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .trim()
    .toLowerCase();
  return words === '' ? name : words.charAt(0).toUpperCase() + words.slice(1);
}

/** A kind in plain words: "Motion", "Line crossing", "Processor load"; never where it comes from. */
export function kindLabel(kind: string): string {
  return (
    KIND_LABEL[kind] ??
    (kind.startsWith('vendor.') ? vendorLabel(kind) : undefined) ??
    plainWords(kind)
  );
}

/** The kinds in the order a person looks for them; the rest follow by their words. */
const KIND_ORDER = [
  'motion',
  'person',
  'vehicle',
  'face',
  'plate',
  'line_cross',
  'intrusion',
  'tamper',
  'audio_alarm',
  'io_input',
  'camera_offline',
  'camera_online',
  'recorder_unreachable',
  'bullseye_offline',
  'storage_problem',
  'camera_stream_down',
  'recording_degraded',
  'camera_stream_flapping',
  'recording_gaps',
  'cameras_down_together',
  'access_token_expiring',
];

/** Sorts kinds into that order, so that every list of kinds reads the same. */
export function compareKinds(a: { kind: string }, b: { kind: string }): number {
  const rank = (kind: string) => {
    const at = KIND_ORDER.indexOf(kind);
    return at < 0 ? KIND_ORDER.length : at;
  };
  return rank(a.kind) - rank(b.kind) || kindLabel(a.kind).localeCompare(kindLabel(b.kind));
}

/** Said after a kind's words when two sources of one group give the same ones: "Person (alarm)". */
const TWIN_WORD: Readonly<Record<string, string>> = {
  onvif_profile_t: 'alarm',
  onvif_profile_m: 'analytics',
};

/** "Cell motion detector" for `vendor.RuleEngine/CellMotionDetector/Motion`: the branch a topic sits under. */
function topicBranchWords(kind: string): string | undefined {
  const parts = kind
    .replace(/^vendor\./, '')
    .split('/')
    .filter(Boolean);
  const branch = parts.at(-2);
  return kind.startsWith('vendor.') && branch !== undefined ? plainWords(branch) : undefined;
}

/**
 * The labels of several kinds of one group, every row told apart:
 * - two sources with the same words say their source: "Person (alarm)", "Person (analytics)";
 * - two kinds of one source with the same words (a camera's own topic next to the kind it
 *   usually becomes) keep the plain words for the named kind, and the topic says its branch:
 *   "Motion" and "Motion (Cell motion detector)"; any that are still the same are numbered.
 * Keyed by `<source>.<kind>`.
 */
export function kindLabelsInGroup(
  pairs: readonly { source: string; kind: string }[],
): Map<string, string> {
  const keyOf = ({ source, kind }: { source: string; kind: string }) => `${source}.${kind}`;
  // Each kind once (a list of events names a kind many times).
  const unique = [...new Map(pairs.map((pair) => [keyOf(pair), pair])).values()];
  const labels = new Map(unique.map((pair) => [keyOf(pair), kindLabel(pair.kind)]));
  const sourcesOf = new Map<string, Set<string>>();
  for (const { source, kind } of unique) {
    const label = kindLabel(kind);
    sourcesOf.set(label, (sourcesOf.get(label) ?? new Set()).add(source));
  }
  for (const { source, kind } of unique) {
    const label = kindLabel(kind);
    if ((sourcesOf.get(label)?.size ?? 0) > 1) {
      labels.set(`${source}.${kind}`, `${label} (${TWIN_WORD[source] ?? plainWords(source)})`);
    }
  }
  // Within one source: the same words twice. Grouped by source and words.
  const twinsOf = () => {
    const groups = new Map<string, { source: string; kind: string }[]>();
    for (const pair of unique) {
      const key = `${pair.source}\n${labels.get(keyOf(pair)) ?? ''}`;
      groups.set(key, [...(groups.get(key) ?? []), pair]);
    }
    return [...groups.values()].filter((group) => group.length > 1);
  };
  for (const twins of twinsOf()) {
    for (const pair of twins) {
      const branch = pair.kind.startsWith('vendor.') ? topicBranchWords(pair.kind) : undefined;
      if (branch !== undefined) {
        labels.set(keyOf(pair), `${labels.get(keyOf(pair)) ?? ''} (${branch})`);
      }
    }
  }
  for (const twins of twinsOf()) {
    twins.forEach((twin, at) => {
      if (at > 0) labels.set(keyOf(twin), `${labels.get(keyOf(twin)) ?? ''} ${String(at + 1)}`);
    });
  }
  return labels;
}

/** One kind of a group, with its words told apart from its group's other kinds (`kindLabelsInGroup`). */
export interface GroupedKind {
  source: string;
  kind: string;
  label: string;
}

/** A group (Camera, Camera status…) with its kinds, as every list of kinds shows them. */
export interface KindsGroup {
  group: string;
  label: string;
  kinds: GroupedKind[];
}

/**
 * Pairs of source and kind in their groups: the groups in their order (`compareGroups`), the kinds
 * in theirs (`compareKinds`), each kind once per source and labelled by the one rule of this file.
 * A source is never pooled with another: two sources of one group stay two entries.
 */
export function groupedKinds(
  pairs: readonly { source: string; kind: string }[],
  classes: ReadonlyMap<string, EventClass>,
): KindsGroup[] {
  const unique = new Map(pairs.map((pair) => [`${pair.source}.${pair.kind}`, pair]));
  const groups = new Map<string, { source: string; kind: string }[]>();
  for (const pair of [...unique.values()].sort(compareKinds)) {
    const group = groupOfKind(classes, pair.source, pair.kind);
    const members = groups.get(group) ?? [];
    members.push(pair);
    groups.set(group, members);
  }
  return [...groups.entries()]
    .sort(([a], [b]) => compareGroups(a, b))
    .map(([group, members]) => {
      const labels = kindLabelsInGroup(members);
      return {
        group,
        label: groupWords(group),
        kinds: members.map(({ source, kind }) => ({
          source,
          kind,
          label: labels.get(`${source}.${kind}`) ?? kindLabel(kind),
        })),
      };
    });
}
