import { expect, test } from 'vitest';
import type { Device, DeviceStream, Health } from '../../api/types';
import {
  EMPTY_FILTERS,
  applyFilters,
  cameraHealth,
  devicesHref,
  facets,
  parseDevicesPath,
  reconcile,
  resolutionClass,
  sortDevices,
  statusChange,
  type DevicesAddress,
} from './deviceFilters';

function stream(role: 'main' | 'sub', width: number | null, height: number | null): DeviceStream {
  return {
    role,
    state: 'receiving',
    codec: 'avc1.64001E',
    width,
    height,
    frameRate: 15,
    gopSeconds: 2,
    bitrateKbps: 500,
  };
}

function device(id: string, overrides: Partial<Device> = {}): Device {
  return {
    id,
    kind: 'camera',
    name: `${id.charAt(0).toUpperCase()}${id.slice(1)}`,
    status: 'online',
    model: 'Dome 2K',
    address: '192.168.1.20',
    linkQuality: null,
    lastEventAt: null,
    recordingMode: 'always',
    streams: [stream('main', 2560, 1440), stream('sub', 640, 360)],
    ...overrides,
  };
}

const GATE = device('gate', { model: 'Bullet 4K', streams: [stream('main', 3840, 2160)] });
const YARD = device('yard');
const HALL = device('hall', { status: 'unreachable', model: 'Turret HD', recordingMode: 'never' });
const CELLAR = device('cellar', {
  status: 'connecting',
  model: 'Turret HD',
  streams: [stream('main', null, null)],
});
const ALL = [GATE, YARD, HALL, CELLAR];
const NO_LOGIN = new Set<string>();

// ---------- The address ----------

test('the bare address is the list with no filter, no sort and no open camera', () => {
  expect(parseDevicesPath('')).toEqual({
    filters: EMPTY_FILTERS,
    view: 'list',
    sort: null,
    openId: null,
  });
});

