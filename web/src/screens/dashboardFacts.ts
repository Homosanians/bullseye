/*
 * What the live dashboard's system cards say, from what the API answers: plain functions, so
 * that each card's rule is tested apart from the screen. A card whose data the box does not
 * serve is not drawn at all; nothing here makes up a number or a status.
 */
import type { Device, FootageExtent, Health, StorageHealth } from '../api/types';
import {
  DEFAULT_SORT,
  EMPTY_FILTERS,
  devicesHref,
  alertsByCamera,
  resolutionClass,
  type DeviceFilters,
  type ResolutionClass,
} from './devices/deviceFilters';

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

/**
 * The cameras by state, as the Devices list and the top bar name them. The six states add up to
 * the number of cameras: each camera is in exactly one. `alerts` is the one count that overlaps them.
 */
export interface CameraStates {
  online: number;
  /** Starting up, or a camera that stopped and is being reconnected inside the offline delay. */
  connecting: number;
  /** Adopted and on, but no frames for the offline delay. Not an alert; nothing a user must do. */
  unreachable: number;
  /** Cameras that cannot work until a user acts: a login refused, a certificate changed. */
  needsAttention: number;
  /** Recording mode Never: nothing is expected of the camera. */
  disabled: number;
  /** The box cannot say (the recorder does not answer), or a state a newer box sends. */
  unknown: number;
  /**
   * The cameras the health report raises an alert about: a login that cannot be opened, a
   * camera the recorder refused or does not record, a stream that stopped. These are the
   * alerts the top bar names. A camera that is only connecting does not count. Kept apart
   * from the states above: an alert is another source than a state.
   */
  alerts: number;
}

/** The ids of the cameras the health report has an alert about. */
export function camerasWithAlerts(health: Health | null): Set<string> {
  return new Set(alertsByCamera(health).keys());
}

export function cameraStates(devices: readonly Device[], health: Health | null): CameraStates {
  const alerted = camerasWithAlerts(health);
  const count = (status: string) => devices.filter((device) => device.status === status).length;
  const online = count('online');
  const connecting = count('connecting');
  const unreachable = count('unreachable');
  const needsAttention = count('needs-attention');
  const disabled = count('disabled');
  return {
    online,
    connecting,
    unreachable,
    needsAttention,
    disabled,
    // Everything else, a status from a newer box too, so that the buckets add up to the total.
    unknown: devices.length - online - connecting - unreachable - needsAttention - disabled,
    alerts: devices.filter((device) => alerted.has(device.id)).length,
  };
}

const listOf = (filters: Partial<DeviceFilters>) =>
  devicesHref({
    filters: { ...EMPTY_FILTERS, ...filters },
    view: 'list',
    sort: DEFAULT_SORT,
    openId: null,
  });

/**
 * Where each count leads: the Devices list filtered by that state. The alerts have a filter of
 * their own ("With alerts"), apart from the states, so that the count and the list agree.
 */
export function stateHrefs(): Record<keyof CameraStates, string> {
  return {
    online: listOf({ status: ['online'] }),
    connecting: listOf({ status: ['connecting'] }),
    unreachable: listOf({ status: ['unreachable'] }),
    needsAttention: listOf({ status: ['needs-attention'] }),
    disabled: listOf({ status: ['disabled'] }),
    unknown: listOf({ status: ['unknown'] }),
    alerts: listOf({ alerts: true }),
  };
}

/** The classes the capacity line lists, smallest first (Devices lists them largest first). */
export const CARD_CLASSES = ['SD', 'HD', '2K', '4K', '5K'] as const;
export type CardClass = (typeof CARD_CLASSES)[number] & ResolutionClass;

/**
 * How many cameras there are of each class, smallest first. HD, 2K, 4K and 5K are always
 * listed, as a capacity line reads; SD only when there is one. Cameras not measured yet are
 * counted apart (`unknown`), never put in a class. The classes are Devices' (deviceFilters.ts).
 */
export function resolutionCounts(devices: readonly Device[]): {
  classes: { name: CardClass; count: number }[];
  unknown: number;
} {
  const counts = new Map<ResolutionClass, number>();
  for (const device of devices) {
    const name = resolutionClass(device);
    counts.set(name, (counts.get(name) ?? 0) + 1);
  }
  const classes = CARD_CLASSES.filter((name) => name !== 'SD' || counts.has('SD')).map((name) => ({
    name,
    count: counts.get(name) ?? 0,
  }));
  return { classes, unknown: counts.get('unknown') ?? 0 };
}

/** True when no camera's size is known: the card has nothing to say. */
export function noResolutionKnown(devices: readonly Device[]): boolean {
  return devices.every((device) => resolutionClass(device) === 'unknown');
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

/** The start of the oldest footage of any stream of any camera, or null when there is none. */
export function oldestStart(extents: readonly FootageExtent[]): number | null {
  let oldest: number | null = null;
  for (const extent of extents) {
    for (const stream of extent.streams) {
      const start = Date.parse(stream.start);
      if (!Number.isNaN(start) && (oldest === null || start < oldest)) oldest = start;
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

/**
 * The health alerts about the recordings volume and its retention: the store failing or too
 * slow, writes that cannot keep up, deletion not keeping up. Only these turn the storage
 * card's mark to a warning.
 */
export function isStorageAlert(kind: string): boolean {
  return (
    kind === 'disk-too-slow' ||
    kind === 'storage-failing' ||
    kind === 'filesystem-unreadable' ||
    kind === 'write-queue-budget-too-small' ||
    kind.startsWith('retention-')
  );
}

/**
 * Storage used of the space limit: the recordings' bytes of the space they may fill. A full
 * limit is the recorder's normal state (it deletes the oldest footage there), so the tone is a
 * warning only when the health report raises a storage alert; no share of the limit is one. A
 * limit capped at what the disk can hold is the effective one and is labelled so (`capped`); the
 * warning for it comes from its own alert, retention-limit-unreachable.
 */
export function storageLine(
  storage: StorageHealth,
  storageAlert: boolean,
): { used: string; limit: string; capped: boolean; tone: 'success' | 'warning' } {
  return {
    used: formatBytes(storage.usedBytes),
    limit: formatBytes(storage.limitBytes),
    capped: storage.limitedByFreeSpace,
    tone: storageAlert ? 'warning' : 'success',
  };
}
