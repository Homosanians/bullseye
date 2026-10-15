/*
 * What the live dashboard's system cards say, from what the API answers: plain functions, so
 * that each card's rule is tested apart from the screen. A card whose data the box does not
 * serve is not drawn at all; nothing here makes up a number.
 */
import type { Coverage, Device, StorageHealth } from '../api/types';

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

/** The cameras by state, as the Devices filters name them. */
export interface CameraStates {
  online: number;
  offline: number;
  /** Neither up nor known to be down: the box is still trying to reach it. */
  attention: number;
}

export function cameraStates(devices: readonly Device[]): CameraStates {
  const states: CameraStates = { online: 0, offline: 0, attention: 0 };
  for (const device of devices) {
    if (device.status === 'online') states.online++;
    else if (device.status === 'offline') states.offline++;
    else states.attention++;
  }
  return states;
}

/** Where each count leads: the Devices list filtered by that state. */
export const STATE_HREF: Record<keyof CameraStates, string> = {
  online: '#/devices?status=online',
  offline: '#/devices?status=offline',
  attention: '#/devices?status=connecting',
};

/** Picture size classes of a main stream, smallest first, by its height in pixels. */
export const RESOLUTION_CLASSES = ['SD', 'HD', '2K', '4K', '5K'] as const;
export type ResolutionClass = (typeof RESOLUTION_CLASSES)[number];

/** The class of a camera's main stream, or null while its size was not measured. */
export function resolutionClass(device: Device): ResolutionClass | null {
  const main = device.streams.find((stream) => stream.role === 'main');
  const height = main?.height ?? null;
  if (height === null || height <= 0) return null;
  if (height >= 2880) return '5K';
  if (height >= 2160) return '4K';
  if (height >= 1440) return '2K';
  if (height >= 720) return 'HD';
  return 'SD';
}

/**
 * How many cameras there are of each class, smallest first. HD, 2K, 4K and 5K are always
 * listed, as a capacity line reads; SD only when there is one. Cameras not measured yet are
 * counted apart (`unknown`), never put in a class.
 */
export function resolutionCounts(devices: readonly Device[]): {
  classes: { name: ResolutionClass; count: number }[];
  unknown: number;
} {
  const counts = new Map<ResolutionClass, number>();
  let unknown = 0;
  for (const device of devices) {
    const name = resolutionClass(device);
    if (name === null) unknown++;
    else counts.set(name, (counts.get(name) ?? 0) + 1);
  }
  const classes = RESOLUTION_CLASSES.filter((name) => name !== 'SD' || counts.has('SD')).map(
    (name) => ({ name, count: counts.get(name) ?? 0 }),
  );
  return { classes, unknown };
}

/** True when no camera's size is known: the card has nothing to say. */
export function noResolutionKnown(devices: readonly Device[]): boolean {
  return devices.every((device) => resolutionClass(device) === null);
}

/** `14d 1h`, `5h 12m`, `12m`, `Under a minute`: an age, to the two largest units. */
export function formatAge(ms: number): string {
  if (ms < MINUTE) return 'Under a minute';
  const days = Math.floor(ms / DAY);
  const hours = Math.floor((ms % DAY) / HOUR);
  const minutes = Math.floor((ms % HOUR) / MINUTE);
  if (days > 0) return `${days}d ${hours}h`;
  if (hours > 0) return `${hours}h ${minutes}m`;
  return `${minutes}m`;
}

/** The start of the oldest footage of any stream, or null when there is none. */
export function oldestStart(coverages: readonly Coverage[]): number | null {
  let oldest: number | null = null;
  for (const coverage of coverages) {
    for (const stream of coverage.streams) {
      for (const range of stream.ranges) {
        const start = Date.parse(range.start);
        if (!Number.isNaN(start) && (oldest === null || start < oldest)) oldest = start;
      }
    }
  }
  return oldest;
}

const UNITS = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'] as const;

/** `1.20 TB`: decimal units, as disks are sold, three figures. */
export function formatBytes(bytes: number): string {
  let value = Math.max(0, bytes);
  let unit = 0;
  while (value >= 1000 && unit < UNITS.length - 1) {
    value /= 1000;
    unit++;
  }
  const digits = unit === 0 ? 0 : value >= 100 ? 0 : value >= 10 ? 1 : 2;
  return `${value.toFixed(digits)} ${UNITS[unit] ?? 'B'}`;
}

/** The health alerts about the recordings volume: they turn the storage card's mark to a warning. */
export function isStorageAlert(kind: string): boolean {
  return (
    kind === 'disk-too-slow' ||
    kind === 'storage-failing' ||
    kind === 'filesystem-unreadable' ||
    kind.startsWith('retention-')
  );
}

/**
 * Storage used of total: the recordings' bytes of the space they may fill (the limit). The
 * tone is a warning from 95 % of the limit, as the recorder starts deleting the oldest footage
 * there, and whenever the health report raises a storage alert.
 */
export function storageLine(
  storage: StorageHealth,
  storageAlert: boolean,
): { used: string; total: string; share: number; tone: 'success' | 'warning' } {
  const share = storage.limitBytes > 0 ? storage.usedBytes / storage.limitBytes : 0;
  return {
    used: formatBytes(storage.usedBytes),
    total: formatBytes(storage.limitBytes),
    share,
    tone: storageAlert || share >= 0.95 ? 'warning' : 'success',
  };
}
