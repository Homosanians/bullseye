import type { AUDIT_ACTIONS, BoxEventModel, EventSeverity } from '../api/types';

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
  system: 'System',
  onvif_profile_t: 'Camera events',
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
  line_cross: 'Line crossed',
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

export function kindLabel(kind: string): string {
  return EVENT_KIND_LABEL[kind] ?? humanize(kind);
}

export function actionLabel(action: string): string {
  return (AUDIT_ACTION_LABEL as Record<string, string | undefined>)[action] ?? humanize(action);
}

/** The key a kind filter uses: kinds are filtered under their source, never across sources. */
export const kindKey = (source: string, kind: string) => `${source}|${kind}`;

const clock = new Intl.DateTimeFormat('en-US', { timeStyle: 'short', hour12: false });
const clockSeconds = new Intl.DateTimeFormat('en-US', { timeStyle: 'medium', hour12: false });
const dayName = new Intl.DateTimeFormat('en-US', { day: 'numeric', month: 'short' });
const dayNameYear = new Intl.DateTimeFormat('en-US', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
});

const sameDay = (a: Date, b: Date) =>
  a.getFullYear() === b.getFullYear() &&
  a.getMonth() === b.getMonth() &&
  a.getDate() === b.getDate();

/** "Today at 15:15:54", "Yesterday at 09:02:10", "12 Oct at 15:15:54", with the year for another year. */
export function formatWhen(iso: string, now: number): string {
  const at = new Date(iso);
  const today = new Date(now);
  const yesterday = new Date(now);
  yesterday.setDate(today.getDate() - 1);
  const time = clockSeconds.format(at);
  if (sameDay(at, today)) return `Today at ${time}`;
  if (sameDay(at, yesterday)) return `Yesterday at ${time}`;
  const day = at.getFullYear() === today.getFullYear() ? dayName : dayNameYear;
  return `${day.format(at)} at ${time}`;
}

/** An event's name in words; an ended "Camera offline" says until when. */
export function eventTitle(event: BoxEventModel): string {
  const name = kindLabel(event.kind);
  if (event.kind === 'camera_offline' && event.end !== null) {
    return `${name} until ${clock.format(new Date(event.end))}`;
  }
  return name;
}
