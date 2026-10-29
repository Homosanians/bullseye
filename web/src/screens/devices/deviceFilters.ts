/*
 * What the Devices screen shows, as plain functions: the filters and where they live in the
 * address, the counts beside each filter, the order of the rows, what a refresh keeps, and what
 * health says about one camera. The screen holds no rule of its own beyond these.
 */
import {
  DEVICE_STATUSES,
  RECORDING_MODES,
  type Device,
  type DeviceStatus,
  type Health,
  type HealthAlert,
  type RecordingMode,
} from '../../api/types';
import type { SortState } from '../../components/Table';
import { areaHref } from '../areas';
import { RECORDING_MODE_LABEL, statusLabel } from '../format';

/**
 * The picture size class of a main stream: its megapixels, as cameras are sold (`2MP`, `4MP`,
 * `8MP`), or `unknown` until it was measured.
 */
export type ResolutionClass = `${number}MP` | 'unknown';

const RESOLUTION_VALUE = /^(?:[1-9]\d*|0\.[1-9])MP$/;

function isResolutionClass(value: string): value is ResolutionClass {
  return value === 'unknown' || RESOLUTION_VALUE.test(value);
}

export function resolutionLabel(size: ResolutionClass): string {
  return size === 'unknown' ? 'Not measured' : size;
}

/** Orders two classes largest first, `unknown` last. */
export function largestFirst(a: ResolutionClass, b: ResolutionClass): number {
  const megapixels = (size: ResolutionClass) => (size === 'unknown' ? -1 : parseFloat(size));
  return megapixels(b) - megapixels(a);
}

export interface DeviceFilters {
  /** Looked for in the name, the model and the address. */
  query: string;
  status: DeviceStatus[];
  model: string[];
  mode: RecordingMode[];
  resolution: ResolutionClass[];
  /** Only the cameras whose login cannot be opened. */
  needsLogin: boolean;
  /**
   * Only the cameras the health report raises an alert about. Kept apart from `status`: an
   * alert is another source than the connection state.
   */
  alerts: boolean;
}

export const EMPTY_FILTERS: DeviceFilters = {
  query: '',
  status: [],
  model: [],
  mode: [],
  resolution: [],
  needsLogin: false,
  alerts: false,
};

export type DevicesView = 'list' | 'grid';

/** Everything the Devices address holds: `#/devices[/<open camera>][?<filters, view, sort>]`. */
export interface DevicesAddress {
  filters: DeviceFilters;
  view: DevicesView;
  sort: SortState | null;
  openId: string | null;
}

/** The order of the list when no column was chosen: by name, A to Z. It is not written to the address. */
export const DEFAULT_SORT: SortState = { key: 'name', direction: 'ascending' };

/** The columns the table can be sorted by. */
export const SORT_KEYS = [
  'name',
  'status',
  'model',
  'address',
  'lastEvent',
  'recordingMode',
  'resolution',
] as const;

const text = new Intl.Collator('en', { numeric: true, sensitivity: 'base' });

function only<Value extends string>(known: readonly Value[], values: string[]): Value[] {
  return known.filter((value) => values.includes(value));
}

/** Reads the screen's part of the route: `gate?status=online&view=grid` (see `devicesHref`). */
export function parseDevicesPath(path: string): DevicesAddress {
  const queryAt = path.indexOf('?');
  const where = queryAt < 0 ? path : path.slice(0, queryAt);
  const params = new URLSearchParams(queryAt < 0 ? '' : path.slice(queryAt + 1));
  const [first = ''] = where.split('/');
  const sortKey = SORT_KEYS.find((key) => key === params.get('sort'));
  return {
    filters: {
      query: params.get('q') ?? '',
      status: only(DEVICE_STATUSES, params.getAll('status')),
      // Models are the cameras' own words: any value is taken, and matches or not.
      model: params.getAll('model').filter((model) => model !== ''),
      mode: only(RECORDING_MODES, params.getAll('mode')),
      resolution: [...new Set(params.getAll('resolution').filter(isResolutionClass))],
      needsLogin: params.get('login') === 'needs',
      alerts: params.get('alerts') === 'with',
    },
    view: params.get('view') === 'grid' ? 'grid' : 'list',
    sort: sortKey
      ? { key: sortKey, direction: params.get('dir') === 'desc' ? 'descending' : 'ascending' }
      : null,
    openId: first === '' ? null : decodeURIComponent(first),
  };
}

