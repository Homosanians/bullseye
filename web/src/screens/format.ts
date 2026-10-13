import type { DeviceStatus, LinkQuality, RecordingMode, StreamProfile } from '../api/types';

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

// The UI is English only for now, so dates do not follow the browser's locale yet.
const dateTime = new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeStyle: 'short' });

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

export const STATUS_LABEL: Record<DeviceStatus, string> = {
  online: 'Online',
  connecting: 'Connecting',
  offline: 'Offline',
};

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

export function formatResolution(profile: StreamProfile): string {
  return `${profile.width}×${profile.height}`;
}
