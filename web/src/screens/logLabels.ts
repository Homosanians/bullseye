import type { AUDIT_ACTIONS, BoxEventModel, EventSeverity } from '../api/types';
import { boxFormat, formatClock, formatDateWords, type BoxFormat } from '../time/boxTime';

/*
 * The words of the logs screen. Kinds and actions are open sets on the wire, so a name this app
 * does not know is shown in plain words made from it rather than raw.
 */

/** One label per audit action; the type makes a missing one a compile error, and a test checks it too. */
export const AUDIT_ACTION_LABEL: Record<(typeof AUDIT_ACTIONS)[number], string> = {
  sign_in: 'Signed in',
  sign_in_refused: 'Sign-in refused',
  sign_out: 'Signed out',
  password_changed: 'Password changed',
  live_viewed: 'Watched live',
  playback_viewed: 'Watched a recording',
  case_downloaded: 'Downloaded a case',
  share_created: 'Created a share link',
  share_revoked: 'Revoked a share link',
  share_opened: 'Opened a share link',
  share_refused: 'Share link refused',
  user_created: 'Created a user',
  user_changed: 'Changed a user',
  user_deleted: 'Deleted a user',
  invite_accepted: 'Accepted an invitation',
  invite_sent: 'Sent an invitation',
  settings_changed: 'Changed settings',
  device_added: 'Added a camera',
  device_changed: 'Changed a camera',
  device_deleted: 'Removed a camera',
  media_replaced: 'Replaced recorder settings',
  mail_settings_changed: 'Changed the mail server',
  access_refused: 'Access refused',
};

const EVENT_SOURCE_LABEL: Record<string, string> = {
  system: 'Server',
  onvif_profile_t: 'Camera alarms',
  onvif_profile_m: 'Camera analytics',
};

const EVENT_KIND_LABEL: Record<string, string> = {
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

export const SEVERITY_LABEL: Record<EventSeverity, string> = {
  info: 'Information',
  warning: 'Warning',
  error: 'Error',
};

/** The level of the four-segment glyph for an event's severity. */
export const SEVERITY_LEVEL: Record<EventSeverity, 1 | 3 | 4> = { info: 1, warning: 3, error: 4 };

/** "vendor.RuleEngine/CellMotion" as "Cell motion"; "some_name" as "Some name". */
function humanize(name: string): string {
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

export function sourceLabel(source: string): string {
  return EVENT_SOURCE_LABEL[source] ?? humanize(source);
}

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

export function kindLabel(kind: string): string {
  return (
    EVENT_KIND_LABEL[kind] ??
    (kind.startsWith('vendor.') ? vendorLabel(kind) : undefined) ??
    humanize(kind)
  );
}

export function actionLabel(action: string): string {
  return (AUDIT_ACTION_LABEL as Record<string, string | undefined>)[action] ?? humanize(action);
}

/** The key a kind filter uses: kinds are filtered under their source, never across sources. */
export const kindKey = (source: string, kind: string) => `${source}|${kind}`;

/** The calendar day of a moment in the box's zone (the browser's before the box has answered), to compare days. */
const dayKey = (ms: number) =>
  new Intl.DateTimeFormat('en-CA', {
    ...zoneOf(boxFormat()),
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  }).format(ms);

const zoneOf = (box: BoxFormat | null) => (box ? { timeZone: box.zone } : {});

/** "Today at 15:15:54", "Yesterday at 09:02:10", "12 Oct at 15:15:54", with the year for another year; in the box's zone and formats. */
export function formatWhen(iso: string, now: number): string {
  const at = Date.parse(iso);
  const time = formatClock(at, { seconds: true });
  const day = dayKey(at);
  const today = dayKey(now);
  if (day === today) return `Today at ${time}`;
  if (day === dayKey(now - 24 * 3_600_000)) return `Yesterday at ${time}`;
  return `${formatDateWords(at, { year: day.slice(0, 4) !== today.slice(0, 4) })} at ${time}`;
}

/** An event's name in words; an ended "Camera offline" says until when. */
export function eventTitle(event: BoxEventModel): string {
  const name = kindLabel(event.kind);
  if (event.kind === 'camera_offline' && event.end !== null) {
    return `${name} until ${formatClock(event.end)}`;
  }
  return name;
}