/**
 * The address of a state of the screen. Only what differs from the plain list is written, in a
 * fixed order, so one state has one address.
 */
export function devicesHref({ filters, view, sort, openId }: DevicesAddress): string {
  // One key per value (`model=Bullet+4K&model=Dome+2K`), encoded once, so the address reads as
  // what it filters and can be copied. The default sort (by name, A to Z) is not written.
  const params = new URLSearchParams();
  const all = (key: string, values: readonly string[]) => {
    for (const value of values) params.append(key, value);
  };
  if (filters.query !== '') params.append('q', filters.query);
  all('status', filters.status);
  all('model', filters.model);
  all('mode', filters.mode);
  all('resolution', filters.resolution);
  if (filters.needsLogin) params.append('login', 'needs');
  if (filters.alerts) params.append('alerts', 'with');
  if (view === 'grid') params.append('view', 'grid');
  if (sort && !(sort.key === DEFAULT_SORT.key && sort.direction === DEFAULT_SORT.direction)) {
    params.append('sort', sort.key);
    if (sort.direction === 'descending') params.append('dir', 'desc');
  }
  const query = params.toString();
  const camera = openId === null ? '' : `/${encodeURIComponent(openId)}`;
  return `${areaHref('devices')}${camera}${query === '' ? '' : `?${query}`}`;
}

/**
 * The picture size class of the camera's main stream: its megapixels, rounded (1920×1080 is
 * 2MP, 2560×1440 is 4MP, 3840×2160 is 8MP). Under half a megapixel a whole number would read
 * 0MP, so those keep one decimal (640×480 is 0.3MP).
 */
export function resolutionClass(device: Device): ResolutionClass {
  const megapixels = pixels(device) / 1_000_000;
  if (!(megapixels > 0)) return 'unknown';
  if (megapixels >= 0.5) return `${Math.round(megapixels)}MP`;
  return `${Math.max(0.1, Math.round(megapixels * 10) / 10)}MP`;
}

function matchesQuery(device: Device, query: string): boolean {
  const needle = query.trim().toLowerCase();
  if (needle === '') return true;
  return [device.name, device.model, device.address].some((value) =>
    value.toLowerCase().includes(needle),
  );
}

type Group = 'status' | 'model' | 'mode' | 'resolution' | 'needsLogin' | 'alerts';

/** Whether the device passes every filter but `skip`'s (a facet's count leaves its own group out). */
function passes(
  device: Device,
  filters: DeviceFilters,
  needsLogin: ReadonlySet<string>,
  alerted: ReadonlySet<string>,
  skip?: Group,
): boolean {
  const within = <Value>(group: Group, chosen: readonly Value[], value: Value) =>
    group === skip || chosen.length === 0 || chosen.includes(value);
  return (
    matchesQuery(device, filters.query) &&
    within('status', filters.status, device.status) &&
    within('model', filters.model, device.model) &&
    within('mode', filters.mode, device.recordingMode) &&
    within('resolution', filters.resolution, resolutionClass(device)) &&
    (skip === 'needsLogin' || !filters.needsLogin || needsLogin.has(device.id)) &&
    (skip === 'alerts' || !filters.alerts || alerted.has(device.id))
  );
}

/**
 * The devices the filters keep. Within a group the checked values widen the list (online or
 * offline); between groups they narrow it (online and a Dome 2K).
 */
export function applyFilters(
  devices: readonly Device[],
  filters: DeviceFilters,
  needsLogin: ReadonlySet<string>,
  alerted: ReadonlySet<string>,
): Device[] {
  return devices.filter((device) => passes(device, filters, needsLogin, alerted));
}

export interface FacetOption {
  value: string;
  label: string;
  /** How many devices checking this value would add to what its group shows. */
  count: number;
  checked: boolean;
}

