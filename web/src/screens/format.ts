import type {
  DeviceStatus,
  KnownDeviceStatus,
  LinkQuality,
  RecordingMode,
  StreamProfile,
} from '../api/types';
import { formatClock, formatDate, formatDateTime, formatDateWords } from '../time/boxTime';

/**
 * A score, confidence or share stored 0 to 1 as people read it: a whole percent,
 * rounded down so 0.996 never reads 100%, through `Intl.NumberFormat` (`en`: "82%", no space). The
 * one formatter of every shown score; the server's `WholePercent` says the same in push text.
 */
export function formatPercent(share: number, language = 'en'): string {
  const clamped = Number.isFinite(share) ? Math.min(1, Math.max(0, share)) : 0;
  // 0.29 * 100 is 28.999999999999996.
  const whole = Math.floor(clamped * 100 + 1e-9) / 100;
  return new Intl.NumberFormat(language, { style: 'percent', maximumFractionDigits: 0 }).format(
    whole,
  );
}

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

/** A day as the app writes it, without a time, in the box's date order (a day is the same in every zone). */
export function formatDay(iso: string): string {
  return formatDate(iso, { timeZone: 'UTC' });
}

/**
 * When the oldest footage begins, in the Retention page's one date style (final reviews of PR 533): "12 minutes ago"
 * within a day, then the timeline's words and the time, "Nov 17, 2026, 5:22 AM".
 */
export function formatOldest(iso: string | null, now: number): string {
  if (iso === null) return 'None';
  if (now - Date.parse(iso) < DAY) return formatLastEvent(iso, now);
  return `${formatDateWords(iso)}, ${formatClock(iso)}`;
}

/** "12 minutes ago" within a day, a date and time after that. */
export function formatLastEvent(iso: string | null, now: number): string {
  if (iso === null) return 'None';
  const age = now - Date.parse(iso);
  if (age < MINUTE) return 'Just now';
  if (age < HOUR) return plural(Math.floor(age / MINUTE), 'minute');
  if (age < DAY) return plural(Math.floor(age / HOUR), 'hour');
  return formatDateTime(iso);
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
