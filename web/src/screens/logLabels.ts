import type { AUDIT_ACTIONS, BoxEventModel, EventSeverity } from '../api/types';
import { kindLabel, plainWords } from '../events/eventWords';
import { boxFormat, cached, formatClock, formatDateWords, type BoxFormat } from '../time/boxTime';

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
  clip_downloaded: 'Downloaded a clip',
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
  talk_session: 'Talked through a camera',
  talk_refused: 'Talk refused',
  alert_rule_changed: 'Changed an alert rule',
  armed_changed: 'Armed or disarmed',
  filter_changed: 'Changed a filter',
  subscription_changed: "Changed someone's subscription",
  delivery_changed: 'Changed how notices reach them',
  notice_tested: 'Sent themselves a test notice',
  filter_rule_changed: "Changed a filter's rule",
  module_data_deleted: "Deleted a module's data",
  read_grant_issued: 'Allowed reading recordings for a re-index',
  list_changed: 'Changed a list',
  reindex_cancelled: 'Cancelled a re-analysis',
  identity_changed: 'Changed a person or a vehicle',
  identity_delete_started: 'Started deleting a person',
  identity_deleted: 'Deleted a person',
  identity_merged: 'Merged two people',
  model_changed: 'Changed the model library',
  ptz_follow: 'Started or stopped a PTZ follow',
  footage_deleted: "Deleted a deleted camera's footage",
  switched_mode: 'Switched the mode',
  update_requested: 'Asked for an update',
  update_ended: 'Automatic update ended',
  static_place_forgotten: 'Forgot an on-screen text place',
};

export const SEVERITY_LABEL: Record<EventSeverity, string> = {
  info: 'Information',
  warning: 'Warning',
  error: 'Error',
};

/** The level of the four-segment glyph for an event's severity. */
export const SEVERITY_LEVEL: Record<EventSeverity, 1 | 3 | 4> = { info: 1, warning: 3, error: 4 };

export function actionLabel(action: string): string {
  return (AUDIT_ACTION_LABEL as Record<string, string | undefined>)[action] ?? plainWords(action);
}

/** The key a kind filter uses: kinds are filtered under their source, never across sources. */
export const kindKey = (source: string, kind: string) => `${source}|${kind}`;

/** The calendar day of a moment in the box's zone (the browser's before the box has answered), to compare days. */
const dayKey = (ms: number) => {
  const zone = zoneOf(boxFormat());
  return cached(`day-key-${zone.timeZone ?? ''}`, () => {
    return new Intl.DateTimeFormat('en-CA', {
      ...zone,
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
    });
  }).format(ms);
};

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