export interface Facets {
  status: FacetOption[];
  model: FacetOption[];
  mode: FacetOption[];
  resolution: FacetOption[];
  needsLogin: { count: number; checked: boolean };
  /** Cameras the health report has an alert about; a group of its own, apart from the states. */
  alerts: { count: number; checked: boolean };
}

/**
 * The options of each filter group with their counts. A count is the number of devices with
 * that value among those the search and the *other* groups keep, so it says what checking the
 * box shows, whatever is checked in its own group. Every status is listed; the other groups list
 * the values the cameras have, and a checked value even when no camera has it any more.
 */
export function facets(
  devices: readonly Device[],
  filters: DeviceFilters,
  needsLogin: ReadonlySet<string>,
  alerted: ReadonlySet<string>,
): Facets {
  function group<Value extends string>(
    name: Group,
    values: readonly Value[],
    chosen: readonly string[],
    valueOf: (device: Device) => string,
    label: (value: Value) => string,
  ): FacetOption[] {
    const kept = devices.filter((device) => passes(device, filters, needsLogin, alerted, name));
    return values.map((value) => ({
      value,
      label: label(value),
      count: kept.filter((device) => valueOf(device) === value).length,
      checked: chosen.includes(value),
    }));
  }
  const present = <Value extends string>(
    known: readonly Value[],
    chosen: readonly string[],
    valueOf: (device: Device) => string,
  ) => known.filter((value) => chosen.includes(value) || devices.some((d) => valueOf(d) === value));

  const models = [...new Set([...devices.map((device) => device.model), ...filters.model])].sort(
    (a, b) => text.compare(a, b),
  );
  const loginKept = devices.filter((device) =>
    passes(device, filters, needsLogin, alerted, 'needsLogin'),
  );
  const alertsKept = devices.filter((device) =>
    passes(device, filters, needsLogin, alerted, 'alerts'),
  );
  return {
    status: group(
      'status',
      [
        ...DEVICE_STATUSES_SHOWN,
        ...present(DEVICE_STATUSES_RARE, filters.status, (device) => device.status),
      ],
      filters.status,
      (device) => device.status,
      statusLabel,
    ),
    model: group(
      'model',
      models,
      filters.model,
      (device) => device.model,
      (value) => value,
    ),
    mode: group(
      'mode',
      present(RECORDING_MODES, filters.mode, (device) => device.recordingMode),
      filters.mode,
      (device) => device.recordingMode,
      (value) => RECORDING_MODE_LABEL[value],
    ),
    resolution: group(
      'resolution',
      [...new Set([...devices.map(resolutionClass), ...filters.resolution])].sort(largestFirst),
      filters.resolution,
      resolutionClass,
      resolutionLabel,
    ),
    needsLogin: {
      count: loginKept.filter((device) => needsLogin.has(device.id)).length,
      checked: filters.needsLogin,
    },
    alerts: {
      count: alertsKept.filter((device) => alerted.has(device.id)).length,
      checked: filters.alerts,
    },
  };
}

/**
 * Statuses in the order the filter column lists them: the good one first. Off and unknown are
 * listed only while a camera has them (or one is checked), as with the recording modes.
 */
const DEVICE_STATUSES_SHOWN: readonly DeviceStatus[] = [
  'online',
  'connecting',
  'unreachable',
  'needs-attention',
];
const DEVICE_STATUSES_RARE: readonly DeviceStatus[] = ['disabled', 'unknown'];

const pixels = (device: Device) => {
  const main = device.streams.find((stream) => stream.role === 'main');
  return (main?.width ?? 0) * (main?.height ?? 0);
};

/** How each sortable column orders two devices, ascending. */
const COMPARE: Record<string, (a: Device, b: Device) => number> = {
  name: (a, b) => text.compare(a.name, b.name),
  status: (a, b) => text.compare(statusLabel(a.status), statusLabel(b.status)),
  model: (a, b) => text.compare(a.model, b.model),
  // The numeric collation orders 192.168.1.9 before 192.168.1.10.
  address: (a, b) => text.compare(a.address, b.address),
  lastEvent: (a, b) =>
    (a.lastEventAt ? Date.parse(a.lastEventAt) : 0) -
    (b.lastEventAt ? Date.parse(b.lastEventAt) : 0),
  recordingMode: (a, b) =>
    text.compare(RECORDING_MODE_LABEL[a.recordingMode], RECORDING_MODE_LABEL[b.recordingMode]),
  resolution: (a, b) => pixels(a) - pixels(b),
};