test('every filter, the view, the sort and the open camera survive a trip through the address', () => {
  const address: DevicesAddress = {
    filters: {
      query: 'gate & yard',
      status: ['online', 'unreachable'],
      model: ['Dome 2K', 'Odd, 50% + more'],
      mode: ['never'],
      resolution: ['8MP'],
      needsLogin: true,
      alerts: true,
    },
    view: 'grid',
    sort: { key: 'address', direction: 'descending' },
    openId: 'front gate',
  };

  const href = devicesHref(address);

  expect(href.startsWith('#/devices/front%20gate?')).toBe(true);
  expect(parseDevicesPath(href.replace(/^#\/devices\/?/, ''))).toEqual(address);
});

test('the address holds only what differs from the plain list, in a fixed order', () => {
  expect(devicesHref({ filters: EMPTY_FILTERS, view: 'list', sort: null, openId: null })).toBe(
    '#/devices',
  );
  expect(
    devicesHref({
      filters: { ...EMPTY_FILTERS, status: ['unreachable'], query: 'x' },
      view: 'list',
      // The default order, by name A to Z, is not written.
      sort: { key: 'name', direction: 'ascending' },
      openId: null,
    }),
  ).toBe('#/devices?q=x&status=unreachable');
  // One key per value, encoded once, so the address reads as what it filters.
  expect(
    devicesHref({
      filters: { ...EMPTY_FILTERS, model: ['Bullet 4K', 'Dome 2K'] },
      view: 'grid',
      sort: { key: 'name', direction: 'descending' },
      openId: null,
    }),
  ).toBe('#/devices?model=Bullet+4K&model=Dome+2K&view=grid&sort=name&dir=desc');
});

test('values the app does not know are left out of what is read, not trusted', () => {
  const read = parseDevicesPath(
    '?status=online&status=melted&mode=sometimes&resolution=4K&resolution=3MP&resolution=0MP&view=wall&sort=colour&dir=up',
  );
  expect(read.filters.status).toEqual(['online']);
  expect(read.filters.mode).toEqual([]);
  expect(read.filters.resolution).toEqual(['3MP']);
  expect(read.view).toBe('list');
  expect(read.sort).toBeNull();
});

// ---------- Filtering ----------

test('the search looks in the name, the model and the address, ignoring case', () => {
  const shown = (query: string) =>
    applyFilters(ALL, { ...EMPTY_FILTERS, query }, NO_LOGIN, NO_LOGIN).map((d) => d.id);
  expect(shown('YARD')).toEqual(['yard']);
  expect(shown('turret')).toEqual(['hall', 'cellar']);
  expect(shown('  ')).toEqual(['gate', 'yard', 'hall', 'cellar']);
});

test('values of one group widen the list, and groups narrow it', () => {
  const shown = (filters: Partial<typeof EMPTY_FILTERS>) =>
    applyFilters(ALL, { ...EMPTY_FILTERS, ...filters }, NO_LOGIN, NO_LOGIN).map((d) => d.id);
  expect(shown({ status: ['online', 'unreachable'] })).toEqual(['gate', 'yard', 'hall']);
  expect(shown({ status: ['online', 'unreachable'], model: ['Turret HD'] })).toEqual(['hall']);
  expect(shown({ mode: ['never'] })).toEqual(['hall']);
  expect(shown({ resolution: ['8MP', 'unknown'] })).toEqual(['gate', 'cellar']);
});

test('"needs its login" keeps the cameras whose login cannot be opened', () => {
  expect(
    applyFilters(ALL, { ...EMPTY_FILTERS, needsLogin: true }, new Set(['hall']), NO_LOGIN).map(
      (d) => d.id,
    ),
  ).toEqual(['hall']);
});

test('a facet counts what checking it would show, given the other groups and the search', () => {
  const filters = { ...EMPTY_FILTERS, status: ['online' as const], query: 'u' };
  const groups = facets(ALL, filters, new Set(['hall']), NO_LOGIN);

  // The search keeps gate, hall and cellar ("u" is in their models).
  expect(groups.status).toEqual([
    { value: 'online', label: 'Online', count: 1, checked: true },
    { value: 'connecting', label: 'Connecting', count: 1, checked: false },
    { value: 'unreachable', label: 'Unreachable', count: 1, checked: false },
    { value: 'needs-attention', label: 'Needs attention', count: 0, checked: false },
  ]);
  // The models count within the online cameras the search keeps: only Gate.
  expect(groups.model).toEqual([
    { value: 'Bullet 4K', label: 'Bullet 4K', count: 1, checked: false },
    { value: 'Dome 2K', label: 'Dome 2K', count: 0, checked: false },
    { value: 'Turret HD', label: 'Turret HD', count: 0, checked: false },
  ]);
  expect(groups.needsLogin).toEqual({ count: 0, checked: false });
  expect(groups.alerts).toEqual({ count: 0, checked: false });
});

test('a checked value stays listed when nothing has it any more, so it can be unchecked', () => {
  const groups = facets(ALL, { ...EMPTY_FILTERS, model: ['Gone 8K'] }, NO_LOGIN, NO_LOGIN);
  expect(groups.model.find((option) => option.value === 'Gone 8K')).toEqual({
    value: 'Gone 8K',
    label: 'Gone 8K',
    count: 0,
    checked: true,
  });
});

test('the resolution class is the main stream in megapixels, and is unknown until measured', () => {
  const size = (width: number, height: number) =>
    resolutionClass(device('a', { streams: [stream('main', width, height)] }));
  expect(resolutionClass(GATE)).toBe('8MP');
  expect(resolutionClass(YARD)).toBe('4MP');
  expect(size(1920, 1080)).toBe('2MP');
  expect(size(2304, 1296)).toBe('3MP');
  expect(size(2592, 1944)).toBe('5MP');
  expect(size(4000, 3000)).toBe('12MP');
  expect(size(1280, 720)).toBe('1MP');
  // Under half a megapixel keeps one decimal, never 0MP.
  expect(size(640, 480)).toBe('0.3MP');
  expect(size(16, 16)).toBe('0.1MP');
  expect(resolutionClass(device('a', { streams: [stream('main', 1920, null)] }))).toBe('unknown');
  expect(resolutionClass(CELLAR)).toBe('unknown');
  expect(resolutionClass(device('a', { streams: [] }))).toBe('unknown');
});

// ---------- Sorting ----------

test('sorting by a column orders the cameras and flips, unknown resolutions last when ascending', () => {
  const ids = (key: string, direction: 'ascending' | 'descending' = 'ascending') =>
    sortDevices(ALL, { key, direction }).map((d) => d.id);
  expect(ids('name')).toEqual(['cellar', 'gate', 'hall', 'yard']);
  expect(ids('name', 'descending')).toEqual(['yard', 'hall', 'gate', 'cellar']);
  expect(ids('resolution', 'descending')).toEqual(['gate', 'yard', 'hall', 'cellar']);
  expect(ids('status')).toEqual(['cellar', 'gate', 'yard', 'hall']);
  expect(sortDevices(ALL, null)).toBe(ALL);
});

// ---------- Refreshing ----------

test('a refresh keeps the objects of devices that did not change, and the list when none did', () => {
  const previous = [GATE, YARD];
  const same = [structuredClone(GATE), structuredClone(YARD)];
  expect(reconcile(previous, same)).toBe(previous);

  const moved = { ...structuredClone(YARD), status: 'unreachable' as const };
  const next = reconcile(previous, [structuredClone(GATE), moved]);
  expect(next).not.toBe(previous);
  expect(next[0]).toBe(GATE);
  expect(next[1]).toBe(moved);

  expect(reconcile(previous, [structuredClone(GATE)])).toEqual([GATE]);
  expect(reconcile(null, same)).toBe(same);
});

test('a change of the selected camera status is said in words, and nothing else is', () => {
  const unreachable = { ...GATE, status: 'unreachable' as const };
  expect(statusChange(GATE, unreachable)).toBe('Gate is now unreachable.');
  expect(statusChange(GATE, { ...GATE, model: 'Other' })).toBeNull();
  expect(statusChange(undefined, GATE)).toBeNull();
  expect(statusChange(GATE, undefined)).toBe('Gate is no longer in the list.');
});

// ---------- What health says about a camera ----------

const health = (alerts: Health['alerts']): Health => ({ status: 'error', alerts, storage: null });
const alert = (kind: string, cameraId: string | null, message = `${kind} words`) => ({
  kind,
  severity: 'error' as const,
  message,
  cameraId,
  since: '2026-10-15T10:00:00Z',
});

test('health tells whether a camera needs its login and whether it runs what was asked', () => {
  const answer = health([
    alert('camera-needs-login', 'hall'),
    alert('camera-refused', 'gate', 'The recorder refused version 4: no codec.'),
    alert('camera-not-recorded', 'yard'),
    alert('disk-too-slow', null),
  ]);

  expect(cameraHealth(answer, 'hall')).toEqual({
    known: true,
    needsLogin: 'camera-needs-login words',
    certificateRefused: null,
    problems: [],
  });
  expect(cameraHealth(answer, 'gate')).toEqual({
    known: true,
    needsLogin: null,
    certificateRefused: null,
    problems: ['The recorder refused version 4: no codec.'],
  });
  expect(cameraHealth(answer, 'yard').problems).toEqual(['camera-not-recorded words']);
  expect(cameraHealth(answer, 'cellar')).toEqual({
    known: true,
    needsLogin: null,
    certificateRefused: null,
    problems: [],
  });
});

test('without health, or with the recorder away, what a camera runs is not known', () => {
  expect(cameraHealth(null, 'gate').known).toBe(false);
  expect(cameraHealth(health([alert('media-core-unreachable', null)]), 'gate').known).toBe(false);
});
