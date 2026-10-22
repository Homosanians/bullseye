import { BellRing, Cctv, Webcam, type LucideIcon } from 'lucide-react';
import {
  DEVICE_STATUSES,
  type DeviceKind,
  type DeviceStatus,
  type KnownDeviceStatus,
} from '../api/types';
import type { StatusWordTone } from '../components/ActionLinks';
import type { StatusTone } from '../components/StatusDot';

/** The glyph and the spoken name of each kind of device. */
export const DEVICE_KIND: Record<DeviceKind, { icon: LucideIcon; label: string }> = {
  camera: { icon: Cctv, label: 'Camera' },
  bullet: { icon: Cctv, label: 'Bullet camera' },
  dome: { icon: Webcam, label: 'Dome camera' },
  turret: { icon: Webcam, label: 'Turret camera' },
  doorbell: { icon: BellRing, label: 'Doorbell' },
};

/**
 * The colour of each state. Blue is in progress and nothing wrong; grey is a camera that is not
 * coming through (or is off, or not known); red is only for what a user has to fix.
 */
const LOOK: Record<KnownDeviceStatus, { dot: StatusTone; word: StatusWordTone }> = {
  online: { dot: 'success', word: 'success' },
  connecting: { dot: 'info', word: 'info' },
  unreachable: { dot: 'neutral', word: 'muted' },
  'needs-attention': { dot: 'danger', word: 'danger' },
  disabled: { dot: 'neutral', word: 'muted' },
  unknown: { dot: 'neutral', word: 'muted' },
};

function known(status: DeviceStatus): KnownDeviceStatus | null {
  return (DEVICE_STATUSES as readonly string[]).includes(status)
    ? (status as KnownDeviceStatus)
    : null;
}

/** The colour of a device's status dot. A state this build does not know is grey. */
export function statusDot(status: DeviceStatus): StatusTone {
  const state = known(status);
  return state === null ? 'neutral' : LOOK[state].dot;
}

/** The colour of a device's status word. A state this build does not know is grey. */
export function statusWord(status: DeviceStatus): StatusWordTone {
  const state = known(status);
  return state === null ? 'muted' : LOOK[state].word;
}

/**
 * True for a camera whose picture is not coming and that is not just starting up: the live
 * tiles say "offline" for it instead of "connecting".
 */
export function isUnreachable(status: DeviceStatus): boolean {
  return status === 'unreachable' || status === 'needs-attention';
}
