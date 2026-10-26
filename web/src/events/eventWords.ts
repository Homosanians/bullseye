import type { EventClass, EventKind } from '../api/types';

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

export const CAMERA_SOURCES: readonly string[] = ['onvif_profile_t', 'onvif_profile_m'];

const GROUP_WORDS: Readonly<Record<string, string>> = {
  [CAMERA_GROUP]: 'Camera',
  [CAMERA_STATUS_GROUP]: 'Camera status',
  [SERVER_GROUP]: 'Server',
  // Later sources, named already so that they read the same when they come.
  'source:server_motion': 'Server motion',
  'source:server_analytics': 'Server detections',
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

/** How a mark of each camera source is drawn, for a legend. */
const CAMERA_PART_DRAWN: Readonly<Record<string, string>> = {
  onvif_profile_t: "Outlined: the camera's alarms",
  onvif_profile_m: "Filled: the camera's analytics",
};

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

/** True for a camera's own status report: kept, but never an alarm, and never searched unless asked for. */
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

/** Groups a search holds when nobody has chosen: everything but the camera's status reports. */
export function groupInDefault(group: string): boolean {
  return group !== CAMERA_STATUS_GROUP;
}

/**
 * The tag a result carries after its kind: nothing for the camera's alarms (the camera's name is
 * already on the result), "Camera status" or "Server" otherwise.
 */
export function groupTag(group: string): string | null {
  return group === CAMERA_GROUP ? null : groupWords(group);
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

/** How the marks of a camera source are drawn: "Outlined: the camera's alarms". */
export function cameraPartDrawn(source: string): string {
  return CAMERA_PART_DRAWN[source] ?? plainWords(source);
}

// ---------- Kinds ----------

const KIND_LABEL: Readonly<Record<string, string>> = {
  camera_offline: 'Camera offline',
  recorder_unreachable: 'Recorder not answering',
  storage_problem: 'Storage problem',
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
 * A camera's own topics (`vendor.<topic>`) that cameras commonly send, in short plain words. The
 * group they are shown under (Camera or Camera status) says where they come from, so the words
 * never do. Matched on the topic without its case.
 */
const VENDOR_TOPIC_LABEL: Readonly<Record<string, string>> = {
  'device/hardwarefailure/storagefailure': 'SD card problem',
  'device/hardwarefailure/fanfailure': 'Fan problem',
  'device/hardwarefailure/powersupplyfailure': 'Power supply problem',
  'device/hardwarefailure/temperaturecritical': 'Overheating',
  'monitoring/operatingtime/lastclocksynchronization': 'Clock sync',
  'monitoring/operatingtime/lastreboot': 'Restart',
  'monitoring/operatingtime/lastreset': 'Factory reset',
  'monitoring/processorusage': 'Processor load',
  'monitoring/backup/last': 'Backup',
  'recordingconfig/jobstate': 'Recording job',
  'videosource/signalloss': 'Video loss',
  'videosource/motionalarm': 'Motion',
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

/** "vendor.RuleEngine/CellMotion" as "Cell motion"; "some_name" as "Some name". */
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
  'storage_problem',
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

/**
 * The labels of several kinds of one group, told apart only where two sources give the same words:
 * "Person (alarm)" and "Person (analytics)". Keyed by `<source>.<kind>`.
 */
export function kindLabelsInGroup(
  pairs: readonly { source: string; kind: string }[],
): Map<string, string> {
  const labels = new Map(pairs.map(({ source, kind }) => [`${source}.${kind}`, kindLabel(kind)]));
  for (const { source, kind } of pairs) {
    const label = kindLabel(kind);
    const twin = pairs.some((other) => other.source !== source && kindLabel(other.kind) === label);
    if (twin) {
      labels.set(`${source}.${kind}`, `${label} (${TWIN_WORD[source] ?? plainWords(source)})`);
    }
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
