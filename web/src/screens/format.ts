import type {
  DeviceStatus,
  KnownDeviceStatus,
  LinkQuality,
  RecordingMode,
  StreamProfile,
} from '../api/types';

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

// The UI is English only for now, so dates do not follow the browser's locale yet.
const dateTime = new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeStyle: 'short' });

const dayOnly = new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeZone: 'UTC' });

/** A day as the app writes it, without a time: "Jan 1, 2026". */
export function formatDay(iso: string): string {
  return dayOnly.format(new Date(iso));
}

/** "12 minutes ago" within a day, a date and time after that. */
export function formatLastEvent(iso: string | null, now: number): string {
  if (iso === null) return 'None';
  const age = now - Date.parse(iso);
  if (age < MINUTE) return 'Just now';
  if (age < HOUR) return plural(Math.floor(age / MINUTE), 'minute');
  if (age < DAY) return plural(Math.floor(age / HOUR), 'hour');
  return dateTime.format(new Date(iso));
}

function plural(count: number, unit: string): string {
  return `${count} ${unit}${count === 1 ? '' : 's'} ago`;
}

export const STATUS_LABEL: Record<KnownDeviceStatus, string> = {
  online: 'Online',
  connecting: 'Connecting',
  unreachable: 'Unreachable',
  'needs-attention': 'Needs attention',
  disabled: 'Off',
  unknown: 'Unknown',
};

/** The word for a status; one this build does not know is shown as the box sent it. */
export function statusLabel(status: DeviceStatus): string {
  return Object.hasOwn(STATUS_LABEL, status) ? STATUS_LABEL[status as KnownDeviceStatus] : status;
}

export const LINK_QUALITY_LABEL: Record<LinkQuality, string> = {
  excellent: 'Excellent',
  good: 'Good',
  poor: 'Poor',
};

export const RECORDING_MODE_LABEL: Record<RecordingMode, string> = {
  always: 'Always',
  events: 'Events only',
  never: 'Never',
};

export function formatResolution(profile: Pick<StreamProfile, 'width' | 'height'>): string {
  return profile.width === null || profile.height === null
    ? 'unknown size'
    : `${profile.width}×${profile.height}`;
}

/** "H.265, 3840×2160, 20 fps", leaving out what the camera did not say. */
export function formatProfile(profile: StreamProfile): string {
  const known = [
    profile.width === null || profile.height === null ? null : formatResolution(profile),
    profile.frameRate === null ? null : `${profile.frameRate} fps`,
  ].filter((part): part is string => part !== null);
  if (profile.codec === null && known.length === 0) return 'Not reported by the camera';
  // A profile that does not say its codec is offered all the same, and is the last choice for main and sub.
  return [profile.codec ?? 'codec not reported', ...known].join(', ');
}