/** The devices in the order of the sorted column; the list as it is without a sort. */
export function sortDevices(devices: readonly Device[], sort: SortState | null): readonly Device[] {
  const compare = sort ? COMPARE[sort.key] : undefined;
  if (!sort || !compare) return devices;
  const sign = sort.direction === 'ascending' ? 1 : -1;
  return [...devices].sort((a, b) => {
    // A resolution not measured yet goes last either way: it is no size at all.
    if (sort.key === 'resolution' && (pixels(a) === 0) !== (pixels(b) === 0)) {
      return pixels(a) === 0 ? 1 : -1;
    }
    return sign * compare(a, b);
  });
}

const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

/**
 * The list after a refresh, sharing what did not change: an unchanged device keeps its object,
 * and an unchanged list keeps the array, so rows that did not change are not drawn again.
 */
export function reconcile(previous: readonly Device[] | null, next: Device[]): Device[] {
  if (previous === null) return next;
  const before = new Map(previous.map((device) => [device.id, device]));
  const merged = next.map((device) => {
    const was = before.get(device.id);
    return was !== undefined && same(was, device) ? was : device;
  });
  const unchanged =
    merged.length === previous.length &&
    merged.every((device, index) => device === previous[index]);
  return unchanged ? (previous as Device[]) : merged;
}

/** What to announce when the open camera's status changes between two readings; null otherwise. */
export function statusChange(before: Device | undefined, after: Device | undefined): string | null {
  if (before === undefined) return null;
  if (after === undefined) return `${before.name} is no longer in the list.`;
  if (before.status === after.status) return null;
  return `${after.name} is now ${statusLabel(after.status).toLowerCase()}.`;
}

/** What health says about one camera. */
export interface CameraHealth {
  /** False while health cannot be read, or the recorder does not answer: nothing is known then. */
  known: boolean;
  /** Why the camera needs its login (the server's words), or null. */
  needsLogin: string | null;
  /** Why the recorder does not run what was asked for it (refused, not recorded), in words. */
  problems: string[];
  /**
   * The server's words when the box refuses the camera's HTTPS certificate because its setting
   * requires a trusted one (not because it changed), or null.
   */
  certificateRefused: string | null;
}

/** The alert kinds that say a camera does not run what was asked. */
const NOT_AS_ASKED = ['camera-refused', 'camera-not-recorded'];

export function cameraHealth(health: Health | null, cameraId: string): CameraHealth {
  const known =
    health !== null && !health.alerts.some((alert) => alert.kind === 'media-core-unreachable');
  const own = (health?.alerts ?? []).filter((alert) => alert.cameraId === cameraId);
  return {
    known,
    needsLogin: own.find((alert) => alert.kind === 'camera-needs-login')?.message ?? null,
    problems: own.filter((alert) => NOT_AS_ASKED.includes(alert.kind)).map((a) => a.message),
    certificateRefused:
      own.find((alert) => alert.kind === 'camera-certificate-untrusted')?.message ?? null,
  };
}

/**
 * The health alerts that name a camera, by the camera's id, in the order the report gives them.
 * Only warnings and errors: an `info` alert is worth knowing and needs nothing done, so (as in
 * the top bar) it makes no badge, no filter match and no count.
 */
export function alertsByCamera(health: Health | null): Map<string, HealthAlert[]> {
  const byCamera = new Map<string, HealthAlert[]>();
  for (const alert of health?.alerts ?? []) {
    if (alert.cameraId === null || alert.severity === 'info') continue;
    const own = byCamera.get(alert.cameraId);
    if (own) own.push(alert);
    else byCamera.set(alert.cameraId, [alert]);
  }
  return byCamera;
}

/** The ids of the cameras whose login cannot be opened. */
export function needingLogin(health: Health | null): Set<string> {
  return new Set(
    (health?.alerts ?? [])
      .filter((alert) => alert.kind === 'camera-needs-login' && alert.cameraId !== null)
      .map((alert) => alert.cameraId as string),
  );
}
