import { BellRing, Cctv, Webcam, type LucideIcon } from 'lucide-react';
import type { DeviceKind, DeviceStatus } from '../api/types';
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

/** The colour of a device's status dot. */
export const STATUS_DOT: Record<DeviceStatus, StatusTone> = {
  online: 'success',
  connecting: 'warning',
  offline: 'danger',
};

/** The colour of a device's status word. */
export const STATUS_WORD: Record<DeviceStatus, StatusWordTone> = {
  online: 'success',
  connecting: 'warning',
  offline: 'danger',
};
